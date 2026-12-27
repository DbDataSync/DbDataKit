using System.ComponentModel;
using System.Text.Json.Nodes;
using DbDataKit.Connections.Bindings;
using DbDataKit.Dialect;
using DbDataKit.Operations;
using DbDataKit.State;
using DbDataKit.Trust;
using DbDataKit.Web;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>The kinds of thing that can be left under a channel the channels list does not hold.</summary>
public static class ChannelOrphanKinds
{
    /// <summary>A definition's version served or staged in the channel on a Gateway or a Runner (a package, an app, a semantic model).</summary>
    public const string Version = "version";

    /// <summary>A binding of a definition's slot in the channel on a Gateway or a Runner.</summary>
    public const string Binding = "binding";

    /// <summary>An app instance on a Gateway whose <c>channel</c> names the channel.</summary>
    public const string AppInstance = "app-instance";

    /// <summary>A channel a Runner group serves (the <c>channels</c> of its <c>runner.yaml</c>).</summary>
    public const string RunnerChannel = "runner-channel";

    /// <summary>A delivery or model binding of the console's <c>bindings.yml</c> in the channel.</summary>
    public const string ConsoleBinding = "console-binding";

    /// <summary>Every kind, in the order the list shows them for one server and channel.</summary>
    public static IReadOnlyList<string> All { get; } = [RunnerChannel, Binding, Version, AppInstance, ConsoleBinding];
}

/// <summary>One thing kept under a channel the channels list does not hold.</summary>
public sealed record ChannelOrphan(
    [property: Description("The server that holds it: a Gateway's or Runner's instance id, or 'console' for the console's bindings.yml.")] string Server,
    [property: Description("The server's name as the console lists it.")] string ServerName,
    [property: Description("The channel it is kept under, which the channels list does not hold.")] string Channel,
    [property: Description("What it is: version, binding, app-instance, runner-channel or console-binding.")] string What,
    [property: Description("The definition's kind (integration, app, semantic-model, ...) for a version or a binding; the section (delivery or models) for a console binding; null otherwise.")] string? Kind,
    [property: Description("The definition, the app instance, the console binding's slot, or for a runner channel the channel itself.")] string Name,
    [property: Description("The slot, for a binding of a definition's slot.")] string? Slot,
    [property: Description("What it holds, in words: the versions served and staged, what a slot is bound to, the app an instance runs.")] string Detail);

/// <summary>A server the list could not ask.</summary>
public sealed record ChannelOrphanServer(
    [property: Description("The server's instance id.")] string Server,
    [property: Description("The server's name.")] string ServerName,
    [property: Description("Why it was not read: what it answered, or that it did not answer.")] string Problem);

/// <summary>What is left under channels the channels list does not hold.</summary>
public sealed record ChannelOrphans(
    [property: Description("Every item, by server and channel.")] IReadOnlyList<ChannelOrphan> Items,
    [property: Description("Each server that could not be asked, with why; what it holds is not in the list.")] IReadOnlyList<ChannelOrphanServer> NotRead);

/// <summary>The input of <c>channel-orphan list</c>.</summary>
public sealed record ChannelOrphanListInput;

/// <summary>The input of <c>channel-orphan move</c> and <c>channel-orphan remove</c>: one item as the list gives it.</summary>
public sealed record ChannelOrphanInput(
    [property: Description("The item's server, as the list gives it.")] string Server,
    [property: Description("The channel it is kept under.")] string Channel,
    [property: Description("What it is, as the list gives it.")] string What,
    [property: Description("Its name, as the list gives it.")] string Name,
    [property: Description("Its kind, as the list gives it.")] string? Kind = null,
    [property: Description("Its slot, as the list gives it.")] string? Slot = null,
    [property: Description("For move: the channel of the list it goes to.")] string? To = null);

/// <summary>What a move or a removal did.</summary>
public sealed record ChannelOrphanDone([property: Description("What was done, in words.")] string Done);

