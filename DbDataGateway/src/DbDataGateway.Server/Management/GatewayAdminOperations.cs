using System.ComponentModel;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.Web.Trust;

namespace DbDataGateway.Server.Management;

/// <summary>The input of an operation that takes nothing (a list).</summary>
public sealed record GatewayAdminNoInput;

/// <summary>The input of an operation on one data source.</summary>
public sealed record GatewayDataSourceInput([property: Description("The data source's name, as data-source list gives it.")] string Name);

/// <summary>The input of <c>data-source write</c>.</summary>
public sealed record GatewayDataSourceWriteInput(
    [property: Description("The data source's name: a letter followed by letters, digits, '.', '_' or '-' (up to 64).")] string Name,
    [property: Description("The whole connection file in YAML, e.g. \"engine: postgres\\nconnection_string: Host=db;Database=sales\\nauth:\\n  username: reader\\n  password_secret: secret://sales-reader\\n\". A secret is named by reference, never written in the file.")] string Text,
    [property: Description("The version data-source show gave, so a change made since is refused rather than overwritten; leave out to create a data source.")] string? ExpectedVersion = null);

/// <summary>The input of <c>data-source remove</c>.</summary>
public sealed record GatewayDataSourceRemoveInput(
    [property: Description("The data source's name.")] string Name,
    [property: Description("The version data-source show gave, so a change made since is refused rather than removed.")] string? ExpectedVersion = null);

/// <summary>A data source of this Gateway.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Version">The SHA-256 of its file, which a write or a removal names.</param>
/// <param name="Valid">Whether the file loads.</param>
/// <param name="Engine">The database engine it reaches.</param>
/// <param name="Access">Whether it is read-only or read-write.</param>
/// <param name="ManagedBy">The paired client that manages it, when one does.</param>
public sealed record GatewayDataSourceLine(string Name, string Version, bool Valid, string? Engine, string? Access, string? ManagedBy);

/// <summary>The data sources of this Gateway.</summary>
public sealed record GatewayDataSourceList(IReadOnlyList<GatewayDataSourceLine> DataSources);

/// <summary>A secret a data source's file names: the slot a channel binds before a version naming it is served.</summary>
/// <param name="Slot">The slot's name.</param>
/// <param name="Path">Where in the file the secret is named.</param>
/// <param name="Reference">The reference the file gives.</param>
/// <param name="BoundTo">The secret the slot is bound to here; null while it is not bound.</param>
public sealed record GatewayDataSourceSlot(string Slot, string? Path, string? Reference, string? BoundTo);

/// <summary>One data source: its file and the secrets it names.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Text">The connection file, with secrets named by reference; its grants and serving policy are in it.</param>
/// <param name="Version">The SHA-256 of the file, which a write or a removal names.</param>
/// <param name="Group">Whether the group's state holds it rather than a file of this instance.</param>
/// <param name="SecretSlots">The secrets the file names, and what each is bound to.</param>
public sealed record GatewayDataSourceShown(string Name, string Text, string Version, bool Group, IReadOnlyList<GatewayDataSourceSlot> SecretSlots);

/// <summary>A field of a data source a write changed.</summary>
/// <param name="Field">The field.</param>
/// <param name="Change">added, changed or removed.</param>
public sealed record GatewayDataSourceChange(string Field, string Change);

/// <summary>What the validator says about a data source's file.</summary>
public sealed record GatewayDataSourceDiagnostic(string? Code, string? Severity, string? Message, int? Line);

/// <summary>A data source written.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Version">The version of the file now.</param>
/// <param name="Created">Whether there was none before.</param>
/// <param name="Changes">What changed, field by field.</param>
/// <param name="Diagnostics">Warnings about the file that did not stop the write, such as a certificate check turned off.</param>
public sealed record GatewayDataSourceWritten(string Name, string? Version, bool Created, IReadOnlyList<GatewayDataSourceChange> Changes, IReadOnlyList<GatewayDataSourceDiagnostic> Diagnostics);

/// <summary>A data source removed.</summary>
public sealed record GatewayDataSourceRemoved(string Name, bool Removed);

