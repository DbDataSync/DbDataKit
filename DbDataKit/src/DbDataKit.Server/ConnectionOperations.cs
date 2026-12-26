using System.ComponentModel;
using DbDataKit.Cli;
using DbDataKit.Connections;
using DbDataKit.Knowledge;
using DbDataKit.Operations;

namespace DbDataKit.Server;

/// <summary>The input of <c>connection list</c>: it takes nothing.</summary>
public sealed record ConnectionListInput;

/// <summary>The connections of outside systems this console keeps, with the kinds and the http flavors it makes templates of.</summary>
public sealed record ConnectionList(IReadOnlyList<string> Kinds, IReadOnlyList<string> Flavors, IReadOnlyList<OutsideConnectionView> Connections);

/// <summary>The input of an operation that acts on one connection by its name.</summary>
public sealed record ConnectionNameInput([property: Description("The connection's name, as connection list gives it.")] string Name);

public sealed record ConnectionTemplateInput(
    [property: Description("The kind: http, model-provider, smtp, sftp, scp, ftps, smb, s3, azure-blob, report-catalog, openbao, hashicorp-vault, azure-key-vault or database.")] string Kind,
    [property: Description("The connection's name: a letter, then letters, digits, '-', '_' and '.'.")] string Name,
    [property: Description("For kind http: slack, teams, signed or oauth. For kind database: the engine, sqlserver (the default), postgres, mysql, mariadb, oracle or odbc (read through an ODBC proxy).")] string? Flavor = null);

/// <summary>A starting file for a connection, and the reference the console keeps each sign-in secret of it under, by field (what a form writes when a method needs that secret).</summary>
public sealed record ConnectionTemplate(string Yaml, IReadOnlyDictionary<string, string> SecretReferences);

public sealed record ConnectionFileInput(
    [property: Description("The connection's name; the file's name: must match.")] string Name,
    [property: Description("The whole file (connection/2), with secrets as references (secret:...), never their values.")] string Yaml);

/// <summary>What the console's reading of a file found, each with its line.</summary>
public sealed record ConnectionChecked(IReadOnlyList<DiagnosticView> Diagnostics);

/// <summary>A file that was saved, with the warnings its reading gave (a file with errors is not saved: the call fails with them).</summary>
public sealed record ConnectionWritten(IReadOnlyList<DiagnosticView> Diagnostics);

/// <summary>A connection that was removed, by its name.</summary>
public sealed record ConnectionRemoved(string Name);

/// <summary>
/// Whether the system was reached and accepted the sign-in, in words; never a secret. For a database connection tested on a Runner, <c>Server</c> names the Runner, <c>Step</c> is how far it got
/// (<c>connection</c>, <c>login</c>, <c>connect</c>) and <c>Databases</c> are the databases a SQL Server login can open there.
/// </summary>
public sealed record ConnectionTested(bool Ok, bool? Reached, string SignIn, string Message, string? Kind, bool Temporary, int? Status, long Milliseconds)
{
    public string? Server { get; init; }

    public string? Step { get; init; }

    public IReadOnlyList<string>? Databases { get; init; }
}

/// <summary>The input of <c>connection test</c>.</summary>
public sealed record ConnectionTestInput(
    [property: Description("The connection's name, as connection list gives it.")] string Name,
    [property: Description("For a database connection: the Runner (its id or name) to test it on. The console sends the connection there and the Runner opens it with the login it holds.")] string? Server = null);

public sealed record ConnectionSecretInput(
    [property: Description("The connection's name.")] string Name,
    [property: Description("The secret's field: key, password, client_secret, certificate, certificate_password, private_key, passphrase, or the name of a placeholder of the endpoint.")] string Field,
    [property: Description("The secret's value. It is kept in the console's secret store and is in no answer, file or audit entry.")] string Value);

/// <summary>The reference to write in the file for a secret that was stored.</summary>
public sealed record ConnectionSecretStored(bool Stored, string Reference);

public sealed record ConnectionWebhookInput(
    [property: Description("The connection's name.")] string Name,
    [property: Description("The webhook's whole address, as the service gave it.")] string Url,
    [property: Description("For a service the console does not know: which path segments (from 0) are secret.")] IReadOnlyList<int>? PathSegments = null,
    [property: Description("For a service the console does not know: which query keys hold secrets.")] IReadOnlyList<string>? QueryKeys = null);