/// <summary>
/// What is left under a channel the install's channels list does not hold, and moving or removing it. A save of the list that leaves out a channel (a removal, or a
/// rename) moves nothing; this finds what stayed: the console's <c>bindings.yml</c>, and on each Gateway and Runner the versions served or staged and the slot bindings
/// under each channel (<c>GET /api/v1/definitions</c>), the app instances of a Gateway and the channels a Runner group serves. A server that does not answer is named, not skipped.
/// Each move or removal is a call the server or the console already takes, made as the person: a version moves by a promotion within the same server and the old
/// channel retires it; a binding is written in the new channel and taken out of the old one; an app instance is saved with the new channel.
/// Design: docs/publishing.md#what-is-left-under-a-channel-off-the-list
/// </summary>
public sealed class ConsoleChannelOrphans(ConsoleChannels channels, ConsoleInstances instances, ConsoleRelay relay, ConsolePromotions promotions, ConsoleBindings bindings, IUserAccounts users)
{
    /// <summary>The name the list gives the console's own <c>bindings.yml</c> as a server.</summary>
    public const string Console = "console";

    private RelayPerson Person(string id) => users.Get(id) is { Enabled: true } user
        ? new RelayPerson(user.Id, user.DisplayName)
        : throw new OperationFailedException("The person this runs for must be able to sign in here.") { Reason = OperationFailures.Forbidden };

    private ReleaseChannelList List()
    {
        try { return channels.Current; }
        catch (ReleaseChannelListException ex) { throw new OperationFailedException(ex.Message, ex) { Code = "list" }; }
    }

    private IEnumerable<RegisteredInstance> Servers() => instances.All().Where(i => i.Kind is SuiteKinds.Runner or SuiteKinds.Gateway).OrderBy(i => i.Name, StringComparer.Ordinal);

    /// <summary>Everything kept under a channel the list does not hold, asked of every Gateway and Runner as <paramref name="personId"/>.</summary>
    public async Task<ChannelOrphans> ListAsync(string personId, CancellationToken ct)
    {
        var list = List();
        var person = Person(personId);
        var items = new List<ChannelOrphan>();
        var notRead = new List<ChannelOrphanServer>();
        foreach (var slot in bindings.Current.Slots)
            foreach (var (channel, entries) in slot.PerChannel)
                if (channel != BindingSet.AnyReleaseChannel && !list.Contains(channel) && entries.Count > 0)
                    items.Add(new(Console, Console, channel, ChannelOrphanKinds.ConsoleBinding, ConsoleBindings.SectionOf(slot.Kind), slot.Name, null, $"bound to {entries[0].Connection}"));

        foreach (var server in Servers())
        {
            var (status, body) = await CallAsync(server, person, HttpMethod.Get, "api/v1/definitions", null, ct);
            if (status != 200 || body?["channels"] is not JsonArray held)
            {
                notRead.Add(new(server.InstanceId, server.Name, Problem(server, status, body)));
                continue;
            }
            if (server.Kind == SuiteKinds.Runner) items.AddRange(RunnerChannels(server, list));
            foreach (var entry in held.OfType<JsonObject>())
            {
                var channel = (string?)entry["channel"] ?? "";
                if (list.Contains(channel)) continue;
                foreach (var b in (entry["bindings"] as JsonArray ?? []).OfType<JsonObject>())
                    items.Add(new(server.InstanceId, server.Name, channel, ChannelOrphanKinds.Binding, (string?)b["kind"], (string?)b["name"] ?? "", (string?)b["slot"], $"bound to {(string?)b["bound_to"]}"));
                foreach (var d in (entry["definitions"] as JsonArray ?? []).OfType<JsonObject>())
                    items.Add(new(server.InstanceId, server.Name, channel, ChannelOrphanKinds.Version, (string?)d["kind"], (string?)d["name"] ?? "", null, Versions((int?)d["active"], (int?)d["staged"])));
            }
            if (server.Kind != SuiteKinds.Gateway) continue;
            var (instancesStatus, listed) = await CallAsync(server, person, HttpMethod.Get, "api/v1/app-instances", null, ct);
            if (instancesStatus != 200 || listed?["instances"] is not JsonArray apps)
            {
                notRead.Add(new(server.InstanceId, server.Name, Problem(server, instancesStatus, listed)));
                continue;
            }
            foreach (var app in apps.OfType<JsonObject>())
                if ((string?)app["channel"] is { } channel && !list.Contains(channel))
                    items.Add(new(server.InstanceId, server.Name, channel, ChannelOrphanKinds.AppInstance, null, (string?)app["name"] ?? "", null, $"runs the app {(string?)app["app"]}"));
        }
        return new([.. items.OrderBy(i => i.ServerName, StringComparer.Ordinal).ThenBy(i => i.Channel, StringComparer.Ordinal)
            .ThenBy(i => Order(i.What)).ThenBy(i => i.Kind, StringComparer.Ordinal).ThenBy(i => i.Name, StringComparer.Ordinal).ThenBy(i => i.Slot, StringComparer.Ordinal)], notRead);
    }

