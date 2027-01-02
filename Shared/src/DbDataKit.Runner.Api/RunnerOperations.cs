using System.ComponentModel;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using LineageGraphException = DbDataKit.Lineage.LineageGraphException;
using LineageView = DbDataKit.Lineage.LineageView;
using DbDataKit.Runner.Deployments;
using DbDataKit.Monitoring;
using DbDataKit.Operations;
using DbDataKit.Runner.Scheduler;
using DbDataKit.State;
using DbDataKit.State.Api;
using DbDataKit.Web.Trust;

namespace DbDataKit.Runner.Api;

/// <summary>The input of an operation that takes nothing.</summary>
public sealed record RunnerNoInput;

/// <summary>The input of <c>connection test</c>.</summary>
public sealed record RunnerConnectionTestInput(
    [property: Description("The connection's name, as this Runner holds it: a copy the console sent, or one in its connections folder.")] string Connection,
    [property: Description("The login to try: default, read or write. Left out: default.")] string? Role = null);

/// <summary>
/// How far <c>connection test</c> got: <c>Step</c> is the one that failed or, when <c>Ok</c>, the last one tried (<c>connection</c>: this Runner has the connection and it reads; <c>login</c>: every secret its
/// login names resolves here; <c>connect</c>: it opened). <c>Databases</c> are the databases of a SQL Server the login can open, by name; null for another engine or when it did not open. Never a secret.
/// </summary>
public sealed record RunnerConnectionTested(string Connection, bool Ok, string Step, string Message, bool Connected, IReadOnlyList<string>? Databases = null);

/// <summary>Tries a connection the Runner holds with the given login role (<c>default</c>, <c>read</c> or <c>write</c>), as the host opens connections; the answer names no secret.</summary>
public delegate Task<RunnerConnectionTested> RunnerConnectionTester(string connection, string role, CancellationToken ct);

/// <summary>The input of an operation on one package.</summary>
public sealed record RunnerPackageInput([property: Description("The package's name, as package list gives it.")] string Package);

/// <summary>What a channel serves of a package.</summary>
/// <param name="Channel">The channel.</param>
/// <param name="Active">The version it serves, if any.</param>
/// <param name="Previous">The version it served before, which a rollback goes back to.</param>
/// <param name="Staged">A version published to it and not served yet: every runner prepares it, and it is served once they are ready.</param>
public sealed record RunnerPackageChannel(string Channel, int? Active, int? Previous, int? Staged);

/// <summary>A package the Runner holds.</summary>
/// <param name="Name">Its name.</param>
/// <param name="LatestVersion">The highest version published.</param>
/// <param name="Owner">The paired client that owns it, when a publishing client made it; null for one an administrator made.</param>
/// <param name="Channels">What each channel serves of it.</param>
/// <param name="WaitingVersions">The versions whose runs are refused until an administrator allows them to run outside the sandbox.</param>
public sealed record RunnerPackageSummary(string Name, int LatestVersion, string? Owner, IReadOnlyList<RunnerPackageChannel> Channels, IReadOnlyList<int> WaitingVersions);

/// <summary>The packages the Runner holds.</summary>
public sealed record RunnerPackageList(IReadOnlyList<RunnerPackageSummary> Packages);

/// <summary>One version of a package.</summary>
/// <param name="Version">Its number.</param>
/// <param name="PublishedBy">Who published it.</param>
/// <param name="PublishedAt">When.</param>
/// <param name="Note">The note given with it.</param>
/// <param name="Files">How many files it has.</param>
/// <param name="RunsAs">How its runs run: suite, sandboxed, unsandboxed, or waiting for an administrator to allow it.</param>
public sealed record RunnerPackageVersion(int Version, string? PublishedBy, DateTimeOffset PublishedAt, string? Note, int Files, string? RunsAs);

/// <summary>What a slot of a package is bound to in a channel.</summary>
public sealed record RunnerPackageBinding(string Channel, string Slot, string BoundTo);

/// <summary>A package with its versions, what each channel serves and its slots' bindings.</summary>
public sealed record RunnerPackageDetail(string Name, string? Owner, int LatestVersion, IReadOnlyList<RunnerPackageVersion> Versions, IReadOnlyList<RunnerPackageChannel> Channels, IReadOnlyList<RunnerPackageBinding> Bindings);

/// <summary>One file of a version to publish: its text in base64, or the hash and size of a file the Runner holds already.</summary>
public sealed record RunnerPackageFile(
    [property: Description("The file's path in the package, with '/' (bin/Load.dll).")] string Path,
    [property: Description("The file's bytes in base64, for a file the Runner does not hold yet (at most 4 MiB in all in one call).")] string? ContentBase64 = null,
    [property: Description("The SHA-256 of a file the Runner holds already, in hex; with size, in place of content_base64.")] string? Sha256 = null,
    [property: Description("The size in bytes of the file named by sha256.")] long? Size = null,
    [property: Description("Its media type, when it matters to the package.")] string? MediaType = null);

/// <summary>The input of <c>package publish</c>.</summary>
public sealed record RunnerPackagePublishInput(
    [property: Description("The package's name: the name its manifest gives.")] string Package,
    [property: Description("The channel it is published to (dev, prod or another the Runner serves).")] string Channel,
    [property: Description("The package's manifest, the text of its package.yaml (package/1).")] string Manifest,
    [property: Description("Every file of the version, the files the manifest launches among them.")] IReadOnlyList<RunnerPackageFile> Files,
    [property: Description("serve to serve it at once, stage (the default) to have every runner prepare it first.")] string? Mode = null,
    [property: Description("The latest version you read; the publish is refused when another was published since. Leave out for the first.")] int? ExpectedVersion = null,
    [property: Description("A note kept with the version.")] string? Note = null,
    [property: Description("Definitions this version needs active in the channel, each as kind:name@version (that exact version, for example integration:erp-base@3) or kind:name (any version); the Runner serves the version only while each is active there.")] IReadOnlyList<string>? DependsOn = null);

/// <summary>A version published.</summary>
/// <param name="Package">The package.</param>
/// <param name="Channel">The channel it went to.</param>
/// <param name="Version">Its number; the same as before when nothing changed.</param>
/// <param name="Changed">Whether the files or the manifest differ from the latest version.</param>
/// <param name="Mode">serve or stage, as the Runner took it.</param>
/// <param name="Signature">Whether it is signed: unsigned or verified.</param>
/// <param name="Uploaded">How many files of the call the Runner did not hold before.</param>
public sealed record RunnerPackagePublished(string Package, string Channel, int Version, bool Changed, string Mode, string Signature, int Uploaded);

/// <summary>A channel the Runner serves, with the packages it serves there.</summary>
/// <param name="Channel">The channel.</param>
/// <param name="Packages">Each package it serves, as name@version.</param>
public sealed record RunnerChannelLine(string Channel, IReadOnlyList<string> Packages);

/// <summary>The channels the Runner serves.</summary>
public sealed record RunnerChannelList(IReadOnlyList<RunnerChannelLine> Channels);

/// <summary>The input of <c>task list</c>.</summary>
public sealed record RunnerTaskListInput(
    [property: Description("Only the tasks of this package.")] string? Package = null,
    [property: Description("Only the tasks of this channel.")] string? Channel = null);

