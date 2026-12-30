using System.Text.Json;
using DbDataKit.Agents.Evaluation;
using DbDataKit.Jobs.Api;

namespace DbDataKit.Agents.Runner;

/// <summary>
/// An agent's evaluation set run in a Runner task: each case of the agent's <c>tests/evaluation/</c> is put to the agent as one conversation on the model the Runner holds for it in the run's channel, every tool call is answered from the case's
/// fixtures, and the suite's checks score it. No judge model is bound on a Runner, so a rubric is not judged and the run counts it; a check by name and a verified query's rows are not decided there either. The result is kept by
/// the Runner (<see cref="IRunAgents.RecordEvaluationAsync"/>), where a promotion of the agent's version reads its score.
/// Design: docs/agent-tools.md#evaluation-on-a-runner
/// </summary>
public static class RunnerEvaluation
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>Runs the set of <paramref name="agent"/> and keeps its result with the Runner; the result as it was kept. A set with no case that reads is refused naming the problems.</summary>
    public static async Task<EvaluationRunResult> RunAsync(IRunAgents agents, string agent, string channel, CancellationToken ct = default)
    {
        var loaded = await RunnerAgent.LoadAsync(agents, agent, ct).ConfigureAwait(false);
        var (cases, problems) = loaded.EvaluationCases();
        if (cases.Count == 0)
            throw new InvalidOperationException(problems.Count == 0
                ? $"The agent '{agent}' has no evaluation case: its version holds no tests/evaluation/*.yml."
                : $"No evaluation case of the agent '{agent}' reads: {string.Join(" ", problems.Select(p => p.ToString()))}");

        var opened = new List<HostedChatClient>();
        try
        {
            var host = new AgentEvaluationHost(evaluation =>
            {
                // each case is a conversation of its own, on a model handle of its own
                var prepared = loaded.Prepare([], out var models);
                lock (opened) opened.AddRange(models.Values);
                var startCost = 0m;
                return new EvaluationAgent(prepared.Client, prepared.Tools, prepared.Options, prepared.Context, null, prepared.Given, _ => models.Values.Sum(m => m.Cost) - startCost);
            });
            var result = await EvaluationRunner.RunAsync(cases, host, agent, loaded.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), channel, "runner", cancellation: ct).ConfigureAwait(false);
            var model = opened.Select(o => o.LastModel).LastOrDefault(m => m is not null);
            result = result with { Model = model };
            var id = await agents.RecordEvaluationAsync(JsonSerializer.Serialize(EvaluationRecords.Row(result), Web), ct).ConfigureAwait(false);
            return result with { Id = id };
        }
        finally
        {
            foreach (var client in opened) await client.DisposeAsync().ConfigureAwait(false);
        }
    }
}