    private static int Order(string what) => ChannelOrphanKinds.All.ToList().IndexOf(what);

    private static string Versions(int? active, int? staged) =>
        string.Join(", ", new[] { active is { } a and > 0 ? $"version {a} served" : null, staged is { } s ? $"version {s} staged" : null }.OfType<string>()) is { Length: > 0 } words ? words : "nothing served";

    // the channels a Runner group's runner.yaml names, as the console's copy holds them, that the list does not hold
    private IEnumerable<ChannelOrphan> RunnerChannels(RegisteredInstance runner, ReleaseChannelList list)
    {
        var file = Path.Combine(channels.ConfigDirectory, ConsoleConfigRepository.ServersFolder.TrimEnd('/'), runner.InstanceId, DbDataKit.Runner.Api.RunnerGroupConfig.FileName);
        if (!File.Exists(file)) yield break;
        foreach (var channel in DbDataKit.Runner.Api.RunnerGroupConfig.NamedChannels(File.ReadAllText(file), file))
            if (!list.Contains(channel))
                yield return new(runner.InstanceId, runner.Name, channel, ChannelOrphanKinds.RunnerChannel, null, channel, null, "served by the group (runner.yaml)");
    }

    private static string Problem(RegisteredInstance server, int status, JsonNode? body) =>
        status is 502 or 503 or 504 || body is null
            ? $"{server.Name} did not answer."
            : $"{server.Name} answered {status}: {(string?)body["error"] ?? body.ToJsonString()}";

    private async Task<(int Status, JsonNode? Body)> CallAsync(RegisteredInstance server, RelayPerson person, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        try { return await relay.CallAsAsync(server, person.Id, person.Name, method, path, body, ct); }
        catch (HttpRequestException ex)
        {
            // recovery: a server that cannot be reached is named in the list with what the call met, and the others are still asked
            return (502, new JsonObject { ["error"] = ex.Message });
        }
    }

    private RegisteredInstance Server(string server) =>
        Servers().FirstOrDefault(s => s.InstanceId == server || s.Name == server)
        ?? throw new OperationFailedException($"There is no Gateway or Runner '{server}'.") { Reason = OperationFailures.NotFound };

    /// <summary>Moves one item to <see cref="ChannelOrphanInput.To"/>, a channel of the list, as <paramref name="personId"/>; the old channel keeps nothing of it.</summary>
    public async Task<ChannelOrphanDone> MoveAsync(ChannelOrphanInput item, string personId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        var list = List();
        if (string.IsNullOrWhiteSpace(item.To)) throw new OperationFailedException("Name the channel of the list it moves to: `to`.");
        var to = item.To.Trim();
        if (list.NotOnList(to, "The channel it moves to") is { } notListed) throw new OperationFailedException(notListed);
        return await ActAsync(item, to, personId, ct);
    }

    /// <summary>Removes one item as <paramref name="personId"/>.</summary>
    public Task<ChannelOrphanDone> RemoveAsync(ChannelOrphanInput item, string personId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        return ActAsync(item, null, personId, ct);
    }

