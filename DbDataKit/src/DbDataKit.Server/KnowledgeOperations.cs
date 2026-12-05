using System.ComponentModel;
using DbDataKit.Agents;
using DbDataKit.Cli;
using DbDataKit.Knowledge;
using DbDataKit.Knowledge.Cli;
using DbDataKit.Operations;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server;

/// <summary>The input of an operation on the console's knowledge that takes nothing.</summary>
public sealed record KnowledgeNoInput;

/// <summary>What a publish of one knowledge project would check: the reader's diagnostics with file and line, and for each agent the project reaches, what it adds to what the agent is always given.</summary>
public sealed record KnowledgeCheckProject(string Name, bool Ok, int Items, IReadOnlyList<DiagnosticView> Diagnostics, IReadOnlyList<AgentReach> Reaches);

/// <summary>What <c>knowledge check</c> says of each of the console's knowledge projects that exists.</summary>
public sealed record KnowledgeCheckResult(IReadOnlyList<KnowledgeCheckProject> Projects);

/// <summary>An item whose subjects are all gone, so it reaches no agent.</summary>
public sealed record KnowledgeOrphan(string Project, string Id, string File, string? Owner, IReadOnlyList<string> Subjects);

public sealed record KnowledgeOrphanList(IReadOnlyList<KnowledgeOrphan> Orphans);

public sealed record KnowledgeContextInput(
    [property: Description("The agent's name, as its folder under agents/ names it.")] string Agent,
    [property: Description("The subjects in play, each as type:name, for example semantic-model:Sales or semantic-model:Sales/measure:revenue; none when left out.")] IReadOnlyList<string>? InPlay = null);

/// <summary>
/// The console's knowledge, as operations: check the two knowledge projects in its folder (the install's and the project's), list the items whose subjects are all gone, and say what an agent would be
/// given. Each reads definitions and needs <c>viewer</c>; the pipeline checks it. The Knowledge page calls them as the signed-in person, and an agent calls the same tools as its person.
/// Design: docs/agent-tools.md#the-consoles-mcp-endpoint
/// </summary>
public sealed class KnowledgeOperations(ConsoleKnowledge knowledge, IServiceProvider services)
{
    // resolved when called: the agents need the operations the console offers, which include these
    private ConsoleAgents Agents => services.GetRequiredService<ConsoleAgents>();

    public Operation<KnowledgeNoInput, KnowledgeCheckResult> Check => new("knowledge", "check",
        "Checks the console's knowledge projects as a publish would: the format with file and line, every subject against what exists, and the budget of each agent an item reaches", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(new KnowledgeCheckResult([.. knowledge.Check(Agents.BudgetInputs())
            .Select(p => new KnowledgeCheckProject(p.Name, p.Report.Ok, p.Report.Project.Items.Count, [.. p.Report.Diagnostics.Select(DiagnosticView.Of)], p.Report.Reaches))])))
    {
        Text = report => report.Projects.Count == 0 ? "There is no knowledge project to check."
            : string.Join('\n', report.Projects.Select(p => $"{p.Name}: {(p.Ok ? $"{p.Items} item(s) checked" : $"{p.Diagnostics.Count(d => d.Severity == "error")} error(s)")}")),
    };

    public Operation<KnowledgeNoInput, KnowledgeOrphanList> Orphans => new("knowledge", "orphans", "Lists the knowledge items whose subjects are all gone, so they reach no agent", EffectClass.OfflineOnly,
        (_, _, _) =>
        {
            if (!knowledge.HasCatalog)
                throw new OperationFailedException("This console has no catalog of what exists (knowledge-subjects.json), so no subject can be said to be gone. The Knowledge page's subjects tab makes one.");
            var catalog = knowledge.Catalog;
            var orphans = new List<KnowledgeOrphan>();
            foreach (var name in new[] { "install", "project" })
                if (knowledge.Folder(name) is { } folder && Directory.Exists(folder.Path))
                    orphans.AddRange(SubjectResolver.Orphans(folder.Project.Items, catalog).Select(i => new KnowledgeOrphan(name, i.Id, i.File, i.Owner, [.. i.About.Select(a => a.Key)])));
            return Task.FromResult(new KnowledgeOrphanList(orphans));
        })
    {
        Text = list => list.Orphans.Count == 0 ? "No item is orphaned." : string.Join('\n', list.Orphans.Select(o => $"{o.File}: about {string.Join(", ", o.Subjects)}, all gone")),
    };

    public Operation<KnowledgeContextInput, ContextReport> Context => new("knowledge", "context",
        "Says what an agent would be given, in order, with each part's tokens against its budget, for the subjects in play", EffectClass.OfflineOnly,
        (_, input, _) =>
        {
            var inPlay = input.InPlay ?? [];
            if (inPlay.FirstOrDefault(s => KnowledgeSubject.TryParse(s) is null) is { } bad)
                throw new OperationFailedException($"'{bad}' is not a subject. Write it as type:name, for example semantic-model:Sales or semantic-model:Sales/measure:revenue.");
            return Task.FromResult(Agents.ContextFor(input.Agent, inPlay)
                ?? throw new OperationFailedException($"There is no agent named '{input.Agent}' that reads.") { Reason = OperationFailures.NotFound });
        })
    {
        TargetInput = ["agent"],
        Text = report => $"{report.Agent} is given {report.TotalTokens} tokens against a budget of {report.BudgetTokens}{(report.OverBudget ? ", over it" : "")}.",
    };

    /// <summary>The knowledge area's operations, in the order of the golden list of tools.</summary>
    public IReadOnlyList<Operation> All => [Check, Orphans, Context];
}