/// <summary>A task the Runner schedules.</summary>
/// <param name="Package">Its package.</param>
/// <param name="Channel">Its channel.</param>
/// <param name="Task">Its name.</param>
/// <param name="Version">The version of the package it runs.</param>
/// <param name="NextDue">When its schedule runs it next.</param>
/// <param name="Running">How many runs of it are running now.</param>
/// <param name="Queued">How many wait.</param>
/// <param name="Paused">Whether its schedule is paused.</param>
/// <param name="LastRun">Its last run's id and outcome, as run show gives them.</param>
/// <param name="LastOutcome">How its last run ended.</param>
/// <param name="Problem">Why it cannot be scheduled, when it cannot.</param>
/// <param name="Ddl">Whether it creates, alters or drops tables: such a task starts only from the console after a person approves its statements.</param>
public sealed record RunnerTaskLine(string Package, string Channel, string Task, string Version, DateTimeOffset? NextDue, int Running, int Queued, bool Paused, string? LastRun, string? LastOutcome, string? Problem, bool Ddl);

/// <summary>The tasks the Runner schedules.</summary>
public sealed record RunnerTaskList(IReadOnlyList<RunnerTaskLine> Tasks);

/// <summary>The input of an operation on one task.</summary>
public sealed record RunnerTaskInput(
    [property: Description("The task's package.")] string Package,
    [property: Description("The channel it runs in.")] string Channel,
    [property: Description("The task's name, as task list gives it.")] string Task);

/// <summary>The input of <c>task run</c>.</summary>
public sealed record RunnerTaskRunInput(
    [property: Description("The task's package.")] string Package,
    [property: Description("The channel it runs in.")] string Channel,
    [property: Description("The task's name, as task list gives it.")] string Task,
    [property: Description("The task's inputs by name, as text.")] IReadOnlyDictionary<string, string>? Inputs = null,
    [property: Description("A dry run: the task reads and changes nothing it keeps. Only a task that declares one takes it.")] bool DryRun = false,
    [property: Description("Record what each HTTP slot sends and gets, with secrets and sign-in headers left out, for a person to review on the run's page and add to a draft's tests. In the production channel the recording holds production's answers, and the answer carries a warning.")] bool RecordHttp = false,
    [property: Description("The version of the package to run, such as one a deploy staged and the channel does not serve yet; the served version when left out.")] string? Version = null,
    [property: Description("For a task that creates, alters or drops tables: the exact statements the person read and approved. The console signs them with the run, and the Runner starts the run only with that signature.")] string? Statements = null);

/// <summary>A run queued.</summary>
/// <param name="Task">The task, as package/channel/task.</param>
/// <param name="Run">The run's id, which run show reads.</param>
/// <param name="Warning">What the person should know about the run they started, or null: a recorded run in production says what its recording holds and where it can go.</param>
public sealed record RunnerTaskStarted(string Task, string Run, string? Warning = null)
{
    /// <summary>The version the run is pinned to, when the call named one; null for the version the channel serves.</summary>
    public string? Version { get; init; }
}

/// <summary>A task's schedule paused or let go again.</summary>
public sealed record RunnerTaskPaused(string Task, bool Paused);

/// <summary>The input of <c>run list</c>.</summary>
public sealed record RunnerRunListInput(
    [property: Description("Only the runs of this package.")] string? Package = null,
    [property: Description("Only the runs in this channel.")] string? Channel = null,
    [property: Description("Only the runs of this task; it needs the package and the channel.")] string? Task = null,
    [property: Description("Only the runs that ended so: succeeded, failed, cancelled and the others the Runner records.")] string? Outcome = null,
    [property: Description("How many, newest first: 1 to 500, 50 when left out.")] int? Limit = null);

/// <summary>A run of a task.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Package">Its package.</param>
/// <param name="PackageVersion">The version that ran.</param>
/// <param name="Channel">Its channel.</param>
/// <param name="Task">Its task.</param>
/// <param name="Outcome">running, succeeded, failed and the others the Runner records.</param>
/// <param name="Started">When it started.</param>
/// <param name="Finished">When it ended, once it has.</param>
/// <param name="Failure">Why it failed, when it did, in the classified words everyone may read.</param>
/// <param name="Isolation">How it ran: suite, sandboxed or unsandboxed.</param>
/// <param name="FailureId">The id of the failure's detail (the exceptions, the stack, a database's own message), which an administrator of the Runner reads with failure show; null when none was kept.</param>
/// <param name="ParentRun">The id of the run that started this one and waited for it; null for a run a schedule, a trigger or a person started.</param>
public sealed record RunnerRunLine(string Id, string? Package, string? PackageVersion, string? Channel, string Task, string Outcome, DateTimeOffset Started, DateTimeOffset? Finished, string? Failure, string? Isolation, string? FailureId = null,
    string? ParentRun = null);

/// <summary>The runs, newest first.</summary>
public sealed record RunnerRunList(IReadOnlyList<RunnerRunLine> Runs);

/// <summary>The input of <c>run show</c>.</summary>
public sealed record RunnerRunShowInput(
    [property: Description("The run's id.")] string Run,
    [property: Description("The id of the last log line read; the lines after it are given.")] long? After = null);

/// <summary>A line of a run's log.</summary>
public sealed record RunnerRunLogLine(long Id, DateTimeOffset At, string Level, string Message);

/// <summary>A run with its log, at most 200 lines after the one named.</summary>
public sealed record RunnerRunShown(RunnerRunLine Run, IReadOnlyList<RunnerRunLogLine> Log);

/// <summary>A slot a recorded run kept: how many exchanges, how large the file is, and why recording stopped early when it did.</summary>
/// <param name="Slot">The task's HTTP slot.</param>
/// <param name="Connection">The connection the slot was bound to.</param>
/// <param name="Entries">How many requests and answers the file holds.</param>
/// <param name="Size">The file's size in bytes.</param>
/// <param name="Stopped">Why recording stopped before the run ended, or null.</param>
/// <param name="Recorded">When the file was kept.</param>
public sealed record RunnerRunRecordingLine(string Slot, string Connection, int Entries, long Size, string? Stopped, DateTimeOffset Recorded);

/// <summary>What a recorded run kept, one line per slot; none for a run that was not recorded.</summary>
public sealed record RunnerRunRecordings(string Run, IReadOnlyList<RunnerRunRecordingLine> Recordings);

/// <summary>The input of <c>run recording</c>.</summary>
public sealed record RunnerRunRecordingInput(
    [property: Description("The run's id.")] string Run,
    [property: Description("The HTTP slot whose recording is read, as run recordings lists it.")] string Slot);

/// <summary>One slot's recording: an <c>http-recording/1</c> file, which <c>recording add</c> on a Workspace adds to a draft's tests.</summary>
public sealed record RunnerRunRecording(string Run, string Slot, string Content);

/// <summary>The input of <c>run cancel</c>.</summary>
public sealed record RunnerRunInput([property: Description("The run's id.")] string Run);

/// <summary>A run stopped: cancelled when it had not started, stopping when it runs.</summary>
public sealed record RunnerRunCancelled(string Run, string? Task, string State);

/// <summary>The input of <c>binding set</c>.</summary>
public sealed record RunnerBindingSetInput(
    [property: Description("The package whose slots are bound.")] string Package,
    [property: Description("The channel the binding is for (dev, prod or another the Runner serves).")] string Channel,
    [property: Description("Each slot and the connection it is bound to, by name.")] IReadOnlyDictionary<string, string> Slots,
    [property: Description("The revision of the bindings you read; the bind is refused when they changed since. Leave out to bind regardless.")] int? ExpectedRevision = null,
    [property: Description("The scopes a refused bind named, to confirm them (a production connection shared with another channel).")] IReadOnlyList<string>? Confirm = null,
    [property: Description("A note kept with the choice the bind confirms.")] string? Note = null);