/// <summary>A webhook address split into the template the file shows and the references of the secret parts kept in the store.</summary>
public sealed record ConnectionWebhookSplit(bool Detected, string? Service, string? Format, string? Template, IReadOnlyDictionary<string, string>? Secrets, string? Error = null, int? PathSegments = null, IReadOnlyList<string>? QueryKeys = null);

/// <summary>Whether the provider revoked the connection's refresh token, in words; the token is forgotten here either way.</summary>
public sealed record ConnectionRevoked(bool Ok, string Message);

/// <summary>
/// The connections of outside systems the console keeps (<c>connections/</c> in its directory), as operations: list them, make a starting file, check and
/// save a file, remove one, test one, keep a secret of one in the secret store, split a webhook address into its template and secrets, and revoke an
/// authorization-code connection's refresh token. The Connections screen (<see cref="OutsideConnectionsController"/>) and an agent call these through
/// the pipeline as the signed-in person (an agent all but the two that take a secret). Listing needs <c>viewer</c> and never shows a secret; every other step needs <c>admin</c>. A secret's value goes
/// into the store and is in no answer and no audit entry, whose target is the connection's name. Starting and finishing a provider's consent page are
/// the browser's steps and stay routes of the screen.
/// Design: docs/agent-tools.md#the-consoles-connections
/// </summary>
public sealed class ConnectionOperations(ConsoleConnections connections, McpClientConnections mcpClients, ConsoleRunnerBindings? runners = null)
{
    /// <summary>The kinds of connection the console keeps, in the order the screen offers them.</summary>
    public static readonly IReadOnlyList<string> Kinds = [ConnectionKinds.Http, ConnectionKinds.ModelProvider, ConnectionKinds.Smtp, ConnectionKinds.Sftp, ConnectionKinds.Scp, ConnectionKinds.Ftps, ConnectionKinds.Smb, ConnectionKinds.S3, ConnectionKinds.AzureBlob, ConnectionKinds.ReportCatalog, ConnectionKinds.OpenBao, ConnectionKinds.HashiCorpVault, ConnectionKinds.AzureKeyVault, ConnectionKinds.Database];

    /// <summary>The flavors of an http connection a template is made for.</summary>
    public static readonly IReadOnlyList<string> Flavors = ["slack", "teams", "signed", "oauth"];

    private static IReadOnlyList<OperationNeed> Admin => [Need.OnServer(OperationRoles.Admin)];

    private static Traits Writes => TraitTable.For(EffectClass.RepoFilesOnly);

    public Operation<ConnectionListInput, ConnectionList> List => new("connection", "list", "Lists the connections of outside systems this console keeps: kind, endpoint, sign-in, each secret's reference and whether it can be read, and the file's problems", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(new ConnectionList(Kinds, Flavors, connections.List())))
    { Needs = [Need.OnServer(OperationRoles.Viewer)] };

    public Operation<ConnectionTemplateInput, ConnectionTemplate> Template => new("connection", "template", "Makes a starting file for a connection of a kind, with its secrets as references to fill in", EffectClass.OfflineOnly,
        (_, input, _) => Task.FromResult(MakeTemplate(input)))
    { Needs = Admin, TargetInput = ["name"] };

    public Operation<ConnectionFileInput, ConnectionChecked> Check => new("connection", "check", "Reads a connection's file as the console would and says what is wrong, each problem with its line; saves nothing", EffectClass.OfflineOnly,
        (_, input, _) => Task.FromResult(new ConnectionChecked(connections.ViewOf(Named(input.Name), input.Yaml ?? "", ConsoleConnections.Check(input.Name, input.Yaml ?? "")).Diagnostics)))
    { Needs = Admin, TargetInput = ["name"] };

    public Operation<ConnectionFileInput, ConnectionWritten> Write => new("connection", "write", "Saves a connection's file when it reads; a file with errors is not saved and the call fails with its problems, each on its line", EffectClass.RepoFilesOnly,
        (_, input, _) =>
        {
            var name = Named(input.Name);
            var (saved, diagnostics) = connections.Save(name, input.Yaml ?? "");
            // the problems go back as the failure's diagnostics, so the screen shows each on its line, an agent reads them, and the audit says the call failed; the sentence repeats nothing the file holds
            if (!saved)
                throw new OperationFailedException($"connections/{name}.yml has errors, so it was not saved.")
                {
                    Diagnostics = [.. diagnostics.Select(d => new OperationDiagnostic(d.Message, d.Code, d.Severity, d.File, d.Line, d.Column, d.Fix))],
                };
            return Task.FromResult(new ConnectionWritten(diagnostics));
        })
    { Needs = Admin, TargetInput = ["name"], Traits = Writes };

