using System.Collections.Concurrent;

namespace DbDataKit.Monitoring;

/// <summary>The links a peer of the suite depends on, by name: every peer reports each it has through <see cref="LinkBook"/>.</summary>
public static class LinkNames
{
    /// <summary>The peer's calls to the console for its policy and the revocation list.</summary>
    public const string Policy = "policy";

    /// <summary>The peer's calls to the console to renew its certificate.</summary>
    public const string Renewal = "renewal";

    /// <summary>The peer's vault, which it reads its secrets from.</summary>
    public const string Vault = "vault";

    /// <summary>An ODBC proxy the peer reads sources through.</summary>
    public const string Proxy = "proxy";

    /// <summary>A Gateway the peer notifies of changed data or lineage.</summary>
    public const string Gateway = "gateway";

    /// <summary>The host service of the peer's machine.</summary>
    public const string Host = "host";

    /// <summary>The Raft cluster of the zone's OpenBao node the host runs: whether its autopilot says the cluster is healthy.</summary>
    public const string Raft = "raft";

    /// <summary>The snapshots the host takes of its zone's OpenBao cluster: the newest one's age, or that none are kept.</summary>
    public const string Snapshot = "snapshot";
}

/// <summary>Why a call over a link failed, in a few classes a person acts on differently.</summary>
public enum LinkFailure
{
    /// <summary>The other end could not be reached: a name that does not resolve, a refused connection, a firewall, a time-out.</summary>
    Network,

    /// <summary>The TLS handshake failed: a certificate was refused at one end.</summary>
    Certificate,

    /// <summary>The other end answered and refused the call (403, a revoked or unknown certificate, a rule that does not allow it).</summary>
    Refused,

    /// <summary>The other end answered with an error of its own (5xx), or an answer this peer could not use.</summary>
    Answer,
}

/// <summary>
/// What a peer knows of one link it depends on: when a call over it last worked, when one last failed and why, and the deadline the link's freshness
/// sets (the policy's staleness ceiling, a certificate's end, a cached secret's limit), after which the peer stops doing something.
/// </summary>
/// <param name="Link">One of <see cref="LinkNames"/>.</param>
/// <param name="Peer">The other end, as a person recognises it (an address, a suite name).</param>
/// <param name="LastSuccess">When a call last worked; null for never.</param>
/// <param name="LastFailure">When a call last failed; null for never.</param>
/// <param name="FailingSince">The first failure after the last success; null while the link works.</param>
/// <param name="Reason">The class of the last failure.</param>
/// <param name="Message">The last failure's message.</param>
/// <param name="Deadline">When the peer stops doing something unless the link works before; null for no deadline.</param>
/// <param name="AtDeadline">What stops at <paramref name="Deadline"/>, in words ("secret reads, source reads and calls from peers stop").</param>
public sealed record LinkHealth(
    string Link,
    string Peer,
    DateTimeOffset? LastSuccess,
    DateTimeOffset? LastFailure,
    DateTimeOffset? FailingSince,
    LinkFailure? Reason,
    string? Message,
    DateTimeOffset? Deadline,
    string? AtDeadline)
{
    /// <summary>How long a link may fail before Monitoring warns.</summary>
    public static readonly TimeSpan WarnAfter = TimeSpan.FromHours(1);

    /// <summary>How long before a deadline Monitoring raises an error.</summary>
    public static readonly TimeSpan ErrorBefore = TimeSpan.FromDays(1);

    /// <summary>
    /// What Monitoring says of the link at <paramref name="now"/>: an error from a day before its deadline, a warning once it has failed for an hour,
    /// nothing otherwise.
    /// </summary>
    public LinkFinding? Evaluate(DateTimeOffset now)
    {
        if (Deadline is { } deadline && deadline - now <= ErrorBefore)
            return new LinkFinding(Link, Peer, Severity.Error, deadline <= now
                ? $"{Link} ({Peer}): past its deadline of {deadline:u}{Stops()}{Failure()}."
                : $"{Link} ({Peer}): {Stops(fallback: "its deadline is")} at {deadline:u}, in {Hours(deadline - now)}, unless it works before{Failure()}.");
        if (FailingSince is { } since && now - since >= WarnAfter)
            return new LinkFinding(Link, Peer, Severity.Warning,
                $"{Link} ({Peer}): failing for {Hours(now - since)}{Failure()}" + (LastSuccess is { } ok ? $"; last worked at {ok:u}" : "; it never worked") +
                (Deadline is { } d ? $"; {Stops(fallback: "its deadline is")} at {d:u}." : "."));
        return null;
    }

    private string Stops(string? fallback = null) => AtDeadline is { } what ? (fallback is null ? $": {what}" : what) : fallback ?? "";

    private string Failure() => Reason is { } reason ? $" (last failure: {reason.ToString().ToLowerInvariant()}{(Message is { } m ? ", " + m : "")})" : "";

    private static string Hours(TimeSpan span) => span.TotalHours >= 48 ? $"{(int)span.TotalDays} days" : span.TotalHours >= 1 ? $"{(int)span.TotalHours} hours" : $"{(int)span.TotalMinutes} minutes";
}

