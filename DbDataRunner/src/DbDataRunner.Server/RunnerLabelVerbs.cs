using DbDataKit.Runner;
using DbDataKit.Runner.Api;
using System.Text.Json;
using DbDataKit.Cli;
using DbDataKit.Monitoring;
using DbDataKit.State;

namespace DbDataRunner.Server;

/// <summary>
/// <c>dbdatakit-runner label add|remove|list</c>: the administrator's labels of the group's machines, kept in the <c>labels</c> section of the group's <c>runner.yaml</c> by machine name, so every runner on the machine has them and keeps them
/// when it restarts. A task that requires a label is claimed only by a runner that has it; a running server copies the file's labels at each heartbeat, and the instance named with <c>--instance</c> has a change made here at once. The labels a runner
/// reports about itself (<c>network:outside</c>, <c>os:linux</c>, <c>memory_limit:watched</c>) are read-only. <c>--instance</c> is an instance id (see <c>label list</c>) or <c>this</c>, the one live runner on this machine, and names its
/// machine; <c>--host</c> names a machine directly, which works with no runner running.
/// </summary>
public static class RunnerLabelVerbs
{
    private const string Where = "[--repo <server directory>]";
    public const string AddVerb = RunnerGroupApi.LabelAddVerb;
    public const string RemoveVerb = RunnerGroupApi.LabelRemoveVerb;

    public static Noun Create(Func<string, string?>? environment) => new("label", "Labels on the runners of the group: an administrator's labels of a machine route tasks that require them; reported capabilities are labels too, read-only",
    [
        new Verb("add", "Give the runners of a machine a label (name or name:value), kept in runner.yaml; tasks that require it can now run there, within a few seconds", EffectClass.RepoFilesOnly,
            $"<label> --instance <id|this> | --host <machine> {Where}", (args, context) => ChangeAsync(true, args, context, environment),
            DataSchemas.Object([("host", DataSchemas.String), ("label", DataSchemas.String), ("changed", DataSchemas.Boolean)], "host", "label", "changed")),
        new Verb("remove", "Take an administrator's label off the runners of a machine (a label a runner reports about itself cannot be removed)", EffectClass.RepoFilesOnly,
            $"<label> --instance <id|this> | --host <machine> {Where}", (args, context) => ChangeAsync(false, args, context, environment),
            DataSchemas.Object([("host", DataSchemas.String), ("label", DataSchemas.String), ("changed", DataSchemas.Boolean)], "host", "label", "changed")),
        new Verb("list", "The labels of the live runners of the group, or of one runner, each with who set it (admin or reported)", EffectClass.OfflineOnly,
            $"[--instance <id|this>] {Where}", (args, context) => ListAsync(args, context, environment),
            DataSchemas.Object([("instances", DataSchemas.ListOf(DataSchemas.Object([("id", DataSchemas.String), ("host", DataSchemas.String), ("labels", DataSchemas.StringList)], "id", "host", "labels")))], "instances")),
    ]);

    private static string DirectoryOf(CliArgs parsed, Func<string, string?>? environment) => Path.GetFullPath(parsed.Get("repo") ?? RunnerSettings.DefaultDirectory(environment));

    private static StateDatabase Open(CliArgs parsed, Func<string, string?>? environment)
    {
        var directory = DirectoryOf(parsed, environment);
        return RunnerState.Open(directory, RunnerSettings.StateFrom(directory, environment), environment, RunnerSettings.GroupOf(directory, parsed.Get("group")));
    }

    private static async Task<int> ChangeAsync(bool add, string[] args, CliContext context, Func<string, string?>? environment)
    {
        var verb = add ? "add" : "remove";
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "instance", "host", "repo", "group" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count != 1 || (parsed.Get("instance") is null) == (parsed.Get("host") is null))
        {
            await context.Error.WriteLineAsync($"Usage: label {verb} <label> --instance <id|this> | --host <machine> {Where}");
            return CliExit.Usage;
        }

        var label = RunnerLabels.Normalize(parsed.Words[0]);
        if (!RunnerGroupApi.IsLabel(label))
        {
            await context.Error.WriteLineAsync($"'{parsed.Words[0]}' is not a label: letters, digits and . _ : = - with no spaces, at most 64, such as gpu or network:outside.");
            return CliExit.Usage;
        }

        if (RunnerLabels.IsReportedKind(label))
        {
            await context.Error.WriteLineAsync($"'{label}' is of a kind the runner reports about itself (its capabilities) and cannot be {(add ? "set" : "removed")} by hand.");
            return CliExit.Failure;
        }

        // the state is needed to find an instance's machine and to copy the change to the machine's running instances; with --host and no state reachable, the file alone changes
        StateDatabase? state = null;
        try { state = Open(parsed, environment); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            if (parsed.Get("host") is null)
            {
                await context.Error.WriteLineAsync(ex.Message);
                return CliExit.Failure;
            }
        }

