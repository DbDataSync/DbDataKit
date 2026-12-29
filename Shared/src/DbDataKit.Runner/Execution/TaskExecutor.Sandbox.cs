using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DbDataKit.Jobs;
using DbDataKit.Jobs.Api;
using DbDataKit.Runner.Limits;
using DbDataKit.Runner.Protocol;
using DbDataKit.Runner.Protocol.Server;
using DbDataKit.Sandbox;
using DbDataKit.State;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Runner.Execution;

/// <summary>
/// How the executor runs author code (<see cref="AuthorCodePolicy"/>): in a container of the sandbox launcher, in a process of its own when an administrator allowed the version, or not at all.
/// Design: docs/integrations.md#how-a-package-runs
/// </summary>
public sealed partial class TaskExecutor
{
    /// <summary>Runs suite code as before, and author code as <see cref="TaskExecutorOptions.AuthorCode"/> says; records how the run ran on its record.</summary>
    [DbDataKit.Failures.FailureEdge("a run in the sandbox")]
    private async Task<TaskRunResult> RunByCodeAsync(TaskRunRequest request, Guid runId, RunStore runs, OutputLogger log, Stopwatch clock, CancellationToken ct)
    {
        if (_options.GroupLimits is { } groupLimits)
        {
            try
            {
                request = WithinGroupLimits(request, groupLimits(), log);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException)
            {
                var message = $"The group's limits could not be read, so the task was not started: {ex.Message}";
                log.Note("Error", message);
                return Refused(runId, message, clock);
            }
        }

        if (_options.AuthorCode is not { } policy) return await RunProcessAsync(request, runId, log, clock, ct).ConfigureAwait(false);
        if (request.Code == RunCode.Suite)
        {
            runs.SetIsolation(runId, RunIsolation.Suite);
            return await RunProcessAsync(request, runId, log, clock, ct).ConfigureAwait(false);
        }

        var task = request.Task;
        if (!request.Hosted)
        {
            if (policy.Allowance(task.Package, task.Channel, request.PackageVersion) is not { } allowance)
            {
                var refusal = AuthorCodePolicy.NotAllowedMessage(task.Package, task.Channel, request.PackageVersion, task.Task);
                log.Note("Error", refusal);
                return Refused(runId, refusal, clock);
            }

            var note = AuthorCodePolicy.AllowedNote(allowance);
            runs.SetIsolation(runId, RunIsolation.Unsandboxed, note);
            AuditUnsandboxed(policy, request, runId, "allowed", allowance.By, allowance.At, null);
            log.Note("Warning", $"This version runs unsandboxed (allowed): it is not written for hosted connections, and it runs in a process of its own with its own connections; {note}.");
            var runSlots = _options.Slots is { } resolver ? new OpenConnectionRecorder(resolver, (slot, connection) => RecordOpenConnection(policy, request, runId, log, slot, connection)) : null;
            return await RunProcessAsync(request, runId, log, clock, ct, runSlots: runSlots).ConfigureAwait(false);
        }

        IReadOnlyList<StepRecord> inDoubt = Reconcile(request, log);
        try
        {
            runs.SetIsolation(runId, RunIsolation.Sandboxed);
            return await RunSandboxedAsync(request, runId, log, clock, policy, inDoubt, ct).ConfigureAwait(false);
        }
        catch (SandboxUnavailableException unavailable)
        {
            var (_, refusal) = SandboxMissingSetting.Unavailable(unavailable.Message, policy.Missing, policy.Service);
            if (refusal is not null)
            {
                runs.SetIsolation(runId, RunIsolation.Sandboxed, "refused: " + unavailable.Message);
                log.Note("Error", refusal);
                return Refused(runId, refusal, clock, inDoubt);
            }

            var note = AuthorCodePolicy.NoSandboxNote(unavailable.Message);
            runs.SetIsolation(runId, RunIsolation.Unsandboxed, note);
            AuditUnsandboxed(policy, request, runId, "no-sandbox", null, null, unavailable.Message);
            log.Note("Warning", $"This run is unsandboxed (allowed): {note}. It runs in a process of its own and still reaches its slots only through hosted connections.");
            return await RunProcessAsync(request, runId, log, clock, ct, hosted: true, reconciled: inDoubt).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or SandboxRefusedException)
        {
            // the run could not be set up: a failed run, not a crash of the executor
            var message = $"The task could not be started in the sandbox: {ex.Message}";
            log.Note("Error", message);
            if (_options.Logger is { } logger) DbDataKit.Failures.FailureLog.Fail(logger, ex, $"the start of the task {{task}} in the sandbox", level: Microsoft.Extensions.Logging.LogLevel.Warning);
            return Refused(runId, message, clock, inDoubt);
        }
    }