/// <summary>What Monitoring says of one link: its severity and the sentence a person reads.</summary>
public sealed record LinkFinding(string Link, string Peer, Severity Severity, string Message);

/// <summary>
/// A peer's record of its links, in memory: each call over a link says whether it worked, and the code that knows a link's freshness sets its deadline.
/// The peer reports <see cref="All"/> with its status, and the console's Monitoring evaluates them (<see cref="LinkHealth.Evaluate"/>).
/// Design: docs/suite-trust.md#link-health
/// </summary>
public sealed class LinkBook(TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<(string Link, string Peer), LinkHealth> _links = new();

    /// <summary>A call over the link worked; <paramref name="deadline"/> replaces the link's deadline when given.</summary>
    public void Succeeded(string link, string peer, DateTimeOffset? deadline = null, string? atDeadline = null)
    {
        var now = _clock.GetUtcNow();
        _links.AddOrUpdate((link, peer),
            _ => new LinkHealth(link, peer, now, null, null, null, null, deadline, atDeadline),
            (_, held) => held with { LastSuccess = now, FailingSince = null, Deadline = deadline ?? held.Deadline, AtDeadline = deadline is null ? held.AtDeadline : atDeadline });
    }

    /// <summary>A call over the link failed for <paramref name="reason"/>.</summary>
    public void Failed(string link, string peer, LinkFailure reason, string message)
    {
        var now = _clock.GetUtcNow();
        _links.AddOrUpdate((link, peer),
            _ => new LinkHealth(link, peer, null, now, now, reason, message, null, null),
            (_, held) => held with { LastFailure = now, FailingSince = held.FailingSince ?? now, Reason = reason, Message = message });
    }

    /// <summary>Sets the link's deadline without a call: what the peer holds now ends then (a certificate read at the start, a cached secret).</summary>
    public void Deadline(string link, string peer, DateTimeOffset? deadline, string? atDeadline)
    {
        _links.AddOrUpdate((link, peer),
            _ => new LinkHealth(link, peer, null, null, null, null, null, deadline, atDeadline),
            (_, held) => held with { Deadline = deadline, AtDeadline = atDeadline });
    }

    /// <summary>
    /// The links as <c>GET /api/v1/links</c> and the host API's call <c>health</c> answer them, each with what Monitoring says of it at
    /// <paramref name="now"/>. A failure's own text (an address, a certificate's subject, a peer's answer) is given only when
    /// <paramref name="withMessages"/>; the viewer role sees its reason class.
    /// </summary>
    public System.Text.Json.Nodes.JsonArray Describe(DateTimeOffset now, bool withMessages) =>
    [
        .. All().Select(all =>
        {
            var l = withMessages ? all : all with { Message = null };
            var finding = l.Evaluate(now);
            return (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
            {
                ["link"] = l.Link,
                ["peer"] = l.Peer,
                ["last_success"] = l.LastSuccess,
                ["last_failure"] = l.LastFailure,
                ["failing_since"] = l.FailingSince,
                ["reason"] = l.Reason?.ToString().ToLowerInvariant(),
                ["message"] = l.Message,
                ["deadline"] = l.Deadline,
                ["at_deadline"] = l.AtDeadline,
                ["severity"] = finding?.Severity.ToString().ToLowerInvariant(),
                ["finding"] = finding?.Message,
            };
        }),
    ];

    /// <summary>Every link the peer recorded, by link and peer.</summary>
    public IReadOnlyList<LinkHealth> All() => [.. _links.Values.OrderBy(l => l.Link, StringComparer.Ordinal).ThenBy(l => l.Peer, StringComparer.Ordinal)];

    /// <summary>The classes of an exception a call over a link threw: the network, a refused certificate, or an answer.</summary>
    public static LinkFailure Classify(Exception exception)
    {
        for (var each = exception; each is not null; each = each.InnerException)
        {
            if (each is System.Security.Authentication.AuthenticationException) return LinkFailure.Certificate;
            if (each is System.Net.Sockets.SocketException or TimeoutException or TaskCanceledException) return LinkFailure.Network;
        }
        return exception is HttpRequestException { StatusCode: null } ? LinkFailure.Network : LinkFailure.Answer;
    }
}