/// <summary>The input of <c>binding remove</c>.</summary>
public sealed record RunnerBindingRemoveInput(
    [property: Description("The package.")] string Package,
    [property: Description("The channel.")] string Channel,
    [property: Description("The slot to unbind.")] string Slot);

/// <summary>A slot unbound: whether it was bound.</summary>
public sealed record RunnerBindingRemoved(string Package, string Channel, string Slot, bool Removed);

/// <summary>One slot's binding.</summary>
public sealed record RunnerBindingSlot(string Slot, string BoundTo, int Revision);

/// <summary>What a package's slots are bound to in a channel, after the change.</summary>
public sealed record RunnerBindings(string Package, string Channel, IReadOnlyList<RunnerBindingSlot> Bindings);

/// <summary>The Runner's publishing settings.</summary>
/// <param name="RequireSignatures">Whether a version must be signed by a trusted key to be published.</param>
/// <param name="RequireTrialRun">Whether a version must have run in a non-production channel before it is served in production.</param>
/// <param name="MaxArtifactBytes">The largest file a version may hold.</param>
/// <param name="Limits">The tasks' limits of the group's <c>runner.yaml</c>.</param>
public sealed record RunnerPublishSettings(bool RequireSignatures, bool RequireTrialRun, long MaxArtifactBytes, RunnerLimits Limits);

/// <summary>A time, memory and CPU limit; one left out is not set.</summary>
public sealed record RunnerLimitValues(
    [property: Description("A length of time as a manifest writes it: 30m, 4h, 1d.")] string? Timeout = null,
    [property: Description("Memory in MiB.")] int? MemoryMb = null,
    [property: Description("CPU in cores, such as 1.5.")] decimal? Cpu = null);

/// <summary>One package's own ceiling.</summary>
public sealed record RunnerPackageLimits(
    [property: Description("The package's name.")] string Package,
    [property: Description("A length of time as a manifest writes it: 30m, 4h, 1d.")] string? Timeout = null,
    [property: Description("Memory in MiB.")] int? MemoryMb = null,
    [property: Description("CPU in cores, such as 1.5.")] decimal? Cpu = null);

/// <summary>The tasks' limits of a Runner group: the default, the ceiling, and a ceiling for one package.</summary>
public sealed record RunnerLimits(
    [property: Description("What a task gets when its manifest asks for nothing.")] RunnerLimitValues? Default = null,
    [property: Description("What no ask goes over; a limit left out is the default's.")] RunnerLimitValues? Ceiling = null,
    [property: Description("A ceiling of its own for one package, in place of the group's.")] IReadOnlyList<RunnerPackageLimits>? Packages = null);

/// <summary>The input of <c>setting set</c>.</summary>
public sealed record RunnerSettingSetInput(
    [property: Description("require_signatures, require_trial_run or limits.")] string Setting,
    [property: Description("For require_signatures and require_trial_run: true to require it, false not to.")] bool? Value = null,
    [property: Description("For limits: the whole limits section, which replaces the one set before.")] RunnerLimits? Limits = null);


/// <summary>The input of <c>label list</c>.</summary>
public sealed record RunnerLabelListInput([property: Description("The instance's id, as the Runner's screen of the group shows it; this instance when left out.")] string? Instance = null);

/// <summary>The input of <c>label set</c>.</summary>
public sealed record RunnerLabelSetInput(
    [property: Description("Every label an administrator gives the instance, such as gpu or site:oslo: the list replaces the ones set before; the labels the instance reports itself stay.")] IReadOnlyList<string> Labels,
    [property: Description("The instance's id; this instance when left out.")] string? Instance = null);

/// <summary>One label of an instance and who set it: <c>admin</c> (a person) or <c>reported</c> (the instance itself).</summary>
public sealed record RunnerLabel(string Label, string Source);

/// <summary>An instance's labels; after <c>label set</c>, also what was added and removed.</summary>
public sealed record RunnerInstanceLabels(string Instance, string? Host, IReadOnlyList<RunnerLabel> Labels, IReadOnlyList<string> Added, IReadOnlyList<string> Removed);

/// <summary>The input of <c>lineage show</c>: it takes nothing.</summary>
public sealed record RunnerLineageInput;

/// <summary>
/// How the Runner's operations see the person who calls: the actor its audit and its runs name, and the caller its publishing API decides by. The host makes both from the management token of the
/// call, as its routes do, so a call through an operation is recorded as the same call made on a route.
/// </summary>
public sealed record RunnerOperationCallers(Func<OperationCaller, RunnerActor> Actor, Func<OperationCaller, DefinitionsCaller> Publishing)
{
    /// <summary>The callers of a host whose management calls carry a token (<c>dbdatakit-runner</c>), read from the token of the call being run.</summary>
    public static RunnerOperationCallers FromToken(Func<ValidatedToken?> token)
    {
        ArgumentNullException.ThrowIfNull(token);
        RunnerCaller Of(OperationCaller caller) => token() is { } held ? RunnerCallers.FromToken(held) : throw new OperationFailedException($"The call of {caller.Person} carries no token of this Runner.");
        return new(caller => Of(caller).Actor, caller => RunnerPublishApi.SharedCaller(Of(caller)));
    }
}

/// <summary>
/// The Runner's own operations: its packages (<c>package list|show|publish</c>), its channels (<c>channel list</c>), its tasks (<c>task list|run|pause|resume</c>) and its runs (<c>run
/// list|show|cancel</c>), as a person does them on the Runner's screens and as an agent does them for them on the console's MCP endpoint. They call the same code as the management API's routes
/// (<see cref="RunnerPublishing"/>, <see cref="RunnerControl"/>, the run store), so a call is audited and refused there as the route's is. The pipeline checks each operation's needs; nothing here
/// compares a role: reading needs <c>viewer</c>, starting, pausing, resuming and cancelling need <c>operator</c>, and publishing needs <c>admin</c>.
/// A task that creates, alters or drops tables is not started by <c>task run</c>: it starts only on the console's signed approval of its statements.
/// Design: docs/agent-tools.md#the-runners-tools
/// </summary>
/// <param name="state">The Runner's state: the runs and their logs.</param>
/// <param name="publishing">The publish service the routes use.</param>
/// <param name="engine">The running engine: its control of the tasks and its channels.</param>
/// <param name="callers">The person as the audit and the publishing API see them.</param>
public sealed class RunnerOperations(StateDatabase state, RunnerPublishing publishing, Func<RunnerHost> engine, RunnerOperationCallers callers)
{
    /// <summary>The most bytes of files a <c>package publish</c> carries in its input, decoded; a larger version is published from the Runner's Packages screen, which uploads file by file.</summary>
    public const int MaxInlineBytes = 4 * 1024 * 1024;

    public Operation<RunnerNoInput, RunnerPackageList> PackageList => new("package", "list", "Lists the packages this Runner holds, with the version each channel serves", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(new RunnerPackageList([.. (publishing.List()["definitions"] as JsonArray ?? []).OfType<JsonObject>().Select(Summary)])))
    {
        Text = list => list.Packages.Count == 0 ? "This Runner holds no package." : string.Join('\n', list.Packages.Select(p => $"{p.Name}  {string.Join(", ", p.Channels.Where(c => c.Active is not null).Select(c => $"{c.Channel} v{c.Active}"))}")),
    };

