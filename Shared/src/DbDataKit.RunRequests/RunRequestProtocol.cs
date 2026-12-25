using System.Security.Cryptography;
using System.Text;

namespace DbDataKit.RunRequests;

/// <summary>
/// What a Gateway group and its linked Runner group say to each other when the Gateway asks for a run: the Runner's two routes, in its area <c>runs</c>
/// for trusted suite peers, and the words of their bodies.
/// <code>
/// POST {prefix}/run-requests        {"id": "…", "task": "billing/prod/resend-invoice", "inputs": {"invoice": "4711"}, "on_behalf_of": "Ada Lovelace"}
///      202 {"id": "…", "state": "queued"}      the run is queued under that id, or was already (the same id is never run twice)
///      409 {"code": "busy", …}                 a run of the task is queued or running and the task takes one at a time: ask again later
///      404 {"code": "unknown_task", …}         the Runner group serves no such task
///      422 {"code": "not_requestable", …}      the task is one a peer may not start (it changes table structure)
/// GET  {prefix}/run-requests/{id}   200 {"id", "task", "state": "queued" | "running" | "finished", "outcome"?, "succeeded"?, "message"?, "finished_at"?}
/// </code>
/// Design: docs/suite-trust.md#a-gateway-group-asks-its-runner-group-to-run-a-task
/// </summary>
public static class RunRequestProtocol
{
    /// <summary>The path of the requests under the Runner's management prefix.</summary>
    public const string Path = "run-requests";

    /// <summary>How long a request to the Gateway waits for the run to finish before it answers with the run's id instead.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long a request may wait in the Gateway's outbox for the Runner group to take it. A request still not taken then expires and never runs, so a
    /// click made long ago does not start a task when the Runner group comes back.
    /// </summary>
    public static readonly TimeSpan Expiry = TimeSpan.FromHours(1);

    /// <summary>The longest text of an input's value, and how many inputs a request may carry.</summary>
    public const int MaxInputLength = 4000, MaxInputs = 50;

    /// <summary>The longest name of the person a request is made for, as the Runner keeps it.</summary>
    public const int MaxOnBehalfOf = 200;

    /// <summary>The route of the requests under <paramref name="prefix"/> (<c>/api/v1</c>).</summary>
    public static string Route(string prefix) => prefix.TrimEnd('/') + "/" + Path;

    /// <summary>The words of a request's state as the Runner answers them.</summary>
    public static class States
    {
        public const string Queued = "queued";
        public const string Running = "running";
        public const string Finished = "finished";
    }

    /// <summary>The words of the Runner's refusals.</summary>
    public static class Codes
    {
        public const string Busy = "busy";
        public const string UnknownTask = "unknown_task";
        public const string NotRequestable = "not_requestable";
    }

    /// <summary>
    /// The id of the request a caller makes with <paramref name="key"/> (the idempotency key a page made when its popup opened) in the Gateway group
    /// <paramref name="group"/>: the same caller and key give the same id, so a request sent again is the same request and its task runs once.
    /// </summary>
    public static Guid IdOf(string group, string caller, string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"run-request\n{group}\n{caller}\n{key}"));
        // the layout of a version 8 UUID (RFC 9562): the bits are the hash's, with the version and variant set
        hash[6] = (byte)((hash[6] & 0x0F) | 0x80);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }
}