    private async Task<ChannelOrphanDone> ActAsync(ChannelOrphanInput item, string? to, string personId, CancellationToken ct)
    {
        var list = List();
        if (list.Contains(item.Channel)) throw new OperationFailedException($"'{item.Channel}' is on the channels list; this moves and removes only what is left under a channel the list does not hold.");
        var person = Person(personId);
        var doing = to is null ? "removed" : $"moved to '{to}'";
        if (item.What == ChannelOrphanKinds.ConsoleBinding)
        {
            if (item.Server != Console) throw new OperationFailedException("A console binding is the console's: its server is 'console'.");
            return new(MoveConsoleBinding(item, to, personId) + $" {doing}.");
        }

        var server = Server(item.Server);
        var kind = item.What is ChannelOrphanKinds.Binding or ChannelOrphanKinds.Version ? Escape(item.Kind) : "";
        var name = Uri.EscapeDataString(item.Name);
        var from = Uri.EscapeDataString(item.Channel);
        switch (item.What)
        {
            case ChannelOrphanKinds.Binding:
                if (string.IsNullOrWhiteSpace(item.Slot)) throw new OperationFailedException("A binding names its slot: `slot`.");
                if (to is not null)
                {
                    var boundTo = await BoundToAsync(server, person, item, ct);
                    Expect(await CallAsync(server, person, HttpMethod.Put, $"api/v1/bindings/{Uri.EscapeDataString(to)}/{kind}/{name}", new JsonObject { ["slots"] = new JsonObject { [item.Slot] = boundTo } }, ct), server, $"bind {item.Slot} of {item.Name} in '{to}'");
                }
                var unbound = await CallAsync(server, person, HttpMethod.Delete, $"api/v1/bindings/{from}/{kind}/{name}/{Uri.EscapeDataString(item.Slot)}", null, ct);
                // a slot a version in the old channel declares stays bound there until that version leaves it: the server refuses to empty it
                if (to is not null && unbound.Status == 409)
                    return new($"The slot {item.Slot} of the {item.Kind} '{item.Name}' on {server.Name} is bound in '{to}' as it was in '{item.Channel}'. Its binding in '{item.Channel}' stays while a version there declares the slot "
                        + $"({(string?)unbound.Body?["error"]}): move or remove that version, then remove this binding.");
                Expect(unbound, server, $"take {item.Slot} of {item.Name} out of '{item.Channel}'");
                return new($"The binding of {item.Slot} of the {item.Kind} '{item.Name}' on {server.Name} is {doing}.");

            case ChannelOrphanKinds.Version:
                if (to is not null) await PromoteAsync(server, person, item, to, ct);
                Expect(await CallAsync(server, person, HttpMethod.Post, $"api/v1/definitions/{kind}/{name}/retire", new JsonObject { ["channel"] = item.Channel }, ct), server, $"retire {item.Name} in '{item.Channel}'");
                return new($"The {item.Kind} '{item.Name}' on {server.Name} is {doing}.");

            case ChannelOrphanKinds.AppInstance:
                if (server.Kind != SuiteKinds.Gateway) throw new OperationFailedException($"{server.Name} is not a Gateway: app instances are a Gateway's.");
                if (to is null)
                    Expect(await CallAsync(server, person, HttpMethod.Delete, $"api/v1/app-instances/{name}", null, ct), server, $"remove the app instance {item.Name}");
                else
                    Expect(await CallAsync(server, person, HttpMethod.Put, $"api/v1/app-instances/{name}", await SavedAgainAsync(server, person, item, to, ct), ct), server, $"save the app instance {item.Name} in '{to}'");
                return new($"The app instance '{item.Name}' on {server.Name} is {doing}.");

            case ChannelOrphanKinds.RunnerChannel:
                if (server.Kind != SuiteKinds.Runner) throw new OperationFailedException($"{server.Name} is not a Runner: the channels a group serves are a Runner group's.");
                var served = await ServedAsync(server, person, ct);
                var kept = served.Where(c => c != item.Channel).ToList();
                if (to is not null && !kept.Contains(to)) kept.Add(to);
                if (kept.Count == 0) throw new OperationFailedException($"{server.Name} serves only '{item.Channel}': move it to a channel of the list instead.");
                Expect(await CallAsync(server, person, HttpMethod.Put, "api/v1/settings/channels", new JsonObject { ["value"] = new JsonArray([.. kept.Select(c => (JsonNode)c)]) }, ct), server, "change the channels the group serves");
                return new($"The channel '{item.Channel}' that {server.Name} serves is {doing}.");

            default:
                throw new OperationFailedException($"'{item.What}' is not something the list holds; it holds {string.Join(", ", ChannelOrphanKinds.All)}.");
        }
    }

    private static string Escape(string? kind) =>
        string.IsNullOrWhiteSpace(kind) ? throw new OperationFailedException("A version or a binding names its kind: `kind`.") : Uri.EscapeDataString(kind);

