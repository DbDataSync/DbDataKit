using DbDataKit.Monitoring;
using DbDataKit.State;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <summary>
/// What every service of the install did, read from one database (plan 29a Q19). The services that share the console's state database write their runs, audit
/// entries and notifications there and the console reads them with one query each; a service on a database of its own is not in the answer.
/// </summary>
[ApiController]
[Route("api/activity")]
public sealed class ActivityController(StateDatabase state) : ControllerBase
{
    [HttpGet("runs")]
    [Authorize(Policies.Viewer)]
    public IActionResult Runs([FromQuery] string? service, [FromQuery] string? job, [FromQuery] RunOutcome? outcome, [FromQuery] DateTimeOffset? before, [FromQuery] int limit = 100)
    {
        if (limit is < 1 or > 500) return BadRequest(new { error = "limit is between 1 and 500." });
        var runs = new RunStore(state, ConsoleState.ServiceId).Read(new RunQuery(service, job, outcome, StartedBefore: before, Limit: limit));
        return Ok(new { runs = runs.Select(r => new { id = r.Id, service = r.Service, job = r.Run.JobId, started = r.Run.Started, finished = r.Run.Finished, outcome = r.Run.Outcome, rows = r.Run.Rows, failedItem = r.Run.FailedItem, failureKind = r.Run.Failure?.Kind, failureMessage = r.Run.Failure?.Message }) });
    }

    [HttpGet("audit")]
    [Authorize(Policies.Admin)]
    public IActionResult Audit([FromQuery] string? service, [FromQuery] string? verbPrefix, [FromQuery] long? beforeId, [FromQuery] int limit = 100)
    {
        if (limit is < 1 or > 500) return BadRequest(new { error = "limit is between 1 and 500." });
        var entries = new AuditLog(state, ConsoleState.ServiceId).Read(new AuditQuery(BeforeId: beforeId, VerbPrefix: verbPrefix, ServiceId: service, Limit: limit));
        return Ok(new { entries = entries.Select(e => new { id = e.Id, service = e.ServiceId, at = e.At, actor = e.Entry.ActorId, verb = e.Entry.Verb, outcome = e.Entry.Outcome, targetKind = e.Entry.TargetKind, targetId = e.Entry.TargetId }) });
    }

    [HttpGet("notifications")]
    [Authorize(Policies.Viewer)]
    public IActionResult Notifications([FromQuery] long? sinceId)
    {
        return Ok(new { notifications = new NotificationFeedStore(state, ConsoleState.ServiceId, allServices: true).List(sinceId) });
    }
}
