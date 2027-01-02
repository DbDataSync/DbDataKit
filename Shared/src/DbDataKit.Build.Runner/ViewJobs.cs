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

/// <summary>What the tests task is started with: the tests to run (names or files, comma separated; blank: every test), their tags and their kind.</summary>
public sealed record TestsViewInput(string Tests = "", string Tags = "", string Kind = "");

/// <summary>What the status task is started with: the connection, and a refresh plan to see only that plan's line.</summary>
public sealed record StatusViewInput(string Connection, string Plan = "");

/// <summary>What the compare task is started with: the connection and table, what it is compared with (another table, schema or connection), the key, the columns compared and left out, whether values are read and how many sample rows.</summary>
public sealed record CompareViewInput(string Connection, string Table, string Against = "", string AgainstSchema = "", string AgainstConnection = "", string Key = "", bool ShowValues = false,
    string Columns = "", string ExcludeColumns = "", int Limit = DiffCommand.DefaultLimit);

/// <summary>What the inspect task is started with: the connection.</summary>
public sealed record InspectViewInput(string Connection);

/// <summary>What the monitor task is started with: the connection, a refresh plan to see its runs, how many rows of each history, a lane, one event in detail and whether only what needs attention is shown.</summary>
public sealed record MonitorViewInput(string Connection, string Plan = "", int Last = 10, string Lane = "", string Event = "", bool Attention = false);

/// <summary>What the semantic check task is started with: the connection, whether the breaking keys are read and how many.</summary>
public sealed record SemanticCheckViewInput(string Connection, bool ShowValues = false, int Limit = 10);

/// <summary>What the key map task is started with: the connection and key, the mapping to look at (its integer, text or parts, or text it contains), whether the business keys are read and how many.</summary>
public sealed record KeyMapShowViewInput(string Connection, string Key, string Value = "", string Text = "", string Parts = "", string Contains = "", bool ShowValues = false, int Limit = BuildViews.KeyMapLimit);

/// <summary>The shared run of the views: the command in this process with the read logins the slots fill, its document recorded as the run's step; a refusal or a finding is the document's to say, not a failure.</summary>
public abstract class ViewJob<TInput> : RunnerJob<TInput, NoProgress, NoSlots>
{
    internal abstract string View { get; }

    /// <summary>
    /// Whether the view's document is the run's answer, which the console passes to the person who started the run and nothing keeps (Design: docs/authoring-metadata.md#rows-and-trials-are-answered-never-kept).
    /// The step then records the document without its values (<see cref="BuildViews.WithoutValues"/>) and the run's log gets no output line.
    /// </summary>
    internal virtual bool AnswersRows => false;

    protected override async Task RunAsync(CancellationToken ct)
    {
        var project = Environment.GetEnvironmentVariable(RefreshJob.PackageDirectoryVariable);
        if (string.IsNullOrWhiteSpace(project) || !Directory.Exists(project))
            throw new TaskFailureException(TaskFailureKind.Permanent, $"The package directory ({RefreshJob.PackageDirectoryVariable}) is not set or does not exist; a view runs from the project the package holds.");

        var inputs = InputBinder.ToStrings(Input);
        if (BuildViews.Refusal(View, inputs) is { } refusal) throw new TaskFailureException(TaskFailureKind.Permanent, $"{View}: {refusal}");
        if (Run.DryRun)
        {
            Run.WouldDo($"read {View} of the project ({string.Join(' ', BuildViews.Arguments(View, inputs, "<package>").Take(4))}); nothing is written");
            return;
        }

        var call = BuildViews.Call(View, inputs, project);
        Status($"{View} {(inputs.TryGetValue("connection", out var c) ? c : "")}".TrimEnd());
        var invoked = await System.Threading.Tasks.Task.Run(() => RefreshJob.Invoke(call, Environment.GetEnvironmentVariable, Run, keepMessages: !AnswersRows, slots: Slots), ct).ConfigureAwait(false);
        var (exit, document) = (invoked.Exit, invoked.Document);
        using var _ = document;
        JsonObject recorded;
        if (AnswersRows)
        {
            await AnswerAsync(new { view = View, exit_code = exit, document = document.RootElement }, ct).ConfigureAwait(false);
            using var kept = BuildViews.WithoutValues(document);
            recorded = BuildViews.Recorded(View, exit, kept);
        }
        else recorded = BuildViews.Recorded(View, exit, document);
        await Step(BuildViews.Result, recorded).Repeatable().RunAsync(_ => Task.FromResult(recorded), ct).ConfigureAwait(false);
        // findings (drift, a failing test, rows that differ) are what a view is asked for: the document says them; a command that could not run at all fails the run
        if (exit is not (CommandExit.Ok or CommandExit.Findings))
        {
            var said = RefreshJob.Describe(document);
            if (said.Length == 0) said = string.Join(" ", (AnswersRows ? RefreshJob.Lines(document, "errors") : RefreshJob.Lines(document, "messages").Concat(RefreshJob.Lines(document, "errors"))).TakeLast(5));
            throw new TaskFailureException(exit == CommandExit.Busy ? TaskFailureKind.Temporary : TaskFailureKind.Permanent, $"`{string.Join(' ', call.Arguments.TakeWhile(a => a != "--project"))}` ended with exit code {exit}. {said}".TrimEnd());
        }
    }
}

/// <summary>Runs the project's tests (`project tests run`) on the runner and records their document.</summary>
[RunnerTask(BuildViews.Tests)]
public sealed class TestsViewJob : ViewJob<TestsViewInput>
{
    internal override string View => BuildViews.Tests;
}

/// <summary>Reads where a connection stands (`connection status`) with the read login and records the document.</summary>
[RunnerTask(BuildViews.Status)]
public sealed class StatusViewJob : ViewJob<StatusViewInput>
{
    internal override string View => BuildViews.Status;
}

/// <summary>Compares two tables (`connection compare`) with the read logins and records the document.</summary>
[RunnerTask(BuildViews.Compare)]
public sealed class CompareViewJob : ViewJob<CompareViewInput>
{
    internal override string View => BuildViews.Compare;

    internal override bool AnswersRows => true;
}

/// <summary>Says whether the tool can use a connection, and if not why (`connection inspect`), with the logins the slots fill, and records the document.</summary>
[RunnerTask(BuildViews.Inspect)]
public sealed class InspectViewJob : ViewJob<InspectViewInput>
{
    internal override string View => BuildViews.Inspect;
}

/// <summary>Reads a connection's events, DDL and load history and what needs attention (`connection monitor`) and records the document.</summary>
[RunnerTask(BuildViews.Monitor)]
public sealed class MonitorViewJob : ViewJob<MonitorViewInput>
{
    internal override string View => BuildViews.Monitor;
}

/// <summary>Runs the data checks of the semantic models against a connection (`connection check`) and records the document.</summary>
[RunnerTask(BuildViews.SemanticCheck)]
public sealed class SemanticCheckViewJob : ViewJob<SemanticCheckViewInput>
{
    internal override string View => BuildViews.SemanticCheck;

    internal override bool AnswersRows => true;
}

/// <summary>Reads the map of a key kept in the target (`connection key-map show`) and records the document.</summary>
[RunnerTask(BuildViews.KeyMapShow)]
public sealed class KeyMapShowViewJob : ViewJob<KeyMapShowViewInput>
{
    internal override string View => BuildViews.KeyMapShow;

    internal override bool AnswersRows => true;
}