/// <summary>Whether the Gateway reached the data source's database and signed in, in words.</summary>
/// <param name="Name">The data source.</param>
/// <param name="Ok">Whether it connected.</param>
/// <param name="Message">What went wrong, when it did.</param>
/// <param name="Kind">The kind of failure, when it failed.</param>
/// <param name="ElapsedMs">How long the try took.</param>
public sealed record GatewayDataSourceTested(string Name, bool Ok, string? Message, string? Kind, long ElapsedMs);

/// <summary>
/// One call of the Gateway's data sources API (<c>GET</c>, <c>PUT</c> or <c>DELETE</c> under <c>/api/v1/data-sources</c>) as the person an operation runs for: the method, the path after the
/// prefix, the body, the version the caller names, the person.
/// </summary>
public delegate Task<ManagementResult> GatewayDataSourceCall(string method, string[] rest, string? body, string? expectedVersion, OperationCaller caller, CancellationToken cancellationToken);

/// <summary>
/// The Gateway's operations for its administrators: its data sources (<c>data-source list|show|write|remove</c>), as a person does them on the Gateway's Data sources screen and as an agent does them
/// for them on the console's MCP endpoint. They run the management API's code for the route (<see cref="GatewayDataSources"/>), so a write is validated, committed and audited as the screen's is.
/// The pipeline checks each operation's role (<c>admin</c>); nothing here compares one. They are not offered by the <c>mcp</c> module, which serves the Gateway's end users.
/// Design: docs/agent-tools.md#the-gateways-tools
/// </summary>
/// <param name="dataSources">The data sources API as the person calls it.</param>
public sealed class GatewayAdminOperations(GatewayDataSourceCall dataSources)
{
    /// <summary>The operations over a Gateway's data sources API, the caller made from the management token of the call being run.</summary>
    public static GatewayAdminOperations FromToken(GatewayDataSources dataSources, Func<ValidatedToken?> token)
    {
        ArgumentNullException.ThrowIfNull(dataSources);
        ArgumentNullException.ThrowIfNull(token);
        return new((method, rest, body, expected, caller, cancellation) => token() is { } held
            ? dataSources.HandleAsync(method, rest, body, expected, new ManagementCaller(held), cancellation)
            : throw new OperationFailedException($"The call of {caller.Person} carries no token of this Gateway."));
    }

