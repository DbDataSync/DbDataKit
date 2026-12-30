using System.Text.Json;
using DbDataKit.Agents;
using DbDataKit.Agents.Publishing;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>
/// Promotion between the groups a console manages (plan 30 PB06): <see cref="DefinitionPromoter"/> run by the console over the shared publish API of two servers, each reached <b>as the signed-in person</b> (the token the relay signs, the roles
/// the person holds there, the server's own check on top): the source is read as a viewer, the target is written as a publisher or an administrator, and each server records the person as the actor of what it was asked. A registered server is reached
/// through <see cref="ConsoleRelay.SendAsAsync"/> (for a runner only the calls of <see cref="ServerProducts.RunnerRoutes"/> pass).
/// An agent's promotion is checked against the minimum evaluation score the console's agent policy sets for the target channel (<see cref="AgentPromotionGate"/>): when the source group's latest evaluation of the version is below it, or there is
/// none, the promotion is held with a warning that names the score (409, code <see cref="AgentPromotionGate.Code"/>) and goes on when the person sends it again confirming the evaluation. The console keeps the confirmation in its audit
/// (<see cref="EvaluationConfirmedVerb"/>) and in the note of the version the target publishes.
/// Design: docs/agent-tools.md#evaluation-on-a-runner
/// </summary>
public sealed class ConsolePromotions(ConsoleInstances instances, ConsoleRelay relay, ConsoleAgents agents, AuditLog audit)
{
    /// <summary>The console's audit verb of a promotion that went on after the person confirmed its evaluation warning.</summary>
    public const string EvaluationConfirmedVerb = "evaluation.confirm";

    /// <summary>The server a call names as a link as <paramref name="person"/> reaches it, or null when none is called that (a registered server, by id or name).</summary>
    public IDefinitionsLink? LinkFor(string server, RelayPerson person)
    {
        return instances.Registry.Find(server) is { } instance ? new RegisteredLink(relay, instance, person) : null;
    }

    /// <summary>
    /// Promotes <paramref name="request"/> from <paramref name="from"/> to <paramref name="to"/> as <paramref name="person"/>. A server that is not registered or a promotion a group refuses is a <see cref="DefinitionPromotionException"/> with the
    /// group's words; so is an agent whose evaluation warns, unless <paramref name="confirmEvaluation"/>. The result carries the warning the person confirmed.
    /// </summary>
    public async Task<ConsolePromotion> PromoteAsync(string from, string to, PromoteRequest request, RelayPerson person, CancellationToken ct, bool confirmEvaluation = false)
    {
        var source = LinkFor(from, person) ?? throw new DefinitionPromotionException($"No server '{from}' is registered.", 404, "not_found");
        var target = LinkFor(to, person) ?? throw new DefinitionPromotionException($"No server '{to}' is registered.", 404, "not_found");
        var minimum = request.Kind == AgentDefinitions.Agent ? agents.EvaluationMinimum(request.Name, request.ToChannel) : null;
        var warning = await AgentPromotionGate.WarningAsync(source, request, minimum, ct);
        if (warning is null) return new ConsolePromotion(await new DefinitionPromoter().PromoteAsync(source, target, request, null, ct), null);
        if (!confirmEvaluation)
            throw new DefinitionPromotionException($"{warning} To promote it anyway, send the promotion again confirming the evaluation; the console keeps your confirmation in its audit and in the version's note.", 409, AgentPromotionGate.Code);

        var confirmed = $"evaluation warning confirmed by {person.Name ?? person.Id}: {warning}";
        var done = await new DefinitionPromoter().PromoteAsync(source, target, request with { Note = request.Note is { Length: > 0 } note ? $"{note}; {confirmed}" : confirmed }, null, ct);
        audit.Record(new AuditEvent("user", person.Id, EvaluationConfirmedVerb, AuditEvent.Ok, ViaKind: "console", TargetKind: AgentDefinitions.Agent, TargetId: request.Name,
            Detail: JsonSerializer.Serialize(new { from, to, from_channel = request.FromChannel, to_channel = request.ToChannel, source_version = done.SourceVersion, target_version = done.TargetVersion, minimum, warning })));
        return new ConsolePromotion(done, warning);
    }

    /// <summary>
    /// Approves a version of trusted code that a promotion staged on <paramref name="server"/> and makes it active in <paramref name="channel"/>, as <paramref name="approver"/>, whose roles on that server
    /// the server checks and whose name it records.
    /// </summary>
    public async Task ApproveAndActivateAsync(string server, string kind, string name, int version, string channel, RelayPerson approver, CancellationToken ct)
    {
        var target = LinkFor(server, approver) ?? throw new DefinitionPromotionException($"No server '{server}' is registered.", 404, "not_found");
        await new DefinitionPromoter().ApproveAndActivateAsync(target, kind, name, version, channel, ct);
    }

    /// <summary>Whether <paramref name="server"/> holds the version, read as <paramref name="person"/>.</summary>
    public async Task<bool> HasVersionAsync(string server, string kind, string name, int version, RelayPerson person, CancellationToken ct)
    {
        var source = LinkFor(server, person) ?? throw new DefinitionPromotionException($"No server '{server}' is registered.", 404, "not_found");
        return await new DefinitionPromoter().HasVersionAsync(source, kind, name, version, ct);
    }

    private sealed class RegisteredLink(ConsoleRelay relay, RegisteredInstance instance, RelayPerson person) : IDefinitionsLink
    {
        public string Name => instance.Name;

        public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct) =>
            relay.SendAsAsync(instance, person.Id, person.Name, method, "api/v1/" + path, content, ct);
    }
}

/// <summary>A promotion the console made, and the evaluation warning the person confirmed for it (null when there was none).</summary>
public sealed record ConsolePromotion(Promotion Done, string? EvaluationWarning);
