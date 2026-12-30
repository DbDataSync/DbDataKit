using System.Text.Json;
using DbDataKit.Connections;
using DbDataKit.State;

namespace DbDataKit.Runner.Api;

/// <summary>What <see cref="RunnerConnectionService.Put"/> did: the copy, or the HTTP status that refused it with the words and, for a definition that does not load, the loader's lines (never the value that was in the text).</summary>
public sealed record ConnectionPutResult(ConnectionCopy? Copy, int Status, string? Error, IReadOnlyList<string> Diagnostics)
{
    public bool Ok => Copy is not null;
}

/// <summary>
/// The copies of console connections a runner keeps, as a service the management API (<see cref="RunnerConnectionCopyApi"/>) and the console's embedded runner both call, so a connection handed over in process takes the same path (the strict
/// loader, the audit with the name and version only) as one handed over through the relay. Plan 27a IX23.
/// </summary>
public sealed class RunnerConnectionService(StateDatabase state, string serviceId = RunnerNames.ServiceId)
{
    public const string PutVerb = "runner.connection.put";
    public const string DeleteVerb = "runner.connection.delete";

    private readonly ConnectionCopies _copies = new(state);
    private readonly AuditLog _audit = new(state, serviceId);

    public ConnectionCopies Copies => _copies;

    public ConnectionPutResult Put(string name, string? definition, RunnerActor actor)
    {
        var check = ConnectionCopyRules.Check(name, definition, "this runner");
        if (!check.Ok)
        {
            Record(PutVerb, actor, name, AuditEvent.Refused, new { status = check.Status });
            return new ConnectionPutResult(null, check.Status, check.Error, check.Diagnostics);
        }

        var copy = _copies.Put(name, check.Definition!.KindName, definition!, actor.Id);
        Record(PutVerb, actor, name, AuditEvent.Ok, new { version = copy.Version, kind = copy.Kind });
        return new ConnectionPutResult(copy, 200, null, []);
    }

    public bool Delete(string name, RunnerActor actor)
    {
        var removed = _copies.Delete(name);
        if (removed) Record(DeleteVerb, actor, name, AuditEvent.Ok, null);
        return removed;
    }

    public void RefuseRole(string verb, RunnerActor actor, string name) => Record(verb, actor, name, AuditEvent.Refused, new { status = 403 });

    /// <summary>Records a refusal of a copy for a reason of the runner's own (its address is not on the outbound list).</summary>
    public void Refuse(string verb, RunnerActor actor, string name, string reason) => Record(verb, actor, name, AuditEvent.Refused, new { status = 400, reason });

    private void Record(string verb, RunnerActor actor, string target, string outcome, object? detail) =>
        _audit.Record(new AuditEvent("person", actor.Id, verb, outcome, ViaKind: actor.ViaKind, ViaId: actor.ViaId, TargetKind: "connection", TargetId: target, Detail: detail is null ? null : JsonSerializer.Serialize(detail)));
}
