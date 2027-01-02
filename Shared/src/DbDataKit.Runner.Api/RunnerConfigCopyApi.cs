using System.Text.Json;
using DbDataKit.Delivery;
using DbDataKit.Config.Git;
using DbDataKit.Config.Yaml;
using DbDataKit.Connections;
using DbDataKit.Connections.Bindings;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Runner.Api;

/// <summary>
/// The runner's local copy of its configuration folder in the console's configuration repository: the files of its <c>connections/</c> folder, which a run reads its connections
/// from, <c>runner.yaml</c>, the group's settings (<see cref="RunnerGroupConfig"/>), and <c>bindings.yaml</c>, the bindings of its packages' slots in each
/// channel with what an administrator allowed for them (<see cref="DefinitionBindingsFile"/>). The console reads the copy and puts its configuration folder in place through
/// <c>GET</c> and <c>PUT /api/v1/config/copy</c> (<see cref="ConfigCopyApi"/>), both an administrator's; a folder is taken only when every file in it loads
/// (each connection as a connection, <c>runner.yaml</c> as <c>runner/2</c>), and each folder taken or refused is in the runner's audit with the commit. The
/// runner keeps running from the files while the console is down.
/// Design: DbDataKit/README.md#the-servers-configuration
/// </summary>
public static class RunnerConfigCopyApi
{
    /// <summary>
    /// The paths of the runner's folder the copy owns. The retired channels list (<see cref="LifecycleFile.RetiredFileName"/>) stays one of them so that a
    /// folder the console sends without it takes an earlier copy of it away.
    /// </summary>
    public static readonly IReadOnlyList<string> Roots = ["connections/", RunnerGroupConfig.FileName, DefinitionBindingsFile.DefaultFileName, LifecycleFile.FileName, LifecycleFile.RetiredFileName, ServerAlertFolder.Folder, DbDataKit.Hosting.Startup.BackupSetNames.FileName];

    /// <summary>The install's lifecycle in the runner's copy under <paramref name="directory"/>, read again when the console sends a new one.</summary>
    public static LifecycleSource ChannelsOf(string directory) => new(directory);

    /// <summary>The runner's copy in its volume <paramref name="directory"/>, the folder that holds <c>connections/</c>, <c>runner.yaml</c> and <c>bindings.yaml</c>.</summary>
    public static LocalConfigCopy Open(string directory) => new(directory, Roots);

    /// <summary>
    /// Makes the copy's <c>bindings.yaml</c> the bindings of every publisher over <paramref name="state"/>, so the server, its scheduler and its command line read and write the
    /// bindings of the group's part.
    /// </summary>
    public static DefinitionBindingsFile UseBindings(StateDatabase state, LocalConfigCopy copy)
    {
        var file = new DefinitionBindingsFile(copy);
        DefinitionBindingStores.Use(state, file);
        return file;
    }

    /// <summary>
    /// Why the runner cannot run from these files, or null: <c>lifecycles/default.yaml</c> must read as <c>lifecycle/1</c> (the retired <c>channels.yaml</c>
    /// is refused, naming it), <c>runner.yaml</c> as <c>runner/2</c> with
    /// every channel it serves on that list, <c>bindings.yaml</c> as <c>definition-bindings/1</c>, and each other file must load as a connection
    /// (<c>connection/N</c>), as a run reads it.
    /// </summary>
    public static string? Check(IReadOnlyDictionary<string, string> files)
    {
        var problems = new List<string>();
        var list = DbDataKit.Dialect.ReleaseChannelList.Default;
        if (files.TryGetValue(LifecycleFile.FileName, out var channelsText))
        {
            try { list = LifecycleFile.Parse(channelsText, LifecycleFile.FileName); }
            catch (DbDataKit.Dialect.ReleaseChannelListException ex)
            {
                // recovery: the refusal names the file and the line, and the folder is not taken
                problems.Add(ex.Message);
            }
        }
        if (files.ContainsKey(LifecycleFile.RetiredFileName)) problems.Add(LifecycleFile.RetiredFileProblem(LifecycleFile.RetiredFileName));
        foreach (var (path, text) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (path is LifecycleFile.FileName or LifecycleFile.RetiredFileName) continue;
            if (path.StartsWith(ServerAlertFolder.Folder, StringComparison.Ordinal))
            {
                if (ServerAlertFolder.Check(path, text, list) is { } problem) problems.Add(problem);
                continue;
            }
            if (path == RunnerGroupConfig.FileName)
            {
                if ((RunnerGroupConfig.Check(text, path) ?? RunnerGroupConfig.CheckChannels(text, path, list)) is { } problem) problems.Add(problem);
                continue;
            }
            if (path == DefinitionBindingsFile.DefaultFileName)
            {
                if (DefinitionBindingsFile.Check(text, path) is { } problem) problems.Add(problem);
                continue;
            }
            if (!path.EndsWith(".yaml", StringComparison.Ordinal) && !path.EndsWith(".yml", StringComparison.Ordinal)) { problems.Add($"{path}: a connection is a .yaml file."); continue; }
            var load = ConnectionDefinitionLoader.LoadConnectionOfAnyKind(text, path);
            if (!load.Ok) problems.Add($"{path}: {string.Join(" ", load.Diagnostics.Where(d => d.Severity == ConfigSeverity.Error).Select(d => d.Line > 0 ? $"line {d.Line}: {d.Message}" : d.Message))}");
        }
        return problems.Count == 0 ? null : "The runner cannot run from these files: " + string.Join("; ", problems);
    }

