using DbDataKit.Agents.Runner;
using DbDataKit.Jobs;
using DbDataKit.Jobs.Api;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Runner.Agents;

/// <summary>The input of <c>evaluate</c>: the agent whose set runs.</summary>
public sealed record EvaluateInput(string Agent);

/// <summary>
/// Runs the evaluation set of the agent its input names (<see cref="RunnerEvaluation"/>): each case on the model the agent's slot is bound to in the run's channel, its tool calls answered from the case's fixtures. The Runner keeps the
/// result under the run's id; the answer of the run is its score.
/// </summary>
[RunnerTask(AgentsPackage.Evaluate)]
public sealed class EvaluateJob : RunnerJob<EvaluateInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var result = await RunnerEvaluation.RunAsync(Agents, Input.Agent, Run.Channel, ct);
        Status($"{result.Passed} of {result.Total} passed, score {result.Score:0.##}");
        Run.Log.LogInformation("The evaluation of {Agent} version {Version} in {Channel}: score {Score:0.##}, {Passed} of {Total} passed, {NotJudged} not judged, on {Model}.",
            result.Agent, result.AgentVersion, result.Channel, result.Score, result.Passed, result.Total, result.NotJudged, result.Model);
        await AnswerAsync(new { id = result.Id, agent = result.Agent, version = result.AgentVersion, channel = result.Channel, score = result.Score, passed = result.Passed, total = result.Total, not_judged = result.NotJudged }, ct);
    }
}