        string host;
        RunnerInstance? named = null;
        if (parsed.Get("instance") is { } which)
        {
            var (instance, problem) = Resolve(new RunnerInstances(state!), which);
            if (instance is null)
            {
                await context.Error.WriteLineAsync(problem);
                return CliExit.Failure;
            }

            named = instance;
            host = instance.Host;
        }
        else host = parsed.Get("host")!;

        var config = RunnerGroupConfig.Open(RunnerConfigCopyApi.Open(RunnerSettings.VolumeOf(DirectoryOf(parsed, environment), environment)));
        bool changed;
        try
        {
            var have = RunnerGroupConfig.AdminLabels(config).GetValueOrDefault(host) ?? [];
            changed = add != have.Contains(label, StringComparer.Ordinal);
            if (changed) RunnerGroupConfig.SetAdminLabels(config, host, add ? [.. have, label] : [.. have.Where(l => l != label)], RunnerActor.Local());
            if (changed && state is not null)
            {
                // the instance named has the change at once; every runner copies the file's labels at its next heartbeat
                if (named is not null) new RunnerInstances(state).ReplaceAdminLabels(named.Id, RunnerGroupConfig.AdminLabels(config).GetValueOrDefault(host) ?? []);
                new AuditLog(state, RunnerState.ServiceId).Record(new AuditEvent("person", RunnerActor.Local().Id, add ? AddVerb : RemoveVerb, AuditEvent.Ok, ViaKind: "command", TargetKind: named is null ? "host" : "instance", TargetId: named?.Id.ToString() ?? host,
                    Detail: JsonSerializer.Serialize(new { label, host })));
            }
        }
        catch (DbDataKit.Web.Trust.GroupConfigException ex)
        {
            await context.Error.WriteLineAsync(ex.Message);
            return CliExit.Failure;
        }

        context.Data["host"] = host;
        context.Data["label"] = label;
        context.Data["changed"] = changed;
        await context.Out.WriteLineAsync(changed
            ? $"{(add ? "Added" : "Removed")} '{label}' {(add ? "to" : "from")} the runners on {host} in {RunnerGroupConfig.FileName}. A running server notices within a few seconds."
            : add ? $"The runners on {host} have '{label}' already." : $"The runners on {host} do not have '{label}'.");
        return CliExit.Ok;
    }

    private static async Task<int> ListAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "instance", "repo", "group" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0)
        {
            await context.Error.WriteLineAsync($"Usage: label list [--instance <id|this>] {Where}");
            return CliExit.Usage;
        }

        StateDatabase state;
        try { state = Open(parsed, environment); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            await context.Error.WriteLineAsync(ex.Message);
            return CliExit.Failure;
        }

        var instances = new RunnerInstances(state);
        IReadOnlyList<RunnerInstance> chosen;
        if (parsed.Get("instance") is { } which)
        {
            var (instance, problem) = Resolve(instances, which);
            if (instance is null)
            {
                await context.Error.WriteLineAsync(problem);
                return CliExit.Failure;
            }

            chosen = [instance];
        }
        else chosen = instances.ListLive(new RunnerSettings("", new Uri(RunnerSettings.DefaultListen)).InstanceLease);

        if (chosen.Count == 0) await context.Out.WriteLineAsync("No live runner in this group.");
        var data = new List<Dictionary<string, object?>>();
        foreach (var instance in chosen)
        {
            var labels = instances.Labels(instance.Id);
            await context.Out.WriteLineAsync($"{instance.Id}  {instance.Host}  {(labels.Count == 0 ? "(no labels)" : string.Join("  ", labels.Select(l => l.Source == InstanceLabel.Admin ? l.Label : $"{l.Label} (reported)")))}");
            data.Add(new Dictionary<string, object?> { ["id"] = instance.Id.ToString(), ["host"] = instance.Host, ["labels"] = labels.Select(l => l.Label).ToList(), ["admin_labels"] = labels.Where(l => l.Source == InstanceLabel.Admin).Select(l => l.Label).ToList() });
        }

        context.Data["instances"] = data;
        return CliExit.Ok;
    }

    /// <summary>An instance id, or <c>this</c>: the one live runner on this machine.</summary>
    private static (RunnerInstance? Instance, string Problem) Resolve(RunnerInstances instances, string which)
    {
        var lease = new RunnerSettings("", new Uri(RunnerSettings.DefaultListen)).InstanceLease;
        if (which == "this")
        {
            var here = instances.ListLive(lease).Where(i => i.Host == Environment.MachineName).ToList();
            return here.Count switch
            {
                1 => (here[0], ""),
                0 => (null, $"No live runner on this machine ({Environment.MachineName}) in this group: start the server, or name an instance id (label list)."),
                _ => (null, $"More than one live runner on this machine: name one of {string.Join(", ", here.Select(i => i.Id))} with --instance."),
            };
        }

        if (!Guid.TryParse(which, out var id)) return (null, $"'{which}' is not an instance id: use an id from 'label list', or 'this'.");
        var found = instances.Get(id);
        return found is null || found.State != RunnerInstance.Running
            ? (null, $"No running instance {id} in this group: see 'label list'.")
            : (found, "");
    }
}