    private static void Expect((int Status, JsonNode? Body) answer, RegisteredInstance server, string doing)
    {
        if (answer.Status is >= 200 and < 300) return;
        var said = (string?)answer.Body?["error"] ?? answer.Body?.ToJsonString() ?? "no answer";
        throw new OperationFailedException($"{server.Name} did not {doing}: {said}")
        {
            Reason = answer.Status switch { 404 => OperationFailures.NotFound, 409 => OperationFailures.Conflict, 403 => OperationFailures.Forbidden, 502 or 503 or 504 => OperationFailures.Upstream, _ => null },
        };
    }

    private async Task<string> BoundToAsync(RegisteredInstance server, RelayPerson person, ChannelOrphanInput item, CancellationToken ct)
    {
        var (status, body) = await CallAsync(server, person, HttpMethod.Get, "api/v1/definitions", null, ct);
        Expect((status, body), server, "say what it holds");
        var binding = (body?["channels"] as JsonArray ?? []).OfType<JsonObject>().Where(c => (string?)c["channel"] == item.Channel)
            .SelectMany(c => (c["bindings"] as JsonArray ?? []).OfType<JsonObject>())
            .FirstOrDefault(b => (string?)b["kind"] == item.Kind && (string?)b["name"] == item.Name && (string?)b["slot"] == item.Slot);
        return (string?)binding?["bound_to"] ?? throw new OperationFailedException($"{server.Name} binds no slot {item.Slot} of the {item.Kind} '{item.Name}' in '{item.Channel}'.") { Reason = OperationFailures.NotFound };
    }