    public Operation<RunnerPackageInput, RunnerPackageDetail> PackageShow => new("package", "show", "Shows a package: its versions, what each channel serves and how its slots are bound", EffectClass.OfflineOnly,
        (_, input, _) => Task.FromResult(Detail(publishing.Describe(input.Package) ?? throw new OperationFailedException($"This Runner holds no package '{input.Package}'.") { Reason = OperationFailures.NotFound })))
    {
        TargetInput = ["package"],
        Text = p => $"{p.Name}: version {p.LatestVersion}; {string.Join(", ", p.Channels.Select(c => $"{c.Channel} serves {(c.Active is { } a ? "v" + a : "nothing")}"))}",
    };

    public Operation<RunnerPackagePublishInput, RunnerPackagePublished> PackagePublish => new("package", "publish",
        "Publishes a version of a package to a channel: its manifest and files, served at once or staged until every runner is ready", EffectClass.RepoFilesOnly,
        async (caller, input, cancellation) =>
        {
            var shared = callers.Publishing(caller);
            var artifacts = new JsonArray();
            var uploaded = 0;
            long inline = 0;
            foreach (var file in input.Files)
            {
                if (file.ContentBase64 is { } content)
                {
                    byte[] bytes;
                    try { bytes = Convert.FromBase64String(content); }
                    catch (FormatException ex) { throw new OperationFailedException($"The content of {file.Path} is not base64.", ex); }
                    inline += bytes.Length;
                    if (inline > MaxInlineBytes)
                        throw new OperationFailedException($"The files given with their content are more than {MaxInlineBytes / (1024 * 1024)} MiB; publish a larger version from the Runner's Packages screen, or name the files the Runner holds by sha256 and size.");
                    var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
                    if (!publishing.HasArtifact(sha))
                    {
                        using var stream = new MemoryStream(bytes, writable: false);
                        var stored = await publishing.Api.StoreArtifactAsync(sha, stream, file.MediaType, shared, cancellation).ConfigureAwait(false);
                        Answered(stored.Status, stored.Body);
                        uploaded++;
                    }
                    artifacts.Add(new JsonObject { ["path"] = file.Path, ["sha256"] = sha, ["size"] = bytes.LongLength, ["media_type"] = file.MediaType });
                }
                else if (file is { Sha256: { } held, Size: { } size })
                {
                    if (!publishing.HasArtifact(held)) throw new OperationFailedException($"This Runner holds no file {held} (for {file.Path}); give its content_base64 instead.") { Reason = OperationFailures.NotFound };
                    artifacts.Add(new JsonObject { ["path"] = file.Path, ["sha256"] = held.ToLowerInvariant(), ["size"] = size, ["media_type"] = file.MediaType });
                }
                else throw new OperationFailedException($"The file {file.Path} has neither content_base64 nor sha256 and size.");
            }

            var body = new JsonObject { ["manifest"] = input.Manifest, ["channel"] = input.Channel, ["artifacts"] = artifacts, ["note"] = input.Note };
            if (input.Mode is { } mode) body["mode"] = mode;
            if (input.ExpectedVersion is { } expected) body["expected_version"] = expected;
            if (input.DependsOn is { Count: > 0 } depends) body["depends_on"] = new JsonArray([.. depends.Select(d => (JsonNode?)JsonValue.Create(d))]);
            var answer = await publishing.Api.HandleAsync("PUT", $"definitions/{RunnerPublishing.Kind}/{Uri.EscapeDataString(input.Package)}", body.ToJsonString(), shared, cancellation).ConfigureAwait(false);
            var published = Answered(answer.Status, answer.Body);
            return new RunnerPackagePublished(input.Package, input.Channel, Number(published, "version") ?? 0, published["changed"] is JsonValue c && c.TryGetValue<bool>(out var changed) && changed,
                Text(published, "mode") ?? "", Text(published, "signature") ?? "", uploaded);
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        TargetInput = ["package"],
        ChannelInput = "channel",
        Text = p => p.Changed ? $"Published {p.Package} version {p.Version} to {p.Channel} ({p.Mode})." : $"{p.Package} version {p.Version} in {p.Channel} is the same; nothing changed.",
    };

    public Operation<RunnerNoInput, RunnerChannelList> ChannelList => new("channel", "list", "Lists the channels this Runner serves, with the packages each serves and their versions", EffectClass.OfflineOnly,
        (_, _, _) =>
        {
            var served = (publishing.List()["definitions"] as JsonArray ?? []).OfType<JsonObject>().Select(Summary).ToList();
            return Task.FromResult(new RunnerChannelList([.. engine().Channels.Order(StringComparer.Ordinal).Select(channel => new RunnerChannelLine(channel,
                [.. served.SelectMany(p => p.Channels.Where(c => c.Channel == channel && c.Active is not null).Select(c => $"{p.Name}@{c.Active}"))]))]));
        })
    {
        Text = list => string.Join('\n', list.Channels.Select(c => $"{c.Channel}: {(c.Packages.Count == 0 ? "nothing" : string.Join(", ", c.Packages))}")),
    };

    public Operation<RunnerTaskListInput, RunnerTaskList> TaskList => new("task", "list", "Lists the tasks this Runner schedules: when each runs next, its last run, and whether it is paused", EffectClass.OfflineOnly,
        (_, input, _) => Task.FromResult(new RunnerTaskList([.. Control().Status().Tasks
            .Where(t => (input.Package is null || t.Task.Package == input.Package) && (input.Channel is null || t.Task.Channel == input.Channel))
            .Select(t => new RunnerTaskLine(t.Task.Package, t.Task.Channel, t.Task.Task, t.Version, t.NextDue, t.Running, t.Queued, t.Paused, t.LastRun?.Id.ToString(),
                t.LastRun is { } last ? RunOutcomeNames.Of(last.Run.Outcome) : null, t.Problem, t.Ddl))])))
    {
        ChannelInput = "channel",
        Text = list => list.Tasks.Count == 0 ? "No task is scheduled." : string.Join('\n', list.Tasks.Select(t => $"{t.Package}/{t.Channel}/{t.Task}{(t.Paused ? " (paused)" : "")}")),
    };

    /// <summary>
    /// The traits of starting, pausing, resuming and cancelling a run: they change what runs on the Runner's data, and hand the caller no row of it, so they write data and read none
    /// (an agent data rule on <c>reads-data</c> leaves them alone; the approval of a change still asks).
    /// </summary>
    private const Traits DataWrite = Traits.WritesData;

    public Operation<RunnerTaskRunInput, RunnerTaskStarted> TaskRun => new("task", "run", "Starts a run of a task now, apart from its schedule; run show tells how it went. A task that creates, alters or drops tables starts only when the console sends it with the statements a person approved", EffectClass.TargetDataWrites,
        async (caller, input, cancellation) =>
        {
            var task = TaskOf(input.Package, input.Channel, input.Task);
            var control = Control();
            var actor = callers.Actor(caller);
            if (task.Package == MetadataPackage.Name)
                throw new OperationFailedException($"The built-in package {MetadataPackage.Name} reads through another package's slot; the console starts it for the screen that asks.") { Reason = OperationFailures.Conflict };
            var version = string.IsNullOrWhiteSpace(input.Version) ? null : input.Version.Trim();
            var inputs = input.Inputs ?? new Dictionary<string, string>();
            // a task that creates, alters or drops tables starts only on the console's signed approval of the exact statements a person read; a dry run of a task that declares one writes nothing, so it needs none
            // Design: docs/agent-tools.md#the-runners-tools
            ControlApprovalRecord? approval = null;
            if (await control.IsDdlAsync(task, version, cancellation).ConfigureAwait(false) == true
                && !(input.DryRun && await control.SupportsDryRunAsync(task, version, cancellation).ConfigureAwait(false) == true))
            {
                var verdict = input.Statements is null ? ControlApprovalResult.Refused(ControlApprovalFailure.Missing, "the call carries no statements a person approved")
                    : ControlApproval?.Invoke(task, version, inputs, input.Statements) ?? ControlApprovalResult.Refused(ControlApprovalFailure.Missing, "no console is paired with this Runner to approve it");
                if (!verdict.Approved)
                {
                    control.Refused(RunnerControl.RunVerb, task, actor, $"a DDL task starts only on the control service's signed request: {verdict.Detail}");
                    throw new OperationFailedException($"{task} creates, alters or drops tables, so it starts only from the console after a person approves its statements ({verdict.Detail}). It was not started.") { Reason = OperationFailures.Forbidden };
                }
                approval = verdict.Approval;
            }
            RunNowResult started;
            try
            {
                started = version is null
                    ? control.RunNow(task, inputs, actor, input.DryRun, approval: approval, recordHttp: input.RecordHttp)
                    : await control.RunVersionAsync(task, version, inputs, actor, input.DryRun, ct: cancellation, approval: approval, recordHttp: input.RecordHttp).ConfigureAwait(false);
            }
            catch (UnknownTaskException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.NotFound }; }
            catch (RunRequestRefusedException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.BadRequest }; }
            if (!started.Queued) throw new OperationFailedException($"{task} is queued or running already.") { Reason = OperationFailures.Conflict };
            return new RunnerTaskStarted(task.ToString(), started.RunId!.Value.ToString(), await control.RunWarningAsync(task, version, input.RecordHttp, cancellation).ConfigureAwait(false)) { Version = version };
        })
    {
        Traits = DataWrite,
        Needs = [Need.OnServer(OperationRoles.Operator)],
        TargetInput = ["package"],
        ChannelInput = "channel",
        Text = started => $"Queued run {started.Run} of {started.Task}." + (started.Warning is { } warning ? " " + warning : ""),
    };

    public Operation<RunnerTaskInput, RunnerTaskPaused> TaskPause => Pausing("pause", "Pauses a task's schedule: it is not started on its schedule until it is resumed", paused: true);

    public Operation<RunnerTaskInput, RunnerTaskPaused> TaskResume => Pausing("resume", "Resumes a task's schedule after a pause", paused: false);

    private Operation<RunnerTaskInput, RunnerTaskPaused> Pausing(string verb, string summary, bool paused) => new("task", verb, summary, EffectClass.TargetDataWrites,
        (caller, input, _) =>
        {
            var task = TaskOf(input.Package, input.Channel, input.Task);
            try
            {
                if (paused) Control().Pause(task, callers.Actor(caller));
                else Control().Resume(task, callers.Actor(caller));
            }
            catch (UnknownTaskException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.NotFound }; }
            return Task.FromResult(new RunnerTaskPaused(task.ToString(), paused));
        })
    {
        Traits = DataWrite,
        Needs = [Need.OnServer(OperationRoles.Operator)],
        TargetInput = ["package"],
        ChannelInput = "channel",
        Text = done => done.Paused ? $"{done.Task} is paused." : $"{done.Task} runs on its schedule again.",
    };

    public Operation<RunnerRunListInput, RunnerRunList> RunList => new("run", "list", "Lists the runs of this Runner's tasks, newest first", EffectClass.OfflineOnly,
        (_, input, _) =>
        {
            foreach (var (what, value) in new[] { ("package", input.Package), ("channel", input.Channel), ("task", input.Task) })
                if (value is not null && !PackageManifestValidator.NameRule.IsMatch(value)) throw new OperationFailedException($"'{value}' is not a {what} name.");
            if (input.Task is not null && (input.Package is null || input.Channel is null)) throw new OperationFailedException("A task filter needs the package and the channel.");
            RunOutcome? outcome = null;
            if (input.Outcome is { } text)
                outcome = RunOutcomeNames.TryParse(text, out var parsed) ? parsed
                    : throw new OperationFailedException(RunOutcomeNames.NotAnOutcome(text));
            if (input.Limit is < 1 or > 500) throw new OperationFailedException("limit is a whole number from 1 to 500.");
            // a task's history is by its deployment, whatever its channel was called when each run ran; without a task, by the channel's name at the time
            var filter = input.Task is null
                ? new RunQuery(RunnerNames.EngineService, Package: input.Package, Channel: input.Channel)
                : TaskDeployments.RunsOf(state, new TaskRef(input.Package!, input.Channel!, input.Task), RunnerNames.EngineService);
            var runs = new RunStore(state, RunnerNames.EngineService).Read(filter with { Outcome = outcome, Limit = input.Limit ?? 50 });
            return Task.FromResult(new RunnerRunList([.. runs.Select(Line)]));
        })
    {
        ChannelInput = "channel",
        Text = list => list.Runs.Count == 0 ? "No run." : string.Join('\n', list.Runs.Select(r => $"{r.Id}  {r.Package}/{r.Channel}/{r.Task}  {r.Outcome}")),
    };

    public Operation<RunnerRunShowInput, RunnerRunShown> RunShow => new("run", "show", "Shows one run and its log: how it ended, or the lines it has written so far", EffectClass.OfflineOnly,
        (_, input, _) =>
        {
            var id = RunId(input.Run);
            var runs = new RunStore(state, RunnerNames.EngineService);
            if (runs.Get(id) is not { } run || run.Service != RunnerNames.EngineService) throw new OperationFailedException($"There is no run {id}.") { Reason = OperationFailures.NotFound };
            return Task.FromResult(new RunnerRunShown(Line(run), [.. runs.Logs(id, input.After, 200).Select(l => new RunnerRunLogLine(l.Id, l.At, l.Level, l.Message))]));
        })
    {
        TargetInput = ["run"],
        Text = shown => $"Run {shown.Run.Id} of {shown.Run.Package}/{shown.Run.Channel}/{shown.Run.Task}: {shown.Run.Outcome}{(shown.Run.Failure is { } f ? ": " + f : ".")}{(shown.Run.FailureId is { } id ? $" (failure {id})" : "")}",
    };

    // Design: docs/integrations.md#recordings-of-a-run
    public Operation<RunnerRunInput, RunnerRunRecordings> RunRecordings => new("run", "recordings",
        "Lists what a recorded run kept of each HTTP slot: how many requests, how large, and why recording stopped early", EffectClass.OfflineOnly,
        (_, input, _) =>
        {
            var id = RunId(input.Run);
            if (new RunStore(state, RunnerNames.EngineService).Get(id) is not { } run || run.Service != RunnerNames.EngineService) throw new OperationFailedException($"There is no run {id}.") { Reason = OperationFailures.NotFound };
            return Task.FromResult(new RunnerRunRecordings(id.ToString(),
                [.. new HttpRecordingStore(state).List(id).Select(r => new RunnerRunRecordingLine(r.Slot, r.Connection, r.Entries, r.Size, r.Stopped, r.RecordedAt))]));
        })
    {
        TargetInput = ["run"],
        Text = list => list.Recordings.Count == 0 ? $"Run {list.Run} kept no recording." : string.Join('\n', list.Recordings.Select(r => $"{r.Slot}  {r.Entries} requests  {r.Size} bytes{(r.Stopped is { } why ? "  stopped early: " + why : "")}")),
    };

    // a recording holds what the API answered, which is data: an operator's, as starting a recorded run is
    public Operation<RunnerRunRecordingInput, RunnerRunRecording> RunRecording => new("run", "recording",
        "Reads one slot's recording of a recorded run, an http-recording/1 file without secrets or sign-in headers, to add to a draft's tests with recording add", EffectClass.OfflineOnly,
        (_, input, _) =>
        {
            var id = RunId(input.Run);
            var file = new HttpRecordingStore(state).Read(id, input.Slot)
                ?? throw new OperationFailedException($"The run {id} has no recording of the slot '{input.Slot}' (it was not recorded, or the retention removed it).") { Reason = OperationFailures.NotFound };
            return Task.FromResult(new RunnerRunRecording(id.ToString(), input.Slot, System.Text.Encoding.UTF8.GetString(file)));
        })
    {
        Needs = [Need.OnServer(OperationRoles.Operator)],
        Traits = Traits.ReadsData,
        TargetInput = ["run"],
        Text = read => read.Content,
    };

    public Operation<RunnerRunInput, RunnerRunCancelled> RunCancel => new("run", "cancel", "Stops a run: one not started is cancelled, one that runs is asked to stop; it is not retried", EffectClass.TargetDataWrites,
        (caller, input, _) =>
        {
            var id = RunId(input.Run);
            var (outcome, task) = Control().CancelRun(id, callers.Actor(caller));
            return outcome switch
            {
                RunCancelOutcome.Unknown => throw new OperationFailedException(RunCancelText.Unknown(id)) { Reason = OperationFailures.NotFound },
                RunCancelOutcome.AlreadyEnded => throw new OperationFailedException(RunCancelText.AlreadyEnded(id)) { Reason = OperationFailures.Conflict },
                _ => Task.FromResult(new RunnerRunCancelled(id.ToString(), task?.ToString(), RunCancelText.State(outcome))),
            };
        })
    {
        Traits = DataWrite,
        Needs = [Need.OnServer(OperationRoles.Operator)],
        TargetInput = ["run"],
        Text = done => $"The run {done.Run} is {done.State}.",
    };

    public Operation<RunnerBindingSetInput, RunnerBindings> BindingSet => new("binding", "set",
        "Binds a package's slots to connections in a channel; a production connection shared with another channel is refused until the bind confirms it", EffectClass.RepoFilesOnly,
        async (caller, input, cancellation) =>
        {
            var body = new JsonObject { ["slots"] = new JsonObject([.. input.Slots.Select(s => KeyValuePair.Create(s.Key, (JsonNode?)JsonValue.Create(s.Value)))]) };
            if (input.ExpectedRevision is { } revision) body["expected_revision"] = revision;
            if (input.Confirm is { Count: > 0 } confirm) body["confirm"] = new JsonArray([.. confirm.Select(c => (JsonNode?)JsonValue.Create(c))]);
            if (input.Note is { } note) body["note"] = note;
            var answer = await publishing.Api.HandleAsync("PUT", $"bindings/{Uri.EscapeDataString(input.Channel)}/{RunnerPublishing.Kind}/{Uri.EscapeDataString(input.Package)}", body.ToJsonString(), callers.Publishing(caller), cancellation).ConfigureAwait(false);
            return Bindings(input.Package, input.Channel, Answered(answer.Status, answer.Body));
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        TargetInput = ["package"],
        ChannelInput = "channel",
        Text = b => $"{b.Package} in {b.Channel}: {string.Join(", ", b.Bindings.Select(x => $"{x.Slot} -> {x.BoundTo}"))}",
    };

    public Operation<RunnerBindingRemoveInput, RunnerBindingRemoved> BindingRemove => new("binding", "remove", "Unbinds one slot of a package in a channel", EffectClass.RepoFilesOnly,
        async (caller, input, cancellation) =>
        {
            var answer = await publishing.Api.HandleAsync("DELETE", $"bindings/{Uri.EscapeDataString(input.Channel)}/{RunnerPublishing.Kind}/{Uri.EscapeDataString(input.Package)}/{Uri.EscapeDataString(input.Slot)}", null, callers.Publishing(caller), cancellation).ConfigureAwait(false);
            var removed = Answered(answer.Status, answer.Body);
            return new RunnerBindingRemoved(input.Package, input.Channel, input.Slot, removed["removed"] is JsonValue r && r.TryGetValue<bool>(out var was) && was);
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        TargetInput = ["package"],
        ChannelInput = "channel",
        Traits = TraitTable.For(EffectClass.RepoFilesOnly) | Traits.Deletes,
        Text = b => b.Removed ? $"{b.Slot} of {b.Package} in {b.Channel} is unbound." : $"{b.Slot} of {b.Package} in {b.Channel} was not bound.",
    };

    public Operation<RunnerNoInput, RunnerPublishSettings> SettingShow => new("setting", "show", "Shows the Runner's publishing settings: whether versions must be signed, whether production needs a trial run, the largest file, the tasks' limits", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(Settings()))
    { Text = SettingsText };

    public Operation<RunnerSettingSetInput, RunnerPublishSettings> SettingSet => new("setting", "set", "Sets require_signatures, require_trial_run or the tasks' limits on this Runner", EffectClass.RepoFilesOnly,
        (caller, input, _) =>
        {
            bool Flag() => input.Value ?? throw new OperationFailedException($"{input.Setting} takes value: true or false.");
            switch (input.Setting)
            {
                case RunnerPublishing.RequireSignaturesSetting: publishing.SetRequireSignatures(Flag(), callers.Actor(caller)); break;
                case RunnerPublishing.RequireTrialRunSetting: publishing.SetRequireTrialRun(Flag(), callers.Actor(caller)); break;
                case RunnerPublishing.LimitsSetting:
                    var limits = LimitsOf(input.Limits ?? throw new OperationFailedException($"{RunnerPublishing.LimitsSetting} takes limits: the default, the ceiling and the packages' entries."));
                    try { publishing.SetLimits(limits, callers.Actor(caller)); }
                    catch (RunnerPublishException ex) { throw new OperationFailedException(ex.Message, ex); }
                    break;
                default: throw new OperationFailedException($"setting is {RunnerPublishing.RequireSignaturesSetting}, {RunnerPublishing.RequireTrialRunSetting} or {RunnerPublishing.LimitsSetting}.");
            }
            return Task.FromResult(Settings());
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        TargetInput = ["setting"],
        AsksEveryTime = true,
        Text = SettingsText,
    };

    private RunnerPublishSettings Settings() => new(publishing.RequireSignatures, publishing.RequireTrialRun, publishing.MaxArtifactBytes, LimitsOf(publishing.GroupLimits));

    private static string SettingsText(RunnerPublishSettings s)
    {
        static string Values(RunnerLimitValues? v) => v is null ? "-" : string.Join(", ", new[] { v.Timeout, v.MemoryMb is { } m ? $"{m} MiB" : null, v.Cpu is { } c ? $"{c.ToString(System.Globalization.CultureInfo.InvariantCulture)} CPU" : null }.OfType<string>().DefaultIfEmpty("-"));
        var packages = s.Limits.Packages is { Count: > 0 } list ? "; " + string.Join("; ", list.Select(p => $"{p.Package}: {Values(new RunnerLimitValues(p.Timeout, p.MemoryMb, p.Cpu))}")) : "";
        return $"require_signatures: {s.RequireSignatures}; require_trial_run: {s.RequireTrialRun}; limits default: {Values(s.Limits.Default)}; ceiling: {Values(s.Limits.Ceiling)}{packages}";
    }

    /// <summary>The group's limits as the operations show them.</summary>
    private static RunnerLimits LimitsOf(Execution.GroupLimits limits)
    {
        static RunnerLimitValues? Values(Execution.LimitValues v) => v.IsEmpty ? null : new(v.Timeout is { } t ? PackageManifestWriter.Duration(t) : null, v.MemoryMb, v.Cpu);
        return new(Values(limits.Default), Values(limits.Ceiling),
            limits.Packages.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new RunnerPackageLimits(p.Key, p.Value.Timeout is { } t ? PackageManifestWriter.Duration(t) : null, p.Value.MemoryMb, p.Value.Cpu)).ToList());
    }

    /// <summary>The limits an operation was given, checked as <c>runner.yaml</c> checks them.</summary>
    private static Execution.GroupLimits LimitsOf(RunnerLimits input)
    {
        var leaves = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string prefix, string? timeout, int? memory, decimal? cpu)
        {
            if (timeout is not null) leaves[prefix + ".timeout"] = timeout.Trim();
            if (memory is { } m) leaves[prefix + ".memory_mb"] = m.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (cpu is { } c) leaves[prefix + ".cpu"] = c.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        if (input.Default is { } d) Add("default", d.Timeout, d.MemoryMb, d.Cpu);
        if (input.Ceiling is { } c) Add("ceiling", c.Timeout, c.MemoryMb, c.Cpu);
        foreach (var p in input.Packages ?? [])
        {
            if (leaves.Keys.Any(k => k.StartsWith("packages." + p.Package + ".", StringComparison.Ordinal))) throw new OperationFailedException($"The package '{p.Package}' is listed twice in the limits.");
            Add("packages." + p.Package, p.Timeout, p.MemoryMb, p.Cpu);
        }
        try { return RunnerGroupConfig.Limits(leaves, "the limits"); }
        catch (DbDataKit.Web.Trust.GroupConfigException ex) { throw new OperationFailedException(ex.Message, ex); }
    }

    public Operation<RunnerLabelListInput, RunnerInstanceLabels> LabelList => new("label", "list", "Lists the labels of an instance of this Runner's group, each with who set it", EffectClass.OfflineOnly,
        (_, input, _) =>
        {
            var (status, body) = RunnerGroupApi.ReadLabels(state, InstanceOf(input.Instance));
            return Task.FromResult(Labels(Answered(status, body)));
        })
    { TargetInput = ["instance"] };

    public Operation<RunnerLabelSetInput, RunnerInstanceLabels> LabelSet => new("label", "set", "Sets the labels an administrator gives the machine of a running instance, as a whole list, kept in runner.yaml; the tasks that ask for a label run where it is", EffectClass.RepoFilesOnly,
        (caller, input, _) =>
        {
            var (status, body) = RunnerGroupApi.SetLabels(state, publishing.Config, RunnerNames.ServiceId, InstanceOf(input.Instance), input.Labels, callers.Actor(caller));
            return Task.FromResult(Labels(Answered(status, body)));
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        TargetInput = ["instance"],
        Text = l => $"{l.Instance}: {string.Join(", ", l.Labels.Select(x => x.Label))}",
    };

    public Operation<RunnerLineageInput, LineageView> LineageShow => new("lineage", "show",
        "Shows this Runner's lineage: its packages' deployments, the outside systems their tasks read and write, the tables their designs name, and the newest run along each edge", EffectClass.OfflineOnly,
        (_, _, _) =>
        {
            var running = engine();
            try
            {
                var (graph, problems, runs, definitions) = RunnerDeploymentLineage.BuildWithDesign(state, RunnerIdentity.InstanceId(state), running.Group, running.Lease, ConnectionOf, channels: running.ReleaseChannels);
                return Task.FromResult(LineageView.Of(graph, runs, problems, definitions));
            }
            catch (LineageGraphException ex) { throw new OperationFailedException($"The deployment lineage cannot be built: {ex.Message}", ex); }
        });

    /// <summary>The Runner's connection of a name, which names the tables of a package's design lineage by the connection a channel binds to their slot; null names them by the slot (as the lineage route does).</summary>
    public Func<string, DbDataKit.Connections.ConnectionDefinition?>? ConnectionOf { get; init; }

    /// <summary>Where the Runner keeps the failures of its own requests (its log, <c>DbDataKit.Logs</c>); <c>failure show</c> reads them and the failures kept with its runs, and <c>log search</c> searches the log.</summary>
    public DbDataKit.Failures.IFailureDetails? RequestFailures { get; init; }

    /// <summary>How the host tries a connection for <see cref="ConnectionTest"/>; none in a host that opens no connection, where the operation says so.</summary>
    public RunnerConnectionTester? ConnectionTester { get; init; }

    /// <summary>
    /// Checks the console's signed approval the call of <c>task run</c> carries for a run of a task that creates, alters or drops tables: the task, the version (null for the served one), every input and the statements.
    /// The host reads the approval from the call (the header <see cref="ControlRunApprovals.Header"/>) and checks it with its <see cref="ControlRunApprovalVerifier"/>. Null: no such run is ever approved.
    /// </summary>
    public Func<TaskRef, string?, IReadOnlyDictionary<string, string>, string, ControlApprovalResult>? ControlApproval { get; init; }

    /// <summary>
    /// <c>connection test</c>: opens a connection this Runner holds with the login it resolves in its own store (a vault, a Kerberos account, an ODBC proxy, as a run would), and says how far it got. For a SQL Server
    /// connection the answer lists the databases the login can open, which the console's connection form offers to pick from.
    /// Design: docs/integrations.md#the-form-of-a-connection
    /// </summary>
    public Operation<RunnerConnectionTestInput, RunnerConnectionTested> ConnectionTest => new("connection", "test",
        "Opens a connection this Runner holds with the login it resolves here and says how far it got; for SQL Server it lists the databases the login can open", EffectClass.TargetReadOnly,
        async (_, input, cancellation) =>
        {
            var role = string.IsNullOrWhiteSpace(input.Role) ? "default" : input.Role.Trim();
            if (role is not ("default" or "read" or "write")) throw new OperationFailedException("The role is default, read or write.");
            if (string.IsNullOrWhiteSpace(input.Connection)) throw new OperationFailedException("Name the connection.");
            if (ConnectionTester is not { } tester) throw new OperationFailedException("This Runner opens no connection to test.");
            return await tester(input.Connection.Trim(), role, cancellation).ConfigureAwait(false);
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        TargetInput = ["connection"],
        Traits = Traits.ReadsDefinitions,
        Text = t => t.Databases is { Count: > 0 } d ? $"{t.Message} Databases: {string.Join(", ", d)}." : t.Message,
    };

    /// <summary><c>failure show</c>, over the failures of the Runner's requests and those kept with its runs, and <c>log search</c> over the Runner's log.</summary>
    public DbDataKit.Web.FailureOperations Failures => _failures ??= new(new RunFailureDetails(RequestFailures, state), RequestFailures as DbDataKit.Logs.LogBook);

    private DbDataKit.Web.FailureOperations? _failures;

    /// <summary>
    /// The screens' routes of a run's recordings, which call <see cref="RunRecordings"/> and <see cref="RunRecording"/> as the person the console's token names:
    /// <c>GET /api/v1/runs/{id}/http-recordings</c> answers the list, and <c>.../{slot}</c> the file itself, for a download.
    /// </summary>
    public void MapRecordingRoutes(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, OperationPipeline pipeline, Func<Microsoft.AspNetCore.Http.HttpContext, OperationCaller?> callerOf)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(callerOf);
        async Task<Microsoft.AspNetCore.Http.IResult> Call<TIn, TOut>(Operation<TIn, TOut> operation, JsonObject input, Microsoft.AspNetCore.Http.HttpContext context, Func<JsonNode, Microsoft.AspNetCore.Http.IResult> answer) where TOut : class
        {
            if (callerOf(context) is not { } caller)
                return Microsoft.AspNetCore.Http.Results.Json(new JsonObject { ["error"] = "Sign in first.", ["kind"] = OperationErrorKinds.Caller }, statusCode: Microsoft.AspNetCore.Http.StatusCodes.Status401Unauthorized);
            var result = await pipeline.InvokeAsync(operation, caller, input, cancellation: context.RequestAborted);
            return result.Error is { } error ? OperationEndpoints.Refused(error) : answer(result.Output!);
        }
        Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions.MapGet(endpoints, "/api/v1/runs/{id:guid}/http-recordings", (Guid id, Microsoft.AspNetCore.Http.HttpContext context) =>
            Call(RunRecordings, new JsonObject { ["run"] = id.ToString() }, context, output => Microsoft.AspNetCore.Http.Results.Json(output)));
        Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions.MapGet(endpoints, "/api/v1/runs/{id:guid}/http-recordings/{slot}", (Guid id, string slot, Microsoft.AspNetCore.Http.HttpContext context) =>
            Call(RunRecording, new JsonObject { ["run"] = id.ToString(), ["slot"] = slot }, context,
                output => Microsoft.AspNetCore.Http.Results.Text((string)output["content"]!, HttpRecordingStore.MediaType)));
    }

    /// <summary>Every operation of the Runner, in the order of its golden list.</summary>
    public IReadOnlyList<Operation> All =>
    [
        PackageList, PackageShow, PackagePublish,
        ChannelList,
        TaskList, TaskRun, TaskPause, TaskResume,
        RunList, RunShow, RunRecordings, RunRecording, RunCancel,
        BindingSet, BindingRemove,
        SettingShow, SettingSet,
        LabelList, LabelSet,
        LineageShow,
        ConnectionTest,
        .. Failures.All,
    ];

    private string InstanceOf(string? instance) =>
        !string.IsNullOrWhiteSpace(instance) ? instance.Trim()
        : engine().InstanceId?.ToString() ?? throw new OperationFailedException("This Runner has not joined its group yet; name the instance.");

    private static RunnerInstanceLabels Labels(JsonObject answer) => new(Text(answer, "instance") ?? "", Text(answer, "host"),
        [.. (answer["labels"] as JsonArray ?? []).OfType<JsonObject>().Select(l => new RunnerLabel(Text(l, "label") ?? "", Text(l, "source") ?? ""))],
        [.. (answer["added"] as JsonArray ?? []).Select(l => (string?)l ?? "")], [.. (answer["removed"] as JsonArray ?? []).Select(l => (string?)l ?? "")]);

    private RunnerControl Control() =>
        engine().Control ?? throw new OperationFailedException("The runner is starting; try again in a moment.");

    private static TaskRef TaskOf(string package, string channel, string task) =>
        TaskRef.Problem(package, channel, task) is { } problem ? throw new OperationFailedException(problem) : new TaskRef(package, channel, task);

    private static Guid RunId(string text) =>
        Guid.TryParse(text, out var id) ? id : throw new OperationFailedException($"'{text}' is not a run id.") { Reason = OperationFailures.NotFound };

    private static RunnerRunLine Line(StoredRun run) => new(run.Id.ToString(), run.Package, run.PackageVersion, run.Channel,
        run.Task ?? (TaskRef.TryParse(run.Run.JobId, out var parsed) ? parsed.Task : run.Run.JobId), RunOutcomeNames.Of(run.Run.Outcome), run.Run.Started, run.Run.Finished,
        run.Run.Failure?.Message, run.Isolation, run.Run.Failure?.Id, run.ParentRunId?.ToString());

    // the publishing API answers in the route's words; a refusal or a failure is the operation's, with the status the route gives
    private static JsonObject Answered(int status, JsonNode? body)
    {
        if (status is >= 200 and < 300 && body is JsonObject json) return json;
        throw new OperationFailedException(body is JsonObject o && o["error"] is { } e ? e.ToString() : $"The Runner answered {status}.")
        {
            Reason = status switch { 403 => OperationFailures.Forbidden, 404 => OperationFailures.NotFound, 409 => OperationFailures.Conflict, _ => null },
        };
    }

    private static RunnerBindings Bindings(string package, string channel, JsonObject answer) => new(package, channel,
        [.. (answer["bindings"] as JsonArray ?? []).OfType<JsonObject>().Select(b => new RunnerBindingSlot(Text(b, "slot") ?? "", Text(b, "bound_to") ?? "", Number(b, "revision") ?? 0))]);

    private static RunnerPackageSummary Summary(JsonObject row) => new(Text(row, "name") ?? "", Number(row, "latest_version") ?? 0, Text(row, "owner"), Channels(row),
        [.. (row["waiting_versions"] as JsonArray ?? []).OfType<JsonValue>().Select(v => v.GetValue<int>())]);

    private static RunnerPackageDetail Detail(JsonObject described) => new(Text(described, "name") ?? "", Text(described, "owner"), Number(described, "latest_version") ?? 0,
        [.. (described["versions"] as JsonArray ?? []).OfType<JsonObject>().Select(v => new RunnerPackageVersion(Number(v, "version") ?? 0, Text(v, "published_by"),
            DateTimeOffset.TryParse(Text(v, "published_at"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : default,
            Text(v, "note"), Number(v, "files") ?? 0, v["isolation"] is JsonObject isolation ? Text(isolation, "runs_as") : null))],
        Channels(described),
        [.. (described["bindings"] as JsonArray ?? []).OfType<JsonObject>().Select(b => new RunnerPackageBinding(Text(b, "channel") ?? "", Text(b, "slot") ?? "", Text(b, "bound_to") ?? ""))]);

    private static IReadOnlyList<RunnerPackageChannel> Channels(JsonObject row) =>
        [.. (row["channels"] as JsonArray ?? []).OfType<JsonObject>().Select(c => new RunnerPackageChannel(Text(c, "channel") ?? "", Number(c, "active"), Number(c, "previous"), Number(c, "staged")))];

    private static string? Text(JsonObject node, string name) => node[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static int? Number(JsonObject node, string name) => node[name] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;
}