    /// <summary>The request with the time, memory and CPU limit the group's limits give it; each ask they lowered is a warning in the run's log.</summary>
    private TaskRunRequest WithinGroupLimits(TaskRunRequest request, GroupLimits limits, OutputLogger log)
    {
        var asked = request.Limits;
        var (granted, notes) = limits.Apply(request.Task.Package, new LimitValues(asked.Timeout, asked.MemoryMb, asked.Cpu), new LimitValues(_options.DefaultTimeout, _options.DefaultMemoryMb));
        foreach (var note in notes) log.Note("Warning", note);
        return request with { Limits = asked with { Timeout = granted.Timeout, MemoryMb = granted.MemoryMb, Cpu = granted.Cpu } };
    }

    /// <summary>
    /// Why a task whose time limit is over the sandbox's ceiling was not started, naming the task, the program that sets the ceiling and its machine,
    /// and what to change: the task's <c>timeout</c>, or the ceiling's setting where the program has one. A time limit is never lowered, since a
    /// task cut short at an hour it did not ask for fails later and less clearly.
    /// Design: docs/sandbox.md#a-request
    /// </summary>
    internal static string OverTimeCeiling(TaskRef task, TimeSpan limit, bool declared, ISandboxClient sandbox, SandboxLimits ceilings)
    {
        var seconds = (int)Math.Ceiling(limit.TotalSeconds);
        var whose = declared
            ? $"it allows itself {Words(seconds)} (`timeout: {PackageManifestWriter.Duration(limit)}`)"
            : $"the Runner's time limit of a task that names none is {Words(seconds)}";
        var where = ceilings.Machine is { Length: > 0 } machine ? $" on `{machine}`" : "";
        var raise = sandbox.CeilingSettings is { } settings
            ? $", or raise `limits.timeout_seconds` to at least {seconds.ToString(CultureInfo.InvariantCulture)} in {settings}"
            : "";
        return $"Task `{task}` was not started: {whose}, but {sandbox.Name} (`{sandbox.Program}`){where} stops any run after {Words(ceilings.TimeoutSeconds)}. " +
            $"Lower the task's `timeout`{raise}.";
    }

    /// <summary>A number of seconds in the largest unit that holds it whole: <c>1 hour</c>, <c>45 minutes</c>, <c>90 seconds</c>.</summary>
    private static string Words(int seconds)
    {
        static string Count(int n, string unit) => n.ToString(CultureInfo.InvariantCulture) + " " + unit + (n == 1 ? "" : "s");
        return seconds % 3600 == 0 ? Count(seconds / 3600, "hour") : seconds % 60 == 0 ? Count(seconds / 60, "minute") : Count(seconds, "second");
    }

    /// <summary>A run that never started: it ends failed, for good, with the message.</summary>
    private static TaskRunResult Refused(Guid runId, string message, Stopwatch clock, IReadOnlyList<StepRecord>? inDoubt = null) =>
        new(runId, new TaskEnd(TaskEndState.Failed, Failure: new TaskFailure(TaskFailureKind.Permanent, message)), false, null, false, clock.Elapsed, 0, 0, 0, 0,
            LimitEnforcement.None, LimitEnforcement.None, "none", 0, false, inDoubt ?? []);

