using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataKit.Jobs.Api;
using DbDataKit.Runner;
using DbDataKit.Jobs;
using DbDataKit.State;
using DbDataKit.Build.Commands;
using DbDataKit.Build.Commands.Runner;

namespace DbDataKit.Build.Runner;

/// <summary>What the preflight is started with: the connections whose status is read, comma separated (the default the manifest gives is every connection the plans use).</summary>
public sealed record PreflightInput(string Connections = "");

/// <summary>Reads the status of each connection the plans use and records its findings (<see cref="BuildPreflight"/>); a finding is the document's to say, not a failure of the run.</summary>
[RunnerTask(Preflight.TaskName)]
public sealed class PreflightJob : RunnerJob<PreflightInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var project = Environment.GetEnvironmentVariable(RefreshJob.PackageDirectoryVariable);
        if (string.IsNullOrWhiteSpace(project) || !Directory.Exists(project))
            throw new TaskFailureException(TaskFailureKind.Permanent, $"The package directory ({RefreshJob.PackageDirectoryVariable}) is not set or does not exist; the preflight runs from the project the package holds.");
        var (connections, refusal) = BuildPreflight.Connections(Input.Connections);
        if (refusal is not null) throw new TaskFailureException(TaskFailureKind.Permanent, $"{Preflight.TaskName}: {refusal}");
        var reads = BuildPreflight.ReplicationReads(project);
        if (Run.DryRun)
        {
            Run.WouldDo($"read the status of {string.Join(", ", connections)} (connection status){(reads.Count == 0 ? "" : ", compare the bindings of the models that read a replication mapping's table and ask whether each mapping can be run")}; nothing is written");
            return;
        }

        foreach (var connection in connections)
        {
            Status($"{Preflight.TaskName} {connection}");
            var call = BuildViews.Call(BuildViews.Status, new Dictionary<string, string> { ["connection"] = connection }, project);
            var (exit, document, failure) = await System.Threading.Tasks.Task.Run(() => RefreshJob.Invoke(call, Environment.GetEnvironmentVariable, Run, slots: Slots), ct).ConfigureAwait(false);
            using var _ = document;
            // a command that failed names the detail the run kept, so an administrator reads the database's own message beside the finding
            var findings = BuildPreflight.Findings(connection, exit, document).Select(f => failure is not null && f.Severity == Preflight.Error && f.Failure is null ? f with { Failure = failure } : f);
            var recorded = Preflight.Document($"status {connection}", findings, JsonNode.Parse(document.RootElement.GetRawText()));
            await Step(BuildPreflight.Result, recorded).Repeatable().RunAsync(_ => Task.FromResult(recorded), ct).ConfigureAwait(false);
        }

        if (reads.Count == 0) return;
        Status($"{Preflight.TaskName} {BuildPreflight.MappingRunsPart}");
        var runs = await BuildPreflight.MappingRunFindingsAsync(DbDataKit.Build.Models.RecordedReplications.Read(project), Run.StartRefusalAsync, ct).ConfigureAwait(false);
        var asked = Preflight.Document(BuildPreflight.MappingRunsPart, runs);
        await Step(BuildPreflight.Result, asked).Repeatable().RunAsync(_ => Task.FromResult(asked), ct).ConfigureAwait(false);

        Status($"{Preflight.TaskName} {BuildPreflight.ReplicationsPart}");
        var bindings = await BuildPreflight.ReplicationFindingsAsync(reads, Run.Package, Run.SlotBindingAsync, ct).ConfigureAwait(false);
        var compared = Preflight.Document(BuildPreflight.ReplicationsPart, bindings);
        await Step(BuildPreflight.Result, compared).Repeatable().RunAsync(_ => Task.FromResult(compared), ct).ConfigureAwait(false);
    }
}