    public Operation<GatewayAdminNoInput, GatewayDataSourceList> DataSourceList => new("data-source", "list", "Lists this Gateway's data sources: the engine each reaches, whether its file loads, and its version",
        EffectClass.OfflineOnly, async (caller, _, cancellation) =>
        {
            var body = Answered(await dataSources("GET", [], null, null, caller, cancellation).ConfigureAwait(false));
            return new GatewayDataSourceList([.. (body["data_sources"] as JsonArray ?? []).OfType<JsonObject>().Select(d => new GatewayDataSourceLine(Text(d, "name") ?? "", Text(d, "version") ?? "",
                Flag(d, "valid"), Text(d, "engine"), Text(d, "access"), Text(d, "managed_by")))]);
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        Text = list => list.DataSources.Count == 0 ? "This Gateway has no data source." : string.Join('\n', list.DataSources.Select(d => $"{d.Name}  {d.Engine}{(d.Valid ? "" : "  (does not load)")}")),
    };

    public Operation<GatewayDataSourceInput, GatewayDataSourceShown> DataSourceShow => new("data-source", "show", "Shows a data source's connection file, its version and the secrets it names",
        EffectClass.OfflineOnly, async (caller, input, cancellation) =>
        {
            var body = Answered(await dataSources("GET", [Uri.EscapeDataString(input.Name)], null, null, caller, cancellation).ConfigureAwait(false));
            return new GatewayDataSourceShown(Text(body, "name") ?? input.Name, Text(body, "text") ?? "", Text(body, "version") ?? "", Flag(body, "group"),
                [.. Objects(body, "secret_slots").Select(o => new GatewayDataSourceSlot(Text(o, "slot") ?? "", Text(o, "path"), Text(o, "reference"), Text(o, "bound_to")))]);
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        TargetInput = ["name"],
        Text = shown => $"{shown.Name} (version {shown.Version[..Math.Min(12, shown.Version.Length)]}):\n{shown.Text}",
    };

    public Operation<GatewayDataSourceWriteInput, GatewayDataSourceWritten> DataSourceWrite => new("data-source", "write",
        "Adds or changes a data source from its whole connection file; a file that would make the configuration invalid is refused with the reasons, and nothing is written", EffectClass.RepoFilesOnly,
        async (caller, input, cancellation) =>
        {
            var request = new JsonObject { ["text"] = input.Text, ["expected_version"] = input.ExpectedVersion };
            var body = Answered(await dataSources("PUT", [Uri.EscapeDataString(input.Name)], request.ToJsonString(), null, caller, cancellation).ConfigureAwait(false));
            return new GatewayDataSourceWritten(Text(body, "name") ?? input.Name, Text(body, "version"), Flag(body, "created"),
                [.. Objects(body, "changes").Select(o => new GatewayDataSourceChange(Text(o, "field") ?? "", Text(o, "change") ?? ""))],
                [.. Objects(body, "diagnostics").Select(o => new GatewayDataSourceDiagnostic(Text(o, "code"), Text(o, "severity"), Text(o, "message"), o["line"] is JsonValue l && l.TryGetValue<int>(out var line) ? line : null))]);
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        TargetInput = ["name"],
        Text = done => $"{(done.Created ? "Added" : "Changed")} the data source {done.Name}.",
    };

    public Operation<GatewayDataSourceRemoveInput, GatewayDataSourceRemoved> DataSourceRemove => new("data-source", "remove", "Removes a data source; what is served from it stops being served",
        EffectClass.RepoFilesOnly, async (caller, input, cancellation) =>
        {
            var body = Answered(await dataSources("DELETE", [Uri.EscapeDataString(input.Name)], null, input.ExpectedVersion, caller, cancellation).ConfigureAwait(false));
            return new GatewayDataSourceRemoved(Text(body, "name") ?? input.Name, Flag(body, "removed"));
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        Traits = TraitTable.For(EffectClass.RepoFilesOnly) | Traits.Deletes,
        TargetInput = ["name"],
        Text = done => $"Removed the data source {done.Name}.",
    };

    public Operation<GatewayDataSourceInput, GatewayDataSourceTested> DataSourceTest => new("data-source", "test", "Connects to a data source's database once and says whether it was reached and accepted the sign-in; reads no row",
        EffectClass.TargetReadOnly, async (caller, input, cancellation) =>
        {
            var body = Answered(await dataSources("POST", [Uri.EscapeDataString(input.Name), "test"], null, null, caller, cancellation).ConfigureAwait(false));
            return new GatewayDataSourceTested(input.Name, Flag(body, "ok"), Text(body, "message"), Text(body, "kind"), body["elapsed_ms"] is JsonValue ms && ms.TryGetValue<long>(out var elapsed) ? elapsed : 0);
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        // it signs in and reads no row, so an agent data rule on reading data leaves it alone
        Traits = Traits.ReadsDefinitions,
        TargetInput = ["name"],
        Text = done => done.Ok ? $"{done.Name} connected in {done.ElapsedMs} ms." : $"{done.Name} did not connect: {done.Message}",
    };

    /// <summary>Every operation of the Gateway for its administrators, in the order of its golden list.</summary>
    public IReadOnlyList<Operation> All => [DataSourceList, DataSourceShow, DataSourceWrite, DataSourceRemove, DataSourceTest];

    // the answer's body when it succeeded; else its sentence, with the validator's reasons when the file was refused for them
    private static JsonObject Answered(ManagementResult answer)
    {
        if (answer.Status is >= 200 and < 300 && answer.Body is JsonObject body) return body;
        var error = answer.Body is JsonObject o && Text(o, "error") is { } e ? e : $"The answer was {answer.Status}.";
        if (answer.Body is JsonObject withReasons && withReasons["diagnostics"] is JsonArray reasons && reasons.Count > 0)
            error += " " + string.Join(" ", reasons.OfType<JsonObject>().Select(r => Text(r, "message")).Where(m => m is not null));
        throw new OperationFailedException(error)
        {
            Reason = answer.Status switch { 403 => OperationFailures.Forbidden, 404 => OperationFailures.NotFound, 409 => OperationFailures.Conflict, _ => null },
        };
    }

    private static string? Text(JsonObject node, string name) => node[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool Flag(JsonObject node, string name) => node[name] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    private static IEnumerable<JsonObject> Objects(JsonObject node, string name) => (node[name] as JsonArray ?? []).OfType<JsonObject>();
}