    public Operation<ConnectionNameInput, ConnectionRemoved> Remove => new("connection", "remove", "Removes a connection's file; an external model connection takes its MCP clients and their tokens with it", EffectClass.RepoFilesOnly,
        async (caller, input, ct) =>
        {
            if (!connections.Delete(input.Name)) throw new OperationFailedException($"There is no connection named '{input.Name}'.") { Reason = OperationFailures.NotFound };
            await mcpClients.RemoveClientsOf(input.Name, $"removed by {caller.Person}", ct);
            return new ConnectionRemoved(input.Name);
        })
    { Needs = Admin, TargetInput = ["name"], AsksEveryTime = true, Traits = Writes | Traits.Deletes };

    public Operation<ConnectionTestInput, ConnectionTested> Test => new("connection", "test", "Signs in as the file says and calls the system once; says whether it was reached and accepted the sign-in. A database connection is tested on a Runner, which lists a SQL Server login's databases", EffectClass.TargetReadOnly,
        async (caller, input, ct) =>
        {
            var name = Named(input.Name);
            if (!string.IsNullOrWhiteSpace(input.Server) && connections.Find(name) is { IsOutside: false })
                return await TestOnRunnerAsync(caller, name, input.Server.Trim(), ct);
            if (await connections.TestAsync(name, ct) is not { } r) throw new OperationFailedException($"There is no connection named '{input.Name}'.") { Reason = OperationFailures.NotFound };
            return new ConnectionTested(r.Ok, r.Reached, r.SignIn, r.Message, r.Kind?.ToString(), r.Temporary, r.Status, r.Milliseconds);
        })
    { Needs = Admin, TargetInput = ["name"], Traits = Traits.ReadsDefinitions };

    public Operation<ConnectionSecretInput, ConnectionSecretStored> SecretSet => new("connection", "secret-set", "Keeps a secret of a connection (a key, a password, a certificate) in the console's secret store and gives the reference to write in its file", EffectClass.RepoFilesOnly,
        async (_, input, ct) =>
        {
            if (!ConsoleConnections.IsSecretField(input.Field ?? "")) throw new OperationFailedException($"A secret is one of: {string.Join(", ", ConsoleConnections.SecretFields)}, or the name of a placeholder of the endpoint (letters, digits and _).");
            if (string.IsNullOrWhiteSpace(input.Value)) throw new OperationFailedException("Type the secret.");
            return new ConnectionSecretStored(true, await connections.StoreSecretAsync(Named(input.Name), input.Field!, input.Value.Trim(), ct));
        })
    { Needs = Admin, TargetInput = ["name"], AsksEveryTime = true, Traits = Writes };

    public Operation<ConnectionWebhookInput, ConnectionWebhookSplit> Webhook => new("connection", "webhook-split", "Splits a webhook address into the template the file shows and its secret parts, which are kept in the secret store", EffectClass.RepoFilesOnly,
        async (_, input, ct) => await SplitAsync(input, ct))
    { Needs = Admin, TargetInput = ["name"], AsksEveryTime = true, Traits = Writes };

    public Operation<ConnectionNameInput, ConnectionRevoked> Revoke => new("connection", "revoke", "Asks the provider to revoke an authorization-code connection's refresh token and forgets it here", EffectClass.RepoFilesOnly,
        async (_, input, ct) => await connections.RevokeConsentAsync(Named(input.Name), ct) is { } outcome
            ? new ConnectionRevoked(outcome.Ok, outcome.Message)
            : throw new OperationFailedException($"`{input.Name}` is not a saved connection with `sign_in.method: oauth2_authorization_code`."))
    { Needs = Admin, TargetInput = ["name"], Traits = Writes | Traits.Deletes };

    /// <summary>
    /// Every operation of the connections an agent is offered, in the order the golden list of tools has them. Keeping a secret and splitting a webhook
    /// address are left out: an agent's step that waits for its person keeps its input in the inbox, and these inputs are secrets. The screen runs them
    /// through the pipeline as the person, who is never asked.
    /// </summary>
    public IReadOnlyList<Operation> All => [List, Template, Check, Write, Remove, Test, Revoke];