    /// <summary>The line on the run and the audit row of an open HTTP connection given to an unsandboxed task, with the slot, the connection and whether the Runner allows open connections itself.</summary>
    private void RecordOpenConnection(AuthorCodePolicy policy, TaskRunRequest request, Guid runId, OutputLogger log, string slot, string connection)
    {
        var task = request.Task;
        log.Note("Warning", AuthorCodePolicy.OpenConnectionNote(slot, connection, policy.AllowAnyHost));
        new AuditLog(_database, policy.AuditService).Record(new AuditEvent("service", policy.AuditService, AuthorCodePolicy.OpenConnectionVerb, TargetKind: "run", TargetId: runId.ToString("D"),
            Detail: JsonSerializer.Serialize(new
            {
                package = task.Package, version = request.PackageVersion, channel = task.Channel, task = task.Task, slot, connection, allow_any_host = policy.AllowAnyHost,
            })));
    }

    /// <summary>The audit row of a run of author code outside the sandbox: who allowed the version and when, or why no sandbox ran it.</summary>
    private void AuditUnsandboxed(AuthorCodePolicy policy, TaskRunRequest request, Guid runId, string reason, string? allowedBy, DateTimeOffset? allowedAt, string? why)
    {
        var task = request.Task;
        new AuditLog(_database, policy.AuditService).Record(new AuditEvent("service", policy.AuditService, AuthorCodePolicy.UnsandboxedRunVerb, TargetKind: "run", TargetId: runId.ToString("D"),
            Detail: JsonSerializer.Serialize(new
            {
                package = task.Package, version = request.PackageVersion, channel = task.Channel, task = task.Task, reason,
                allowed_by = allowedBy, allowed_at = allowedAt?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture), why,
            })));
    }

    /// <summary>
    /// Runs the task in a container of the sandbox launcher: the task host (for an assembly package) and the package are shared read only under hashes of their files, the run's folder is its working folder and
    /// holds the socket that leads to the Runner (on Windows reached through the launcher's relay in the container), and the run is given the endpoint and its token, and nothing else of the Runner. Throws <see cref="SandboxUnavailableException"/> before anything ran when no
    /// launcher or container platform answers, so the caller applies <c>sandbox.missing</c>.
    /// </summary>
    private async Task<TaskRunResult> RunSandboxedAsync(TaskRunRequest request, Guid runId, OutputLogger log, Stopwatch clock, AuthorCodePolicy policy, IReadOnlyList<StepRecord> inDoubt, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
            throw new SandboxUnavailableException("The Runner runs tasks in the sandbox on Linux and on Windows (wslc); this machine runs " + System.Runtime.InteropServices.RuntimeInformation.OSDescription + ".");
        // from the launcher on Linux the run reaches the socket in its folder at /work; on Windows a socket in a folder shared into the wslc container
        // does not reach Windows, and a run the host service starts has a volume of its own, so the launcher or the host carries the run's
        // connections to it through a relay inside the container
        var task = request.Task;
        var launcher = policy.Launcher;
        var relayed = launcher.Relayed;

        // the ceilings first: a task whose time limit is over the ceiling is refused before anything is shared or started
        var said = new List<string>();
        SandboxLimits? ceilings = null;
        try
        {
            ceilings = await launcher.LimitsAsync(ct).ConfigureAwait(false);
        }
        catch (SandboxRefusedException ex)
        {
            said.Add($"{Capital(launcher.Name)} did not say its limits ({ex.Message}), so the task asked for its own limits as they are.");
        }

        var timeout = request.Limits.Timeout ?? _options.DefaultTimeout;
        if (timeout is { } limit && ceilings is { } most && limit.TotalSeconds > most.TimeoutSeconds)
        {
            var message = OverTimeCeiling(task, limit, request.Limits.Timeout is not null, launcher, most);
            log.Note("Error", message);
            return Refused(runId, message, clock, inDoubt);
        }

        // what the container reads: the task host and the package, each shared once under the hash of its files
        string? hostShare = null;
        if (request.Launch.Kind == LaunchKind.Assembly)
            hostShare = await SandboxFolderShares.ShareAsync(launcher, AuthorCodePolicy.TaskHostShares, TaskHostFolder(), null, ct).ConfigureAwait(false);
        var packageShare = await SandboxFolderShares.ShareAsync(launcher, AuthorCodePolicy.PackageShares, Path.GetFullPath(request.PackageDirectory),
            request.Launch.Kind == LaunchKind.Executable ? request.Launch.Command : null, ct).ConfigureAwait(false);
        var packageInside = "/input/" + packageShare;

        // the other limits: the task's, else the executor's defaults, each lowered to the launcher's ceiling with a note
        int Lower(string what, string setting, int asked, int? ceiling)
        {
            if (ceiling is not { } most || asked <= most) return asked;
            said.Add($"The task's {what} of {asked.ToString(CultureInfo.InvariantCulture)} is over {launcher.Name}'s ceiling of {most.ToString(CultureInfo.InvariantCulture)}{(launcher.CeilingSettings is { } file ? $" ({setting} in {file})" : "")}, so the task runs with {most.ToString(CultureInfo.InvariantCulture)}.");
            return most;
        }

        var timeoutSeconds = timeout is { } t ? (int)Math.Ceiling(t.TotalSeconds) : ceilings?.TimeoutSeconds ?? int.MaxValue;
        var memoryMb = Lower("memory limit in MiB", "limits.memory_mb", request.Limits.MemoryMb ?? _options.DefaultMemoryMb ?? ceilings?.MemoryMb ?? 2048, ceilings?.MemoryMb);
        var processes = Lower("process limit", "limits.processes", policy.Processes, ceilings?.Processes);
        var cpus = (double)(request.Limits.Cpu ?? (decimal)policy.Cpus);
        if (ceilings is { } c && cpus > c.Cpus)
        {
            said.Add($"The task's CPU limit of {cpus.ToString(CultureInfo.InvariantCulture)} is over {launcher.Name}'s ceiling of {c.Cpus.ToString(CultureInfo.InvariantCulture)}{(launcher.CeilingSettings is { } settings ? $" (limits.cpus in {settings})" : "")}, so the task runs with {c.Cpus.ToString(CultureInfo.InvariantCulture)}.");
            cpus = c.Cpus;
        }

        var start = new TaskStart(task, runId, request.Attempt, request.PackageVersion, request.Inputs, request.ConnectionHandles, null, request.CancellationGrace) { ReadLoginOnlySlots = request.ReadLoginOnlySlots, Definitions = request.Definitions, AgentModels = request.AgentModels };
        var lifetime = TimeSpan.FromSeconds(timeoutSeconds == int.MaxValue ? 86400 : timeoutSeconds) + request.CancellationGrace + _options.ExitWait + TimeSpan.FromMinutes(5);
        var token = _host.Register(new RunGrant(start, request.Chain, new RunnerEnvironment(_database, task.Package, task.Channel) { Service = _options.Service, FailureLog = _options.Logger }, lifetime, _options.Slots,
            HostFinishesRun: true, Connectors: _options.Connectors, Hosted: true));
        ISandboxRun? run = null;
        SocketRelay? relay = null;
        TaskEnd? end = null;
        var endReceived = false;
        int? exitCode = null;
        var killed = false;
        IReadOnlyList<LineageEntry>? reported = null;
        try
        {
            var variables = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [RunnerProtocolNames.EndpointVariable] = RunnerEndpoint.Unix(relayed ? SandboxRelay.InsidePath(AuthorCodePolicy.RelaySocket) : "/work/" + AuthorCodePolicy.RelaySocket).ToString(),
                [RunnerProtocolNames.TokenVariable] = token,
                [RunnerProtocolNames.TaskVariable] = task.Task,
                [RunnerProtocolNames.ScratchVariable] = "/work",
                [RunnerProtocolNames.PackageDirectoryVariable] = packageInside,
                ["TMPDIR"] = "/tmp",
                ["TMP"] = "/tmp",
                ["TEMP"] = "/tmp",
                ["HOME"] = "/tmp",
            };
            if (!string.IsNullOrWhiteSpace(request.RequestedBy)) variables[RunnerProtocolNames.RequestedByVariable] = request.RequestedBy;
            var command = new List<string>();
            if (request.Launch.Kind == LaunchKind.Assembly)
            {
                var assembly = request.Launch.Assembly ?? throw new ArgumentException("The package is launched as an assembly, and its launch names none.");
                InsidePackage(Path.GetFullPath(request.PackageDirectory), assembly);
                variables[RunnerProtocolNames.AssemblyVariable] = packageInside + "/" + assembly.Replace('\\', '/');
                // the container is Linux: a native library of the package finds the libraries it needs among the package's files first
                var folder = assembly.Replace('\\', '/');
                NativeSearchPath.Prepend(variables, packageInside + (folder.Contains('/') ? "/" + folder[..folder.LastIndexOf('/')] : ""), RuntimePlatforms.LinuxX64);
                command.AddRange(["dotnet", $"/input/{hostShare}/dbdatakit-taskhost.dll"]);
            }
            else
            {
                var program = request.Launch.Command ?? throw new ArgumentException("The package is launched as an executable, and its launch names no command.");
                program = program.Replace("{package}", packageInside, StringComparison.Ordinal);
                // a command that is a file of the package runs from the package's shared copy; any other is a program of the container's image
                command.Add(!program.StartsWith('/') && File.Exists(Path.Combine(request.PackageDirectory, program)) ? packageInside + "/" + program.Replace('\\', '/') : program);
                command.AddRange(request.Launch.ArgList.Concat(request.Entry?.ArgList ?? []).Select(a => a.Replace("{package}", packageInside, StringComparison.Ordinal)));
            }

            var name = "task-" + runId.ToString("N");
            try
            {
                run = await launcher.CreateRunAsync(new SandboxRequest(name, policy.Runtime, command, hostShare is null ? [packageShare] : [hostShare, packageShare], variables,
                    memoryMb, cpus, processes, timeoutSeconds == int.MaxValue ? 86400 : timeoutSeconds) { Relay = relayed ? AuthorCodePolicy.RelaySocket : null }, ct).ConfigureAwait(false);
            }
            catch (SandboxRefusedException ex)
            {
                end = new TaskEnd(TaskEndState.Failed, Failure: new TaskFailure(TaskFailureKind.Permanent, $"{Capital(launcher.Name)} did not run the task: {ex.Message}"));
                log.Note("Error", end.Failure!.Message);
                return Result();
            }

            relay = SocketRelay.Start(Path.Combine(run.Folder, AuthorCodePolicy.RelaySocket), _host.Endpoint);
            foreach (var note in said) log.Note("Warning", note);
            log.Note("Information", $"Started {task} version {request.PackageVersion}, attempt {request.Attempt}, in the sandbox (run {run.Id} of {launcher.Name}, runtime '{policy.Runtime}'): no network, no login, " +
                $"its run folder and the package read only; time limit {timeoutSeconds.ToString(CultureInfo.InvariantCulture)} s, memory limit {memoryMb.ToString(CultureInfo.InvariantCulture)} MiB, " +
                $"cpu limit {cpus.ToString(CultureInfo.InvariantCulture)}, process limit {processes.ToString(CultureInfo.InvariantCulture)}.");

            var running = run.StartAsync(CancellationToken.None);
            var asked = false;
            var ended = _host.WaitForEndAsync(token);
            var cancel = Task.Delay(Timeout.Infinite, ct);
            var deadline = Never;
            using var stopDeadlines = new CancellationTokenSource();
            while (!running.IsCompleted)
            {
                var done = await Task.WhenAny(running, ended, cancel, deadline).ConfigureAwait(false);
                if (done == running) break;
                if (done == cancel)
                {
                    asked = true;
                    _host.Cancel(token, "The runner asked this task to stop.");
                    deadline = Earlier(deadline, request.CancellationGrace + _options.KillSlack, stopDeadlines.Token);
                    cancel = Never;
                }
                else if (done == ended)
                {
                    deadline = Earlier(deadline, _options.ExitWait, stopDeadlines.Token);
                    ended = Never;
                }
                else
                {
                    // closing the run stops its container
                    killed = true;
                    await run.DisposeAsync().ConfigureAwait(false);
                    break;
                }
            }

            await stopDeadlines.CancelAsync().ConfigureAwait(false);
            SandboxResult? result = null;
            try
            {
                result = await running.ConfigureAwait(false);
            }
            catch (IOException) when (killed)
            {
                // the run was closed by this executor: its container is gone, and there is no result to read
            }

            if (result?.Unavailable is { } gone) throw new SandboxUnavailableException(gone);
            if (result is not null)
            {
                foreach (var line in Lines(result.Stdout)) log.Stdout(line);
                foreach (var line in Lines(result.Stderr)) log.Stderr(line);
                if (result.OutputTruncated) log.Note("Warning", $"The task's output was longer than {launcher.Name} keeps{(launcher is SandboxClient ? " (limits.output_bytes in its settings file)" : "")} and was cut.");
                exitCode = result.ExitCode;
            }

            var telemetry = _host.TelemetryOf(token);
            reported = telemetry?.Lineage;
            if (telemetry?.End is { } taskEnd)
            {
                end = taskEnd;
                endReceived = true;
            }
            else if (result?.TimedOut == true) end = TaskEndMapping.TimedOut(TimeSpan.FromSeconds(timeoutSeconds));
            else if (asked) end = TaskEndMapping.Cancelled("The runner asked the task to stop" + (killed ? $" and it did not within the grace period of {request.CancellationGrace}; its container was stopped." : "."));
            else if (result is { } r && (r.Refused ?? r.Failure) is { } why) end = new TaskEnd(TaskEndState.Failed, Failure: new TaskFailure(TaskFailureKind.Permanent, $"{Capital(launcher.Name)} did not run the task: {why}"));
            else end = TaskEndMapping.ProcessExited(exitCode ?? -1);

            log.Note(endReceived ? "Information" : "Error",
                $"The task's container ended with code {(exitCode?.ToString(CultureInfo.InvariantCulture) ?? "none")}{(killed ? ", stopped by the runner" : "")}; " +
                (endReceived ? $"the task ended the run: {end.State}." : $"the task sent no end message, so the run ends {end.State}: {end.Failure?.Message}"));
            return Result();
        }
        finally
        {
            if (relay is not null) await relay.DisposeAsync().ConfigureAwait(false);
            if (run is not null) await run.DisposeAsync().ConfigureAwait(false);
            _host.Unregister(token);
        }

        TaskRunResult Result() =>
            new(runId, end!, endReceived, exitCode, killed, clock.Elapsed, log.StdoutLines, log.StderrLines, log.DroppedLines, log.TruncatedLines,
                LimitEnforcement.Enforced, LimitEnforcement.Enforced, "sandbox container", 0, false, inDoubt) { Lineage = reported is { Count: > 0 } ? reported : null };
    }

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static IEnumerable<string> Lines(string text) =>
        text.Length == 0 ? [] : text.TrimEnd('\n').Split('\n').Select(l => l.TrimEnd('\r'));

    /// <summary>The folder of the task host: the one this executor starts for an assembly package, with its own dependencies beside it.</summary>
    private string TaskHostFolder()
    {
        var (fileName, prefix) = TaskHostCommand();
        var path = prefix.Length > 0 ? prefix[0] : fileName;
        return Path.GetDirectoryName(Path.GetFullPath(path)) ?? throw new InvalidOperationException($"The task host '{path}' has no folder.");
    }
}
