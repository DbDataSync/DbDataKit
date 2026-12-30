using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataKit.State.Api;

/// <summary>Who calls the shared publish API: the id the audit and the version's publisher record, the roles, and for a client its id (the owner rules read it; null for a person signed in to a console).</summary>
public sealed record DefinitionsCaller(string Actor, bool Admin, bool Publisher, bool Viewer, string? ClientId = null)
{
    /// <summary>What the host knows of the caller beyond this (the runner's actor, for its audit); the API does not read it.</summary>
    public object? Context { get; init; }
}

/// <summary>An answer: the HTTP status and the JSON body (an error is <c>{error, code, message}</c>).</summary>
public sealed record DefinitionsResult(int Status, JsonObject Body);

/// <summary>What the API tells its host about each change, for the audit: the verb (<c>definition.publish</c>), the caller, kind, name, channel, the outcome (<c>ok</c> or <c>refused</c>) and a detail that never holds file content.</summary>
public delegate void DefinitionsAuditor(string verb, DefinitionsCaller caller, string kind, string name, string channel, string outcome, object? detail);

/// <summary>
/// The shared publish API (plan 30 PB02), generalised from the runner's: one set of calls for every kind a host's registry lists, relative to the host's <c>/api/v1</c>.
/// <code>
/// HEAD artifacts/{sha256}  |  PUT artifacts/{sha256}                           (the stream calls <see cref="HasArtifact"/> and <see cref="StoreArtifactAsync"/>)
/// GET  definitions                                                              every channel the group holds something under: the versions served or staged there, and the bindings   (viewer)
/// GET  definitions/{kind}                                                       what each channel serves of each definition of the kind        (viewer; a publisher alone sees the names it owns)
/// GET  definitions/{kind}/{name}                                                versions, what each channel serves, bindings                    (viewer)
/// PUT  definitions/{kind}/{name}      {manifest, artifacts[], depends_on[], channel, mode, expected_version, note, format}   (publisher: own definitions; admin)
/// GET  definitions/{kind}/{name}/versions/{n}                                   one version whole: manifest, files, depends_on, signature       (viewer; what a promotion to another group reads, PB06)
/// POST definitions/{kind}/{name}/activate|switch|rollback|retire|prune          {channel, expected_version, version | keep | versions, dry_run}  (admin)
/// POST definitions/{kind}/{name}/approve   {version}                          (admin; a kind of trusted code: only an approved version can become active)
/// POST definitions/{kind}/{name}/adopt   {client, adopt}                       (admin; a kind whose hook does it: the Gateway's data-source)
/// PUT  bindings/{channel}/{kind}/{name}  {slots: {slot: boundTo}, expected_revision}  |  DELETE bindings/{channel}/{kind}/{name}/{slot}   (publisher: own; admin)
/// GET  trust                                                                    every kind this host takes, each with the publisher keys the policy names   (viewer)
/// GET  trust/{kind}                                                             whether the kind needs signatures here, and the publisher keys the policy names   (viewer)
/// GET  settings/handovers  |  PUT settings/handovers/{client} {to}  |  DELETE settings/handovers/{client}   what one client owns belongs to another (viewer; admin; a host that keeps <see cref="OwnerHandovers"/>)
/// </code>
/// The caller's roles and the owner rules (a publisher changes only the definitions it created) are the API's; what a kind checks is the registry's. A host that serves a kind from what the group serves (the Gateway) is told of each change
/// through <paramref name="changed"/> so it applies it at once. Framework-free: the host maps the routes and hands over the body text.
/// </summary>
public sealed partial class DefinitionsApi(DefinitionPublisher publisher, DefinitionStore store, DefinitionKinds kinds, PayloadStore payloads, IGroupSettings settings, string targetType, DefinitionsAuditor? audit = null, Action<string, string, string>? changed = null,
    long maxArtifactBytes = 512L * 1024 * 1024, IVersionSignatureVerifier? verifier = null, SignaturePolicy? policy = null, IPublisherKeys? publishers = null, IEnumerable<IDefinitionKindHook>? hooks = null, string payloadOwner = DefinitionsApi.PayloadOwner,
    OwnerHandovers? handovers = null, Func<string, bool>? isClient = null)
{
    public const string PayloadOwner = "publish";

    private readonly Dictionary<string, IDefinitionKindHook> _hooks = (hooks ?? []).ToDictionary(h => h.Kind, StringComparer.Ordinal);

    private IDefinitionKindHook? HookOf(string kind) => _hooks.GetValueOrDefault(kind);

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256Rule();

    public static bool Handles(string route) => route.StartsWith("definitions/", StringComparison.Ordinal) || route.StartsWith("bindings/", StringComparison.Ordinal) || route.StartsWith("artifacts/", StringComparison.Ordinal) || route == "definitions" || route == "trust" || route.StartsWith("trust/", StringComparison.Ordinal) || route.StartsWith("settings/signatures/", StringComparison.Ordinal) || route == "settings/group" || route == "settings/handovers" || route.StartsWith("settings/handovers/", StringComparison.Ordinal);

    private static DefinitionsResult Error(int status, string message, string? code = null) =>
        new(status, new JsonObject { ["error"] = message, ["code"] = code ?? (status switch { 400 => "invalid", 403 => "denied", 404 => "not_found", 409 => "refused", 413 => "too_large", _ => "error" }), ["message"] = message });

    private static string OwnerKey(string kind, string name) => $"owner/{kind}/{name}";

    // ---- artifacts

    private Guid? Find(string sha) => publisher.FindArtifact(sha) ?? payloads.FindComplete(sha, payloadOwner);

    public bool HasArtifact(string sha256) => Sha256Rule().IsMatch(sha256.ToLowerInvariant()) && Find(sha256.ToLowerInvariant()) is not null;

    /// <summary>Streams an upload into the payload store, hashing as it goes; a hash that is not the one named, or a file past the cap, keeps nothing. A file the group has is not read.</summary>
    public async Task<DefinitionsResult> StoreArtifactAsync(string sha256, Stream body, string? mediaType, DefinitionsCaller caller, CancellationToken ct = default)
    {
        if (!caller.Admin && !caller.Publisher) return Refuse("definition.upload", caller, "artifact", sha256, "-", "uploading needs the publisher role");
        var sha = sha256.ToLowerInvariant();
        if (!Sha256Rule().IsMatch(sha)) return Error(400, $"'{sha256}' is not a SHA-256: write 64 hexadecimal digits.");
        if (Find(sha) is { } existing) return new(200, new JsonObject { ["sha256"] = sha, ["size"] = payloads.Get(existing)?.Size ?? 0, ["already"] = true, ["already_stored"] = true });
        var writer = payloads.OpenWrite(new PayloadOptions(mediaType, payloadOwner, $"upload/{sha}", caller.Actor, MaxBytes: maxArtifactBytes, Label: $"the upload {sha}"));
        var id = writer.Id;
        string? actual = null;
        long size;
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(buffer, ct)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                await writer.WriteAsync(buffer.AsMemory(0, read), ct);
            }

            size = writer.Length;
            actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (actual == sha) writer.Complete();
        }
        catch (PayloadTooLargeException)
        {
            await writer.DisposeAsync();
            payloads.Delete(id);
            audit?.Invoke("definition.upload", caller, "artifact", sha, "-", "refused", new { reason = "too large", max_bytes = maxArtifactBytes });
            return Error(413, $"The file named {sha} is larger than the cap of {maxArtifactBytes} bytes.");
        }
        catch
        {
            await writer.DisposeAsync();
            payloads.Delete(id);
            throw;
        }

        await writer.DisposeAsync();
        if (actual != sha)
        {
            payloads.Delete(id);
            audit?.Invoke("definition.upload", caller, "artifact", sha, "-", "refused", new { reason = "hash mismatch", sha256_received = actual, size });
            return Error(400, $"The bytes received hash to {actual}, not to {sha}, the hash the upload names; nothing was stored.");
        }

        audit?.Invoke("definition.upload", caller, "artifact", sha, "-", "ok", new { size });
        return new(200, new JsonObject { ["sha256"] = sha, ["size"] = size, ["already"] = false, ["already_stored"] = false });
    }

    // ---- the JSON calls

    /// <summary>Handles a call whose <paramref name="route"/> is relative to <c>/api/v1/</c> (no leading slash) and <see cref="Handles"/> says is this API's.</summary>
    public DefinitionsResult Handle(string method, string route, string? body, DefinitionsCaller caller) => HandleAsync(method, route, body, caller).GetAwaiter().GetResult();

    /// <summary>The same as <see cref="Handle"/> for a host that awaits: a kind's hook may take the life-cycle calls asynchronously (the runner waits for the runs in flight).</summary>
    public async Task<DefinitionsResult> HandleAsync(string method, string route, string? body, DefinitionsCaller caller, CancellationToken ct = default)
    {
        var parts = route.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        var hookOfCall = parts is ["definitions", var hk, ..] ? HookOf(hk) : parts is ["bindings", _, var hk2, ..] ? HookOf(hk2) : null;
        try
        {
            if (parts is ["definitions"] && method == "GET") return ByChannel(caller);
            if (parts is ["definitions", var kind] && method == "GET") return List(kind, caller);
            if (parts is ["definitions", var k, var name] && method == "GET") return Describe(k, name, caller);
            if (parts is ["definitions", var kv, var nv, "versions", var number] && method == "GET") return VersionOf(kv, nv, number, caller);
            if (parts is ["definitions", var k2, var n2] && method == "PUT") return await Publish(k2, n2, body, caller, ct).ConfigureAwait(false);
            if (parts is ["definitions", var k3, var n3, var act] && method == "POST") return await Act(k3, n3, act, body, caller, ct).ConfigureAwait(false);
            if (parts is ["trust"] && method == "GET") return TrustOfAllKinds(caller);
            if (parts is ["trust", var tk] && method == "GET") return Trust(tk, caller);
            if (parts is ["settings", "signatures", var sk] && method == "PUT") return RequireSignatures(sk, body, caller);
            if (parts is ["settings", "group"] && method == "PUT") return GroupMode(body, caller);
            if (parts is ["settings", "handovers"] && method == "GET") return Handovers(caller);
            if (parts is ["settings", "handovers", var from] && method == "PUT") return HandOver(from, body, caller);
            if (parts is ["settings", "handovers", var ended] && method == "DELETE") return EndHandover(ended, caller);
            if (parts is ["bindings", var channel, var k4, var n4] && method == "PUT") return Bind(channel, k4, n4, body, caller);
            if (parts is ["bindings", var channel2, var k5, var n5, var slot] && method == "DELETE") return Unbind(channel2, k5, n5, slot, caller);
            return Error(404, "There is no such call.");
        }
        catch (DefinitionsRefusalException ex)
        {
            return ex.Body is { } custom ? new(ex.Status, custom) : Error(ex.Status, ex.Message);
        }
        catch (PublishRefusedException ex)
        {
            var status = hookOfCall?.StatusOf(ex.Reason) ?? ex.Reason switch { PublishRefusal.UnknownKind => 404, PublishRefusal.WrongTarget or PublishRefusal.Invalid or PublishRefusal.Artifact => 400, _ => 409 };
            return Error(status, ex.Message, ex.Reason.ToString().ToLowerInvariant());
        }
        catch (DefinitionConflictException ex)
        {
            return new(409, new JsonObject { ["error"] = ex.Message, ["code"] = "version_conflict", ["message"] = ex.Message, ["current_version"] = ex.Actual });
        }
        catch (DefinitionNotFoundException ex) { return Error(404, ex.Message); }
        catch (DefinitionRejectedException ex) { return Error(400, ex.Message); }
        catch (ArgumentException ex) { return Error(400, ex.Message); }
    }

    private DefinitionsResult? CheckKind(string kind)
    {
        var found = kinds.Find(kind);
        if (found is null) return Error(404, $"The kind '{kind}' is not registered here; the registered kinds are {string.Join(", ", kinds.All.Where(k => k.TargetTypes.Contains(targetType)).Select(k => k.Name))}.", "unknown_kind");
        return found.TargetTypes.Contains(targetType) ? null : Error(400, $"The kind '{kind}' is not accepted by a {targetType} target.", "wrong_target");
    }

    private DefinitionsResult Refuse(string verb, DefinitionsCaller caller, string kind, string name, string channel, string reason)
    {
        audit?.Invoke(verb, caller, kind, name, channel, "refused", new { reason });
        return Error(403, $"This call is refused: {reason}.");
    }

    private bool SignaturesRequired(string kind) => HookOf(kind)?.SignaturesRequired ?? policy?.Required(kind) ?? false;

    // the owner the definition names (the group's setting, else what its content says), as the group's hand-overs make it now
    private string? Owner(string kind, string name) => Owner(kind, name, handovers?.All());

    private string? Owner(string kind, string name, IReadOnlyDictionary<string, OwnerHandover>? handedOver)
    {
        var named = settings.Get(OwnerKey(kind, name)) ?? HookOf(kind)?.OwnerOf(name);
        return handedOver is null ? named : OwnerHandovers.Resolve(named, handedOver);
    }

    /// <summary>The owner rules: an administrator may do anything; a publisher creates, and changes only what it created.</summary>
    private DefinitionsResult? Authorize(string verb, DefinitionsCaller caller, string kind, string name, string channel)
    {
        if (caller.Admin) return null;
        if (!caller.Publisher) return Refuse(verb, caller, kind, name, channel, "this needs the publisher role");
        if (store.Versions(kind, name).Count == 0 && Owner(kind, name) is null) return null;
        return caller.ClientId is not null && Owner(kind, name) == caller.ClientId ? null : Refuse(verb, caller, kind, name, channel, "the publisher role changes only the definitions its client created (this one belongs to another publisher or to an administrator), or the admin role does");
    }

    private DefinitionsResult? CanRead(string kind, DefinitionsCaller caller) =>
        caller.Admin || caller.Viewer || (caller.Publisher && (HookOf(kind)?.PublisherMayRead ?? true)) ? null : Error(403, "This needs the viewer role.");

    private DefinitionsResult List(string kind, DefinitionsCaller caller)
    {
        if (CheckKind(kind) is { } bad) return bad;
        if (CanRead(kind, caller) is { } denied) return denied;
        if (HookOf(kind)?.List() is { } listed) return new(200, listed);
        // a caller that only publishes sees the names it owns and no others (plan 33 SW01): it must not learn what other publishers hold; an administrator and a viewer see every name
        var ownOnly = !caller.Admin && !caller.Viewer;
        var rows = new JsonArray();
        foreach (var name in publisher.Names(kind))
        {
            var owner = Owner(kind, name);
            if (ownOnly && (caller.ClientId is null || owner != caller.ClientId)) continue;
            rows.Add(new JsonObject { ["name"] = name, ["owner"] = owner, ["channels"] = Heads(kind, name) });
        }
        return new(200, new JsonObject { ["kind"] = kind, ["definitions"] = rows });
    }

    /// <summary>
    /// <c>GET definitions</c>: every channel the group's state holds something under, by channel, with each definition served or staged there and each
    /// binding of a slot there, whatever its kind. A storage key that is not a channel (where the Gateway keeps its app instances) is not listed. The console
    /// reads it to name what stays under a channel its channels list no longer holds. A viewer's or an administrator's call: it names every definition.
    /// <code>
    /// {"channels": [{"channel": "uat", "definitions": [{"kind": "integration", "name": "crm-sync", "active": 3, "staged": null, "held": null}],
    ///                "bindings": [{"kind": "integration", "name": "crm-sync", "slot": "source", "bound_to": "crm-test"}]}]}
    /// </code>
    /// Design: docs/publishing.md#what-is-left-under-a-channel-off-the-list
    /// </summary>
    private DefinitionsResult ByChannel(DefinitionsCaller caller)
    {
        if (!caller.Admin && !caller.Viewer) return Error(403, "This needs the viewer role.");
        var heads = publisher.AllHeads().Where(h => !DefinitionStore.IsStorageKey(h.Channel)).ToList();
        var bindings = publisher.BindingStore.Read().Where(b => !DefinitionStore.IsStorageKey(b.Channel)).SelectMany(b => b.Rows()).ToList();
        var channels = heads.Select(h => h.Channel).Concat(bindings.Select(b => b.Channel)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var rows = new JsonArray();
        foreach (var channel in channels)
        {
            rows.Add(new JsonObject
            {
                ["channel"] = channel,
                ["definitions"] = new JsonArray([.. heads.Where(h => h.Channel == channel).Select(h =>
                {
                    var head = Head(h.Kind, h.Name, h);
                    return (JsonNode)new JsonObject { ["kind"] = h.Kind, ["name"] = h.Name, ["active"] = h.Active, ["staged"] = h.Staged, ["held"] = head["held"]?.DeepClone() };
                })]),
                ["bindings"] = new JsonArray([.. bindings.Where(b => b.Channel == channel).OrderBy(b => b.Kind, StringComparer.Ordinal).ThenBy(b => b.Name, StringComparer.Ordinal).ThenBy(b => b.Slot, StringComparer.Ordinal)
                    .Select(b => (JsonNode)new JsonObject { ["kind"] = b.Kind, ["name"] = b.Name, ["slot"] = b.Slot, ["bound_to"] = b.BoundTo })]),
            });
        }
        return new(200, new JsonObject { ["channels"] = rows });
    }

    private JsonArray Heads(string kind, string name) =>
        new([.. publisher.HeadsOf(kind, name).Select(h => (JsonNode)Head(kind, name, h))]);

    // a staged version that waits for an administrator says so, with what it waits for
    private JsonObject Head(string kind, string name, DefinitionHead h)
    {
        var head = new JsonObject { ["channel"] = h.Channel, ["active"] = h.Active, ["previous"] = h.Previous, ["staged"] = h.Staged };
        if (h.Staged is not null && publisher.HoldOf(kind, name, h.Channel) is { } held) head["held"] = new JsonObject { ["version"] = held.Version, ["reason"] = held.Reason, ["by"] = held.HeldBy, ["at"] = held.HeldAt.UtcDateTime.ToString("O") };
        return head;
    }

    private DefinitionsResult Describe(string kind, string name, DefinitionsCaller caller)
    {
        if (CheckKind(kind) is { } bad) return bad;
        if (CanRead(kind, caller) is { } denied) return denied;
        HookOf(kind)?.BeforeRead(name, caller);
        if (HookOf(kind)?.Describe(name) is { } described) return new(200, described);
        var versions = store.Versions(kind, name);
        if (versions.Count == 0) return Error(404, $"There is no {kind} '{name}'.");
        var trusted = kinds.Find(kind) is { RequiresApproval: true };
        return new(200, new JsonObject
        {
            ["kind"] = kind, ["name"] = name, ["owner"] = Owner(kind, name), ["latest_version"] = versions.Max(v => v.Version),
            ["versions"] = new JsonArray([.. versions.OrderByDescending(v => v.Version).Select(v =>
            {
                var row = new JsonObject
                {
                    ["version"] = v.Version, ["hash"] = v.Hash, ["published_by"] = v.PublishedBy, ["published_at"] = v.PublishedAt.UtcDateTime.ToString("O"), ["note"] = v.Note, ["format"] = v.Format, ["signer"] = v.Signer, ["build"] = v.Build,
                    ["depends_on"] = new JsonArray([.. v.DependsOn.Select(d => (JsonNode)JsonValue.Create(d)!)]), ["files"] = publisher.Artifacts(kind, name, v.Version).Count,
                };
                // a version of trusted code says whether an administrator approved it, so a screen can offer the approval
                if (trusted) row["approved"] = publisher.IsApproved(kind, name, v.Version);
                return (JsonNode)row;
            })]),
            ["channels"] = Heads(kind, name),
            ["bindings"] = new JsonArray([.. publisher.HeadsOf(kind, name).SelectMany(h => publisher.Bindings(h.Channel, kind, name)).Select(b => (JsonNode)new JsonObject { ["channel"] = b.Channel, ["slot"] = b.Slot, ["bound_to"] = b.BoundTo, ["revision"] = b.Revision, ["bound_by"] = b.BoundBy, ["bound_at"] = b.BoundAt.UtcDateTime.ToString("O") })]),
        });
    }

    /// <summary>
    /// A stored version whole (PB06): what a promotion to another group reads to publish the same version there. The files are listed by hash; they are read by <see cref="OpenArtifact"/>. The caller must be allowed to read the kind.
    /// </summary>
    private DefinitionsResult VersionOf(string kind, string name, string number, DefinitionsCaller caller)
    {
        if (CheckKind(kind) is { } bad) return bad;
        if (CanRead(kind, caller) is { } denied) return denied;
        HookOf(kind)?.BeforeRead(name, caller);
        if (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 1) return Error(400, $"'{number}' is not a version number.");
        var v = store.Versions(kind, name).FirstOrDefault(x => x.Version == n);
        if (v is null) return Error(404, $"There is no version {n} of {kind} '{name}'.");
        return new(200, new JsonObject
        {
            ["kind"] = kind, ["name"] = name, ["version"] = v.Version, ["hash"] = v.Hash, ["format"] = v.Format, ["manifest"] = v.Content, ["note"] = v.Note, ["signature"] = v.Signature, ["signer"] = v.Signer, ["build"] = v.Build,
            ["depends_on"] = new JsonArray([.. v.DependsOn.Select(d => (JsonNode)JsonValue.Create(d)!)]),
            ["artifacts"] = new JsonArray([.. publisher.Artifacts(kind, name, n).Select(a => (JsonNode)new JsonObject { ["path"] = a.Path, ["sha256"] = a.Sha256, ["size"] = a.Size, ["media_type"] = a.MediaType })]),
        });
    }

    /// <summary>The bytes of a stored file by hash (<c>GET artifacts/{sha256}</c>, PB06), or null when the group has none; the host checks that the caller may read and disposes the stream. The hash is checked as the stream is read to its end.</summary>
    public Stream? OpenArtifact(string sha256)
    {
        var sha = sha256.ToLowerInvariant();
        return Sha256Rule().IsMatch(sha) && Find(sha) is { } id ? payloads.OpenRead(id) : null;
    }

    private static JsonObject? Json(string? body, out DefinitionsResult? bad)
    {
        bad = null;
        if (string.IsNullOrWhiteSpace(body)) return [];
        try { if (JsonNode.Parse(body) is JsonObject o) return o; }
        catch (System.Text.Json.JsonException) { }
        bad = Error(400, "The body is a JSON object.");
        return null;
    }

    private static string? Text(JsonObject j, string key) => j[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static bool Int(JsonObject j, string key, out int? value)
    {
        value = null;
        if (j[key] is null) return true;
        if (j[key] is JsonValue v && v.TryGetValue<int>(out var n)) { value = n; return true; }
        return false;
    }

    private async Task<DefinitionsResult> Publish(string kind, string name, string? body, DefinitionsCaller caller, CancellationToken ct)
    {
        if (CheckKind(kind) is { } badKind) return badKind;
        var json = Json(body, out var badJson);
        if (json is null) return badJson!;
        var channel = Text(json, "channel") ?? DefinitionStore.Production;
        if (!DbDataKit.Dialect.ReleaseChannelNames.IsChannelName(channel)) return Error(400, $"'{channel}' is not a channel name: use {DbDataKit.Dialect.ReleaseChannelNames.ChannelNameRuleText}.");
        if (Authorize("definition.publish", caller, kind, name, channel) is { } denied) return denied;
        if (Text(json, "manifest") is not { Length: > 0 } manifest) return Error(400, "The body has no manifest: {\"manifest\": \"<the definition's text>\", \"channel\": \"prod\", \"mode\": \"serve\", \"expected_version\": 3}.");
        if (!Int(json, "expected_version", out var expected) || !Int(json, "format", out var format)) return Error(400, "expected_version and format are numbers.");
        PublishMode? mode = null;
        if (Text(json, "mode") is { } m)
        {
            if (m == "serve") mode = PublishMode.Serve;
            else if (m == "stage") mode = PublishMode.Stage;
            else return Error(400, "mode is serve or stage.");
        }

        var files = new List<ArtifactRef>();
        if (json["artifacts"] is JsonArray list)
            foreach (var item in list)
            {
                if (item is not JsonObject f || Text(f, "path") is not { } path || Text(f, "sha256") is not { } sha || f["size"] is not JsonValue size || !size.TryGetValue<long>(out var bytes)) return Error(400, "An artifact is {path, sha256, size, media_type}.");
                files.Add(new ArtifactRef(path, sha.ToLowerInvariant(), bytes, Text(f, "media_type"), Sha256Rule().IsMatch(sha.ToLowerInvariant()) ? Find(sha.ToLowerInvariant()) : null));
            }

        var hook = HookOf(kind);
        var hookContext = new PublishHookContext(kind, name, channel, manifest, files, caller) { Body = json, BoundTo = slot => publisher.ResolveSlots(kind, name, channel, manifest).FirstOrDefault(r => r.Slot == slot && r.Source != SlotSource.Missing)?.BoundTo };
        if (hook is not null)
            try
            {
                hook.CheckChannel(channel);
                await hook.BeforePublishAsync(hookContext, ct).ConfigureAwait(false);
            }
            catch (DefinitionsRefusalException ex)
            {
                audit?.Invoke("definition.publish", caller, kind, name, channel, "refused", new { status = ex.Status, reason = ex.Message });
                throw;
            }

        var verdict = (verifier ?? new NoSignatureVerifier()).Verify(new VersionSignatureRequest(kind, name, manifest, files, Text(json, "signature"), Text(json, "build")));
        if (verdict.State == SignatureState.Invalid || (verdict.State != SignatureState.Verified && SignaturesRequired(kind)))
        {
            var why = verdict.State == SignatureState.Invalid ? $"the signature is refused: {verdict.Message}" : hook?.UnsignedRefusal(name, verdict) ?? $"this group requires signed versions of {kind} and the {kind} '{name}' has no signature (publish it signed with a key an administrator trusts for {kind}, or have an administrator turn signatures off for {kind})";
            audit?.Invoke("definition.publish", caller, kind, name, channel, "refused", new { reason = why, signature = verdict.Word });
            return Error(403, why.Length > 0 ? char.ToUpperInvariant(why[0]) + why[1..] + "." : why, "signature_" + verdict.Word);
        }

        var depends = json["depends_on"] is JsonArray d ? d.Select(x => x?.GetValue<string>() ?? "").ToList() : [];
        var existed = store.Versions(kind, name).Count > 0;
        try
        {
            var result = publisher.Publish(new PublishRequest(kind, name, manifest, caller.Actor, channel, mode, depends, Text(json, "note"), files, ExpectedVersion: expected, Format: format, Signature: verdict.State == SignatureState.Verified ? Text(json, "signature") : null, Signer: verdict.Signer, Build: Text(json, "build"), Hold: Text(json, "hold")));
            if (!existed && !caller.Admin && caller.ClientId is not null) settings.Put(OwnerKey(kind, name), caller.ClientId);
            audit?.Invoke("definition.publish", caller, kind, name, channel, "ok", new { version = result.Version.Version, mode = result.Mode.ToString().ToLowerInvariant(), changed = result.Changed, files = files.Count, signature = verdict.Word, signer = verdict.Signer });
            changed?.Invoke(kind, name, channel);
            var answer = new JsonObject { ["kind"] = kind, ["name"] = name, ["channel"] = channel, ["version"] = result.Version.Version, ["changed"] = result.Changed, ["signature"] = verdict.Word, ["mode"] = result.Mode.ToString().ToLowerInvariant(), ["depends_on"] = new JsonArray([.. depends.Select(x => (JsonNode)JsonValue.Create(x)!)]) };
            hook?.AfterPublish(hookContext, result, answer);
            return new(200, answer);
        }
        catch (Exception ex) when (ex is PublishRefusedException or DefinitionRejectedException or DefinitionConflictException)
        {
            audit?.Invoke("definition.publish", caller, kind, name, channel, "refused", new { reason = ex.Message });
            throw;
        }
    }

    private async Task<DefinitionsResult> Act(string kind, string name, string act, string? body, DefinitionsCaller caller, CancellationToken ct)
    {
        if (CheckKind(kind) is { } badKind) return badKind;
        if (act is not ("activate" or "switch" or "rollback" or "retire" or "prune" or "adopt" or "approve")) return Error(404, $"There is no call '{act}'; the life cycle is activate, switch, rollback, retire and prune, a kind of trusted code has approve, and a kind that can be handed to a publisher has adopt.");
        var json = Json(body, out var badJson);
        if (json is null) return badJson!;
        var channel = Text(json, "channel") ?? DefinitionStore.Production;
        if (!DbDataKit.Dialect.ReleaseChannelNames.IsChannelName(channel)) return Error(400, $"'{channel}' is not a channel name.");
        if (!caller.Admin) return Refuse("definition." + act, caller, kind, name, channel, "this needs the admin role");
        if (!Int(json, "expected_version", out var expected) || !Int(json, "version", out var version) || !Int(json, "keep", out var keep)) return Error(400, "expected_version, version and keep are numbers.");
        var by = caller.Actor;
        if (act == "approve") return Approve(kind, name, version, caller);
        if (act != "prune" && HookOf(kind) is { } hook)
        {
            var context = new LifecycleHookContext(kind, name, channel, act, expected, version, json, caller);
            try
            {
                hook.CheckChannel(channel);
                if (await hook.ActAsync(context, ct).ConfigureAwait(false) is { } done) return done;
            }
            catch (DefinitionsRefusalException ex)
            {
                audit?.Invoke("definition." + act, caller, kind, name, channel, "refused", new { status = ex.Status, reason = ex.Message });
                throw;
            }
        }

        object detail;
        switch (act)
        {
            case "adopt":
                // what a kind hands over is the kind's own (the Gateway's data sources): a kind whose hook does not do it has no such call
                return Error(404, $"The kind '{kind}' has no adopt call: a definition is handed to a publisher only where its kind says how (the Gateway's data-source).");
            case "activate":
                var activated = publisher.Activate(kind, name, by, channel, expected);
                detail = new { version = activated.Version };
                Done(act, caller, kind, name, channel, detail);
                return new(200, new JsonObject { ["kind"] = kind, ["name"] = name, ["channel"] = channel, ["active"] = activated.Version });
            case "switch":
                if (version is null) return Error(400, "switch names the version: {\"channel\": \"prod\", \"version\": 3}.");
                var switched = publisher.Switch(kind, name, version.Value, by, channel, expected);
                Done(act, caller, kind, name, channel, new { version = switched.Version });
                return new(200, new JsonObject { ["kind"] = kind, ["name"] = name, ["channel"] = channel, ["active"] = switched.Version });
            case "rollback":
                var back = publisher.Rollback(kind, name, by, channel, expected);
                Done(act, caller, kind, name, channel, new { version = back.Version });
                return new(200, new JsonObject { ["kind"] = kind, ["name"] = name, ["channel"] = channel, ["active"] = back.Version });
            case "retire":
                var retired = publisher.Retire(kind, name, by, channel, expected);
                Done(act, caller, kind, name, channel, new { retired });
                return new(200, new JsonObject { ["kind"] = kind, ["name"] = name, ["channel"] = channel, ["retired"] = retired });
            default:
                List<int>? versions = null;
                if (json["versions"] is JsonArray array)
                {
                    versions = [];
                    foreach (var item in array)
                    {
                        if (item is JsonValue v && v.TryGetValue<int>(out var number) && number > 0) versions.Add(number);
                        else return Error(400, "versions is a list of version numbers.");
                    }
                }
                else if (json["versions"] is not null) return Error(400, "versions is a list of version numbers.");
                if ((keep is null) == (versions is null)) return Error(400, "Say either keep (how many of the newest versions stay) or versions (which to remove). A call that does not say dry_run: false is a dry run.");
                var dryRun = json["dry_run"] is JsonValue flag && flag.TryGetValue<bool>(out var asked) ? asked : true;
                var plan = publisher.Prune(kind, name, by, keep, versions, dryRun);
                if (!dryRun) audit?.Invoke("definition.prune", caller, kind, name, "-", "ok", new { removed = plan.Remove, files = plan.Artifacts.Count });
                return new(200, new JsonObject
                {
                    ["kind"] = kind, ["name"] = name, ["dry_run"] = !plan.Done,
                    ["remove"] = new JsonArray([.. plan.Remove.Select(v => (JsonNode)JsonValue.Create(v)!)]),
                    ["retained"] = new JsonArray([.. plan.Retained.Select(r => (JsonNode)new JsonObject { ["version"] = r.Version, ["reason"] = r.Reason })]),
                    ["files"] = new JsonArray([.. plan.Artifacts.Select(a => (JsonNode)JsonValue.Create(a)!)]),
                });
        }
    }

    /// <summary>
    /// An administrator's approval of one exact version of a kind of trusted code (<see cref="DefinitionKind.RequiresApproval"/>): recorded on the version with who approved it and in the events, and audited.
    /// The approval is the group's, for every channel; activating the version in a channel is a call of its own. A kind that is not trusted code has nothing to approve.
    /// Design: docs/publishing.md#approving-a-version-of-trusted-code
    /// </summary>
    private DefinitionsResult Approve(string kind, string name, int? version, DefinitionsCaller caller)
    {
        if (version is null) return Error(400, "approve names the version: {\"version\": 3}.");
        if (kinds.Find(kind) is not { RequiresApproval: true }) return Error(409, $"The kind '{kind}' is not trusted code: its versions need no approval.", "refused");
        publisher.Approve(kind, name, version.Value, caller.Actor);
        audit?.Invoke("definition.approve", caller, kind, name, "-", "ok", new { version });
        return new(200, new JsonObject { ["kind"] = kind, ["name"] = name, ["version"] = version, ["approved"] = true, ["approved_by"] = caller.Actor });
    }

    private void Done(string act, DefinitionsCaller caller, string kind, string name, string channel, object detail)
    {
        audit?.Invoke("definition." + act, caller, kind, name, channel, "ok", detail);
        changed?.Invoke(kind, name, channel);
    }

    private DefinitionsResult Bind(string channel, string kind, string name, string? body, DefinitionsCaller caller)
    {
        if (CheckKind(kind) is { } badKind) return badKind;
        if (!DbDataKit.Dialect.ReleaseChannelNames.IsChannelName(channel)) return Error(400, $"'{channel}' is not a channel name.");
        if (Authorize("definition.bind", caller, kind, name, channel) is { } denied) return denied;
        var json = Json(body, out var badJson);
        if (json is null) return badJson!;
        if (json["slots"] is not JsonObject slots || slots.Count == 0) return Error(400, "The body is {\"slots\": {\"<slot>\": \"<what it is bound to>\"}, \"expected_revision\": <number, or absent>}.");
        if (!Int(json, "expected_revision", out var revision)) return Error(400, "expected_revision is a number.");
        foreach (var (slot, value) in slots)
            if (value is not JsonValue v || !v.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text)) return Error(400, $"The slot '{slot}' must be bound to a name.");
        // the slots of a definition's first version are bound before it exists: the binder then owns the name, as its first publisher would
        if (!caller.Admin && caller.ClientId is not null && store.Versions(kind, name).Count == 0 && settings.Put(OwnerKey(kind, name), caller.ClientId) != caller.ClientId)
            return Refuse("definition.bind", caller, kind, name, channel, $"the {kind} '{name}' belongs to another publisher");
        var hook = HookOf(kind);
        var context = new BindingHookContext(kind, name, channel, slots.ToDictionary(s => s.Key, s => s.Value!.GetValue<string>(), StringComparer.Ordinal), revision, json, caller);
        try
        {
            hook?.CheckChannel(channel);
            hook?.BeforeBind(context);
        }
        catch (DefinitionsRefusalException ex)
        {
            audit?.Invoke("definition.bind", caller, kind, name, channel, "refused", new { status = ex.Status, reason = ex.Message });
            throw;
        }

        try { publisher.BindSlots(channel, kind, name, context.Slots, new BindingChange(caller.Actor, $"Bind {kind} {name} {string.Join(", ", context.Slots.Keys.Order(StringComparer.Ordinal))} in {channel}"), revision); }
        catch (InvalidDataException ex) { return Error(409, ex.Message); }
        hook?.AfterBind(context);
        // names, never values, are audited
        audit?.Invoke("definition.bind", caller, kind, name, channel, "ok", new { slots = slots.Select(s => s.Key).Order(StringComparer.Ordinal).ToArray() });
        changed?.Invoke(kind, name, channel);
        return new(200, new JsonObject
        {
            ["kind"] = kind, ["name"] = name, ["channel"] = channel,
            ["bindings"] = new JsonArray([.. publisher.Bindings(channel, kind, name).Select(b => (JsonNode)new JsonObject { ["slot"] = b.Slot, ["bound_to"] = b.BoundTo, ["revision"] = b.Revision })]),
        });
    }

    private DefinitionsResult Unbind(string channel, string kind, string name, string slot, DefinitionsCaller caller)
    {
        if (CheckKind(kind) is { } badKind) return badKind;
        if (Authorize("definition.unbind", caller, kind, name, channel) is { } denied) return denied;
        var hook = HookOf(kind);
        var context = new BindingHookContext(kind, name, channel, new Dictionary<string, string> { [slot] = "" }, null, [], caller);
        try { hook?.BeforeUnbind(context); }
        catch (DefinitionsRefusalException ex)
        {
            audit?.Invoke("definition.unbind", caller, kind, name, channel, "refused", new { slot, status = ex.Status, reason = ex.Message });
            throw;
        }

        var removed = publisher.Unbind(channel, kind, name, slot, caller.Actor);
        audit?.Invoke("definition.unbind", caller, kind, name, channel, "ok", new { slot, removed });
        if (removed) changed?.Invoke(kind, name, channel);
        if (hook?.AfterUnbind(context, removed) is { } replaced) return replaced;
        return new(200, new JsonObject { ["kind"] = kind, ["name"] = name, ["channel"] = channel, ["slot"] = slot, ["removed"] = removed });
    }

    // ---- the publisher keys the policy names and the signature settings

    private DefinitionsResult? NeedAdmin(string verb, DefinitionsCaller caller, string kind) => caller.Admin ? null : Refuse(verb, caller, kind, "-", "-", "this needs the admin role");

    private DefinitionsResult Trust(string kind, DefinitionsCaller caller)
    {
        if (CheckKind(kind) is { } bad) return bad;
        if (CanRead(kind, caller) is { } denied) return denied;
        return new(200, TrustOf(kind));
    }

    private JsonObject TrustOf(string kind) => new()
    {
        ["kind"] = kind, ["required"] = SignaturesRequired(kind), ["test_group"] = policy?.IsTestGroup ?? false,
        ["keys"] = new JsonArray([.. (publishers?.All() ?? []).Select(k => (JsonNode)new JsonObject
        {
            ["key_id"] = k.KeyId, ["public_key"] = k.PublicKey, ["since"] = k.Since.UtcDateTime.ToString("O"), ["retired"] = k.Retired,
            ["retired_at"] = k.RetiredAt?.UtcDateTime.ToString("O"),
        })]),
    };

    /// <summary>
    /// Every kind this host takes (its registry's kinds for its target type), each as <c>GET trust/{kind}</c> answers it: what the Publishers screen
    /// shows. Only for a viewer or an administrator.
    /// </summary>
    private DefinitionsResult TrustOfAllKinds(DefinitionsCaller caller)
    {
        if (!caller.Admin && !caller.Viewer) return Error(403, "This needs the viewer role.");
        return new(200, new JsonObject
        {
            ["kinds"] = new JsonArray([.. kinds.All.Where(k => k.TargetTypes.Contains(targetType)).Select(k => k.Name).Order(StringComparer.Ordinal).Select(k => (JsonNode)TrustOf(k))]),
        });
    }

    private DefinitionsResult RequireSignatures(string kind, string? body, DefinitionsCaller caller)
    {
        if (CheckKind(kind) is { } bad) return bad;
        if (NeedAdmin("definition.signatures", caller, kind) is { } denied) return denied;
        if (policy is null) return Error(404, "This host keeps no signature policy.");
        var json = Json(body, out var badJson);
        if (json is null) return badJson!;
        if (json["required"] is not JsonValue v || !v.TryGetValue<bool>(out var required)) return Error(400, "The body is {\"required\": true}.");
        policy.Set(kind, required, caller);
        audit?.Invoke("definition.signatures", caller, kind, "-", "-", "ok", new { required });
        return new(200, new JsonObject { ["kind"] = kind, ["required"] = required });
    }

    private DefinitionsResult GroupMode(string? body, DefinitionsCaller caller)
    {
        if (NeedAdmin("definition.group", caller, "-") is { } denied) return denied;
        if (policy is null) return Error(404, "This host keeps no signature policy.");
        var json = Json(body, out var badJson);
        if (json is null) return badJson!;
        if (Text(json, "mode") is not ("test" or "production")) return Error(400, "The body is {\"mode\": \"test\"} or {\"mode\": \"production\"}.");
        policy.MarkTestGroup(Text(json, "mode") == "test", caller);
        audit?.Invoke("definition.group", caller, "-", "-", "-", "ok", new { mode = Text(json, "mode") });
        return new(200, new JsonObject { ["mode"] = Text(json, "mode") });
    }

    // ---- hand-overs: what one client owns belongs to another (Design: docs/publishing.md#taking-over-what-a-workspace-key-published)

    private DefinitionsResult Handovers(DefinitionsCaller caller)
    {
        if (!caller.Admin && !caller.Viewer) return Error(403, "This needs the viewer role.");
        if (handovers is null) return Error(404, "This host keeps no hand-overs.");
        var all = handovers.All();
        // the owners of the definitions now, after the hand-overs: where a caller finds the ids it may hand over
        var owners = kinds.All.Where(k => k.TargetTypes.Contains(targetType))
            .SelectMany(k => publisher.Names(k.Name).Select(n => Owner(k.Name, n, all))).OfType<string>().Where(o => o.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        return new(200, new JsonObject
        {
            ["handovers"] = new JsonArray([.. all.Values.OrderBy(h => h.From, StringComparer.Ordinal).Select(h => (JsonNode)Describe(h))]),
            ["owners"] = new JsonArray([.. owners.Select(o => (JsonNode)o)]),
        });
    }

    private static JsonObject Describe(OwnerHandover h) => new() { ["from"] = h.From, ["to"] = h.To, ["by"] = h.By, ["at"] = h.At.UtcDateTime.ToString("O") };

    /// <summary>
    /// <c>PUT settings/handovers/{from}</c> <c>{"to": "&lt;client id&gt;"}</c>: from now on what the client <paramref name="from"/> owns belongs to <c>to</c>, a client the host knows (the console). An administrator's call; the audit has one
    /// <c>definition.handover</c> entry and a <c>definition.owner</c> entry for each definition whose owner changes, and the answer lists them.
    /// </summary>
    private DefinitionsResult HandOver(string from, string? body, DefinitionsCaller caller)
    {
        if (NeedAdmin("definition.handover", caller, "client") is { } denied) return denied;
        if (handovers is null) return Error(404, "This host keeps no hand-overs.");
        var json = Json(body, out var badJson);
        if (json is null) return badJson!;
        if (Text(json, "to") is not { Length: > 0 } to) return Error(400, "The body is {\"to\": \"<the id of the client that takes over>\"}.");
        if (string.Equals(from, to, StringComparison.Ordinal)) return Error(400, $"'{from}' is the client handed over and the client that takes over; name another client in \"to\".");
        if (isClient is not null && !isClient(to)) return Error(404, $"There is no client '{to}': this host holds no suite certificate to know the console by.");
        var all = handovers.All();
        if (OwnerHandovers.Resolve(to, all) == from) return Error(409, $"What '{to}' owns is handed to '{from}' already, so this would hand it back in a circle; end that hand-over first (DELETE settings/handovers/{to}).");
        var moving = OwnedBy(from, all);
        if (all.TryGetValue(from, out var held) && held.To == to)
            return new(200, new JsonObject { ["handover"] = Describe(held), ["unchanged"] = true, ["definitions"] = Listed(moving) });

        var done = handovers.Hand(from, to, caller.Actor, DateTimeOffset.UtcNow);
        audit?.Invoke("definition.handover", caller, "client", from, "-", $"handed to {to}", new { from, to, definitions = moving.Count });
        foreach (var (kind, name) in moving) audit?.Invoke("definition.owner", caller, kind, name, "-", $"handed from {from} to {to}", new { from, to });
        return new(200, new JsonObject { ["handover"] = Describe(done), ["unchanged"] = false, ["definitions"] = Listed(moving) });
    }

    private DefinitionsResult EndHandover(string from, DefinitionsCaller caller)
    {
        if (NeedAdmin("definition.handover", caller, "client") is { } denied) return denied;
        if (handovers is null) return Error(404, "This host keeps no hand-overs.");
        if (!handovers.Remove(from)) return Error(404, $"'{from}' is not handed over.");
        audit?.Invoke("definition.handover", caller, "client", from, "-", "ended", new { from });
        return new(200, new JsonObject { ["from"] = from, ["ended"] = true });
    }

    // every definition of the kinds this host takes whose owner is the client now
    private List<(string Kind, string Name)> OwnedBy(string client, IReadOnlyDictionary<string, OwnerHandover> handedOver) =>
        [.. kinds.All.Where(k => k.TargetTypes.Contains(targetType)).SelectMany(k => publisher.Names(k.Name).Where(n => Owner(k.Name, n, handedOver) == client).Select(n => (k.Name, n)))];

    private static JsonArray Listed(List<(string Kind, string Name)> definitions) =>
        new([.. definitions.Select(d => (JsonNode)new JsonObject { ["kind"] = d.Kind, ["name"] = d.Name })]);
}