    /// <summary>
    /// The copy as one instance of the runner's group (<see cref="GroupConfigCopy"/>): a configuration folder the console puts in place here is kept in the group's state, and
    /// every instance follows it. A runner on its own is a group of one. <paramref name="instanceName"/> names this instance in the list the console reads.
    /// </summary>
    public static GroupConfigCopy Group(LocalConfigCopy copy, StateDatabase state, string instanceName, Action? changed = null)
    {
        var settings = new GroupSettings(state);
        return new GroupConfigCopy(copy, settings.Get, settings.Put, instanceName, Check, applied: changed);
    }

    /// <summary>
    /// Follows the group's configuration folder every <see cref="GroupConfigCopy.Interval"/> until <paramref name="stopping"/>, logging a reason this instance does not
    /// take it once each time the reason changes. Call it once the host has started, so a host that fails to start leaves no timer behind.
    /// </summary>
    public static IDisposable Follow(GroupConfigCopy group, Action<string> log, CancellationToken stopping)
    {
        string? last = null;
        var timer = new Timer(_ =>
        {
            // a look already under way when the host stops ends without logging, since the log is being closed
            if (stopping.IsCancellationRequested) return;
            try
            {
                var why = group.Follow();
                if (why is not null && why != last && !stopping.IsCancellationRequested) log($"This instance does not hold its group's configuration: {why}");
                last = why;
            }
            catch (Exception ex)
            {
                // a timer callback that throws ends the process, so a failure is never let out: one while the host stops (its state may be gone) is dropped
                if (!stopping.IsCancellationRequested) log($"The group's configuration could not be followed: {ex}");
            }
        }, null, TimeSpan.FromSeconds(3), GroupConfigCopy.Interval);
        stopping.Register(() => timer.Dispose());
        return timer;
    }

    /// <param name="changed">Called after a configuration folder was put in place (the runner checks its connections again).</param>
    /// <param name="group">The copy as an instance of the runner's group; null serves the copy alone.</param>
    public static void Map(IEndpointRouteBuilder app, LocalConfigCopy copy, StateDatabase state, RunnerCallerResolver callerOf, string serviceId = RunnerNames.ServiceId, Action? changed = null,
        GroupConfigCopy? group = null)
    {
        var audit = new AuditLog(state, serviceId);
        app.MapMethods(ConfigCopyApi.Route, ["GET", "PUT"], async (HttpContext context) =>
        {
            var caller = callerOf(context);
            var method = context.Request.Method;
            if (!caller.Authorize(ServerRole.Admin).Allowed)
            {
                if (method == "PUT") Record(audit, caller.Actor, AuditEvent.Refused, new { status = 403 });
                return Results.Json(ConfigCopyApi.Error("This needs the admin role."), statusCode: 403);
            }
            string? body = null;
            if (method == "PUT")
                using (var reader = new StreamReader(context.Request.Body)) body = await reader.ReadToEndAsync(context.RequestAborted);
            var (status, answer) = ConfigCopyApi.Handle(copy, method, body, Check, _ => changed?.Invoke(), group);
            if (method == "PUT")
                Record(audit, caller.Actor, status == 200 ? AuditEvent.Ok : AuditEvent.Refused,
                    status == 200 ? new { commit = (string?)answer["held"]?["commit"] } : (object)new { status, reason = (string?)answer["error"] });
            return Results.Json(answer, statusCode: status);
        });
    }

    private static void Record(AuditLog audit, RunnerActor actor, string outcome, object detail) =>
        audit.Record(new AuditEvent("person", actor.Id, ConfigCopyApi.ApplyVerb, outcome, ViaKind: actor.ViaKind, ViaId: actor.ViaId, TargetKind: "config", TargetId: "connections/ runner.yaml",
            Detail: JsonSerializer.Serialize(detail)));
}