    /// <summary>
    /// The Test of a database connection: the console puts the connection's definition on the Runner (references, never a value), then runs the Runner's <c>connection test</c> as the person, so the Runner resolves the
    /// login in its own store and opens the connection as a run would. The Runner's answer is the console's.
    /// Design: docs/integrations.md#the-form-of-a-connection
    /// </summary>
    private async Task<ConnectionTested> TestOnRunnerAsync(OperationCaller caller, string name, string server, CancellationToken ct)
    {
        if (runners is null) throw new OperationFailedException("This console reaches no Runner to test the connection on.");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (step, _) = await runners.SendAsync(server, name, caller.Person, null, ct);
        if (!step.Ok) throw new OperationFailedException(step.Error ?? $"The connection '{name}' was not sent to '{server}'.") { Reason = step.Status switch { 404 => OperationFailures.NotFound, 502 => OperationFailures.Upstream, _ => null } };
        var (status, body) = await runners.CallOperationAsync(server, caller.Person, "connection", "test", new System.Text.Json.Nodes.JsonObject { ["connection"] = name }, ct);
        if (status != 200 || body is not System.Text.Json.Nodes.JsonObject answer)
            throw new OperationFailedException(body?["error"]?.GetValue<string>() ?? $"'{server}' did not test the connection ({status}).") { Reason = status == 502 ? OperationFailures.Upstream : null };
        var ok = answer["ok"]?.GetValue<bool>() == true;
        var stepName = answer["step"]?.GetValue<string>();
        var connected = answer["connected"]?.GetValue<bool>() == true;
        var databases = answer["databases"] is System.Text.Json.Nodes.JsonArray list ? list.Select(d => d?.GetValue<string>() ?? "").Where(d => d != "").ToList() : null;
        var signIn = connected ? "accepted" : stepName == "connect" && !ok ? "rejected" : "not checked";
        return new ConnectionTested(ok, connected ? true : null, signIn, answer["message"]?.GetValue<string>() ?? "", null, false, null, clock.ElapsedMilliseconds)
        {
            Server = server,
            Step = stepName,
            Databases = databases,
        };
    }

    private static string Named(string? name) =>
        name is { } n && ConsoleConnections.IsName(n) ? n : throw new OperationFailedException("That is not a connection's name: it starts with a letter and has letters, digits, '-', '_' and '.'.");

    private static ConnectionTemplate MakeTemplate(ConnectionTemplateInput input)
    {
        var name = Named(input.Name);
        if (input.Kind == ConnectionKinds.Database)
        {
            if (input.Flavor is { } engine && !ConsoleConnections.DatabaseEngines.Contains(engine))
                throw new OperationFailedException($"A database connection's engine is one of {string.Join(", ", ConsoleConnections.DatabaseEngines)}.");
        }
        else if (input.Flavor is { } flavor && (input.Kind != ConnectionKinds.Http || !Flavors.Contains(flavor)))
            throw new OperationFailedException("A flavor is slack, teams, signed or oauth, and goes with kind http.");
        if (!Kinds.Contains(input.Kind)) throw new OperationFailedException($"The console keeps connections of kind {string.Join(", ", Kinds)}.");
        return new ConnectionTemplate(ConsoleConnections.Template(input.Kind, name, input.Flavor), ConsoleConnections.SecretReferencesOf(name));
    }

    private async Task<ConnectionWebhookSplit> SplitAsync(ConnectionWebhookInput input, CancellationToken ct)
    {
        var name = Named(input.Name);
        if (string.IsNullOrWhiteSpace(input.Url)) throw new OperationFailedException("Paste the webhook's address.");
        if (await connections.StoreWebhookAsync(name, input.Url, input.PathSegments, input.QueryKeys, ct) is { } split)
            return new ConnectionWebhookSplit(true, split.Service, split.Format, split.Template, split.Secrets);

        // nothing recognised and nothing chosen: say how many path segments there are and which query keys, so the person can choose
        var m = System.Text.RegularExpressions.Regex.Match(input.Url.Trim(), @"^https?://[^/?#]+(/[^?#]*)?(\?[^#]*)?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success) throw new OperationFailedException("That is not an http or https address.");
        var segments = (m.Groups[1].Success ? m.Groups[1].Value : "").Split('/', StringSplitOptions.RemoveEmptyEntries).Length;
        var keys = (m.Groups[2].Success ? m.Groups[2].Value[1..] : "").Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=')[0]).ToArray();
        return new ConnectionWebhookSplit(false, null, null, null, null, "This address is not one of the services the editor knows (Slack, Discord, Teams). Say which path segments and query values are secret.", segments, keys);
    }
}