    // the active version is published to the new channel by the promotion the console already runs, within the same server; a staged one follows it, staged.
    // An app's version on a Gateway goes by the Gateway's own app call with the same package, as a deploy sends it: the publish API asks a signature of an app
    // that the app call does not
    private async Task PromoteAsync(RegisteredInstance server, RelayPerson person, ChannelOrphanInput item, string to, CancellationToken ct)
    {
        if (server.Kind == SuiteKinds.Gateway && item.Kind == DbDataKit.Apps.AppInstanceStore.AppKind)
        {
            await MoveAppAsync(server, person, item, to, ct);
            return;
        }
        var (status, body) = await CallAsync(server, person, HttpMethod.Get, $"api/v1/definitions/{Escape(item.Kind)}/{Uri.EscapeDataString(item.Name)}", null, ct);
        Expect((status, body), server, $"describe the {item.Kind} '{item.Name}'");
        var head = (body?["channels"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(c => (string?)c["channel"] == item.Channel)
            ?? throw new OperationFailedException($"{server.Name} holds nothing of the {item.Kind} '{item.Name}' in '{item.Channel}'.") { Reason = OperationFailures.NotFound };
        try
        {
            if ((int?)head["active"] is { } active and > 0)
                await promotions.PromoteAsync(server.InstanceId, server.InstanceId, new PromoteRequest(item.Kind!, item.Name, item.Channel, to, active, "serve", Note: $"moved from '{item.Channel}', which the channels list no longer holds"), person, ct);
            if ((int?)head["staged"] is { } staged)
                await promotions.PromoteAsync(server.InstanceId, server.InstanceId, new PromoteRequest(item.Kind!, item.Name, item.Channel, to, staged, "stage", Note: $"moved from '{item.Channel}', which the channels list no longer holds"), person, ct);
        }
        catch (DefinitionPromotionException ex)
        {
            throw new OperationFailedException(ex.Message, ex) { Reason = ex.Status == 409 ? OperationFailures.Conflict : null };
        }
    }

    private async Task MoveAppAsync(RegisteredInstance server, RelayPerson person, ChannelOrphanInput item, string to, CancellationToken ct)
    {
        var name = Uri.EscapeDataString(item.Name);
        var (status, body) = await CallAsync(server, person, HttpMethod.Get, $"api/v1/definitions/{Uri.EscapeDataString(item.Kind!)}/{name}", null, ct);
        Expect((status, body), server, $"describe the app '{item.Name}'");
        var head = (body?["channels"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(c => (string?)c["channel"] == item.Channel);
        var active = (int?)head?["active"] ?? 0;
        if (active <= 0) throw new OperationFailedException($"{server.Name} serves no version of the app '{item.Name}' in '{item.Channel}'.") { Reason = OperationFailures.NotFound };
        var (read, version) = await CallAsync(server, person, HttpMethod.Get, $"api/v1/definitions/{Uri.EscapeDataString(item.Kind!)}/{name}/versions/{active}", null, ct);
        Expect((read, version), server, $"read version {active} of the app '{item.Name}'");
        // the version's content is the package the app call takes: its manifest and its files
        if ((string?)version?["manifest"] is not { } content || JsonNode.Parse(content) is not JsonObject package) throw new OperationFailedException($"{server.Name} answered version {active} of the app '{item.Name}' without its package.");
        package["note"] = $"moved from '{item.Channel}', which the channels list no longer holds";
        var path = to == List().ChannelWhenNoneNamedOrNull() ? $"api/v1/apps/{name}" : $"api/v1/apps/{name}/channels/{Uri.EscapeDataString(to)}";
        Expect(await CallAsync(server, person, HttpMethod.Put, path, package, ct), server, $"publish the app '{item.Name}' to '{to}'");
    }

    // the instance as the Gateway lists it, saved again with only its channel changed
    private async Task<JsonObject> SavedAgainAsync(RegisteredInstance server, RelayPerson person, ChannelOrphanInput item, string to, CancellationToken ct)
    {
        var (status, body) = await CallAsync(server, person, HttpMethod.Get, "api/v1/app-instances", null, ct);
        Expect((status, body), server, "list its app instances");
        var instance = (body?["instances"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(i => (string?)i["name"] == item.Name)
            ?? throw new OperationFailedException($"{server.Name} has no app instance '{item.Name}'.") { Reason = OperationFailures.NotFound };
        return new JsonObject
        {
            ["app"] = instance["app"]?.DeepClone(), ["pin"] = instance["pin"]?.DeepClone(), ["title"] = instance["title"]?.DeepClone(), ["previews"] = instance["previews"]?.DeepClone(),
            ["settings"] = instance["settings"]?.DeepClone(), ["bindings"] = instance["bindings"]?.DeepClone(), ["channel"] = to,
        };
    }

    private async Task<IReadOnlyList<string>> ServedAsync(RegisteredInstance runner, RelayPerson person, CancellationToken ct)
    {
        var (status, body) = await CallAsync(runner, person, HttpMethod.Get, "api/v1/settings", null, ct);
        Expect((status, body), runner, "say which channels it serves");
        return [.. (body?["channels"] as JsonArray ?? []).Select(c => (string?)c).OfType<string>()];
    }

    private string MoveConsoleBinding(ChannelOrphanInput item, string? to, string personId)
    {
        var section = item.Kind ?? "";
        if (ConsoleBindings.KindOf(section, item.Name) is not { } kind) throw new OperationFailedException($"There is no section '{section}' in bindings.yml: it has delivery and models.");
        var slot = bindings.Current.Find(kind, item.Name);
        if (slot is null || !slot.PerChannel.TryGetValue(item.Channel, out var entries) || entries.Count == 0)
            throw new OperationFailedException($"bindings.yml binds no {section} slot '{item.Name}' in '{item.Channel}'.") { Reason = OperationFailures.NotFound };
        var perChannel = slot.PerChannel.Where(c => c.Key != item.Channel).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
        if (to is not null)
        {
            if (perChannel.TryGetValue(to, out var there) && there.Count > 0 && there[0].Connection != entries[0].Connection)
                throw new OperationFailedException($"bindings.yml binds the {section} slot '{item.Name}' in '{to}' to {there[0].Connection} already: remove this one, or change '{to}' on the Bindings page.") { Reason = OperationFailures.Conflict };
            perChannel[to] = entries;
        }
        var outcome = bindings.SetSlot(section, item.Name, perChannel, null, personId, to is null ? $"remove '{item.Channel}', which the channels list no longer holds" : $"move '{item.Channel}' to '{to}'");
        if (outcome.NeedsConfirmation.Count > 0)
            throw new OperationFailedException($"The {section} slot '{item.Name}' in '{to}' would use production's connection, which an administrator confirms on the Bindings page; nothing was changed.") { Reason = OperationFailures.Conflict, Code = "confirm" };
        if (!outcome.Saved)
            throw new OperationFailedException($"bindings.yml was not saved: {string.Join(" ", outcome.Diagnostics.Where(d => d.Severity == "error").Select(d => d.Message))}");
        return $"The {section} binding '{item.Name}' in '{item.Channel}' of the console's bindings.yml is";
    }
}
