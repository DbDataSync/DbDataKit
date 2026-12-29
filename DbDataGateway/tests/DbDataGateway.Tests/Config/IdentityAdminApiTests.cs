using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Identity;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Management;
using Microsoft.Extensions.Configuration;

namespace DbDataGateway.Tests.Config;

/// <summary>
/// The identity home's admin API on the Gateway's management API, as a joined console calls it for its screens and its agents: each kind (people, groups, role assignments, app clients,
/// external group mappings, personal access tokens, service accounts) is listed, created and removed by an administrator and refused to anyone else, and each change is one entry of the
/// Gateway's audit, written by its operation.
/// </summary>
public sealed class IdentityAdminApiTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "dbgateway-idadmin-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly StateDatabase state;
    private readonly ListAudit audit = new();
    private readonly GatewayManagement served;

    public IdentityAdminApiTests()
    {
        Directory.CreateDirectory(directory);
        state = TestFolderStates.For(Path.Combine(directory, "home")).Open(IdentityHomeState.Modules);
        served = new GatewayManagement(new ConfigurationBuilder().Build(), directory, "gateway-1", "test",
            identityAdmin: new IdentityAdminApi(state, "https://gateway.example.invalid:7820/identity/"), audit: audit);
    }

    public void Dispose() => TestFolder.Delete(directory);

    /// <summary>An audit log held in memory.</summary>
    private sealed class ListAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];
        public void Append(AuditEntry entry) => Entries.Add(entry);
        public IReadOnlyList<AuditEntry> Read(int limit = 100) => Entries;
    }

    /// <summary>What a console's signed token for Grace, holding <paramref name="roles"/>, makes of a call.</summary>
    private static ManagementCaller Grace(ServerRole roles)
    {
        var now = DateTimeOffset.UtcNow;
        var client = new TrustedTokenIssuer("console-1", "Console", [], ServerRole.Admin);
        return new ManagementCaller(new ValidatedToken(client, "grace", "Grace Hopper", false, roles, new Dictionary<string, ServerRole>(), "token-" + Guid.NewGuid().ToString("N"), now, now.AddMinutes(5)));
    }

    private async Task<(int Status, JsonNode Body)> Call(string method, string path, object? body = null, ServerRole roles = ServerRole.Admin)
    {
        var answer = await served.HandleAsync(method, IdentityAdminApi.Prefix + "/" + path, body is null ? null : JsonSerializer.Serialize(body), Grace(roles));
        return (answer.Status, answer.Body);
    }

    private async Task<JsonArray> List(string path, string key)
    {
        var (status, body) = await Call("GET", path);
        Assert.Equal(200, status);
        return body[key]!.AsArray();
    }

    [Fact]
    public async Task Each_kind_is_listed_created_and_removed_by_an_administrator()
    {
        // people: invited (the link answered once), listed, disabled (kept, so the audit still names them), enabled again
        var invite = await Call("POST", "people", new { email = "ada@example.invalid", role = "viewer", app = "console" });
        Assert.Equal(200, invite.Status);
        Assert.Contains("/invite#", (string)invite.Body["url"]!);
        var ada = new IdentityUserStore(state).CreateUser("Ada Lovelace", "ada@example.invalid", emailVerified: true);
        Assert.Contains(await List("people", "people"), p => (string)p!["id"]! == ada.Id);
        Assert.Equal(204, (await Call("DELETE", $"people/{ada.Id}")).Status);
        Assert.False(new IdentityUserStore(state).Get(ada.Id)!.Enabled);
        Assert.Equal(204, (await Call("POST", $"people/{ada.Id}/enable")).Status);

        // groups, with a member
        var group = (string)(await Call("POST", "groups", new { name = "Operators" })).Body["id"]!;
        Assert.Equal(204, (await Call("POST", $"groups/{group}/members", new { user = ada.Id })).Status);
        Assert.Contains(ada.Id, (await List("groups", "groups")).Single(g => (string)g!["id"]! == group)!["members"]!.AsArray().Select(m => (string)m!));
        Assert.Equal(204, (await Call("DELETE", $"groups/{group}/members/{ada.Id}")).Status);

        // role assignments, to a person and to a group
        Assert.Equal(200, (await Call("POST", "assignments", new { user = ada.Id, server = "build-1", roles = new[] { "operator" } })).Status);
        Assert.Equal(200, (await Call("POST", "assignments", new { group, app = "console", roles = "admin" })).Status);
        var assignments = await List("assignments", "assignments");
        Assert.Equal(2, assignments.Count);
        Assert.True(new HomeDirectory(state).RolesOn(ada.Id, "build-1").Roles.HasFlag(ServerRole.Operator));
        var adas = assignments.Single(a => (string)a!["subject"]! == ada.Id)!;
        Assert.Equal("Ada Lovelace", (string)adas["subject_name"]!);
        Assert.Equal(204, (await Call("DELETE", $"assignments/{(string)adas["id"]!}")).Status);
        Assert.False(new HomeDirectory(state).RolesOn(ada.Id, "build-1").Roles.HasFlag(ServerRole.Operator));
        Assert.Equal(204, (await Call("DELETE", $"groups/{group}")).Status);
        Assert.Empty(await List("assignments", "assignments"));   // the group's assignment went with it

        // app clients: a confidential client's secret is answered once
        var client = await Call("POST", "clients", new { name = "Reports app", redirect_uris = new[] { "https://reports.example.invalid/callback" } });
        Assert.NotNull((string?)client.Body["secret"]);
        var clientId = (string)client.Body["id"]!;
        Assert.DoesNotContain("secret", (await Call("GET", "clients")).Body.ToJsonString());
        // return addresses are added to the ones a client has, https only, and not to an app instance's client, whose list the Gateway keeps
        Assert.Equal(204, (await Call("POST", $"clients/{clientId}/redirect-uris", new { redirect_uris = new[] { "https://sales.example.invalid/-/apps/-/callback", "https://reports.example.invalid/callback" } })).Status);
        Assert.Equal(["https://reports.example.invalid/callback", "https://sales.example.invalid/-/apps/-/callback"], new OidcClients(state).Find(clientId)!.RedirectUris);
        Assert.Equal(400, (await Call("POST", $"clients/{clientId}/redirect-uris", new { redirect_uris = new[] { "http://sales.example.invalid/cb" } })).Status);
        Assert.Equal(400, (await Call("POST", $"clients/{clientId}/redirect-uris", new { })).Status);
        Assert.Equal(404, (await Call("POST", "clients/nobody/redirect-uris", new { redirect_uris = new[] { "https://a.example.invalid/cb" } })).Status);
        var instanceClient = new OidcClients(state).RegisterApp("billing", ["https://billing.example.invalid/cb"]);
        var refused = await Call("POST", $"clients/{instanceClient.ClientId}/redirect-uris", new { redirect_uris = new[] { "https://a.example.invalid/cb" } });
        Assert.Equal(400, refused.Status);
        Assert.Contains("billing", refused.Body.ToJsonString());
        Assert.Equal(204, (await Call("DELETE", $"clients/{clientId}")).Status);
        Assert.Null(new OidcClients(state).Find(clientId));

        // external group mappings
        Assert.Equal(200, (await Call("POST", "group-mappings", new { source = "entra", group = "7f3c1b0e-0001", server = "build-1", project = "retail", roles = new[] { "author" } })).Status);
        var mapping = (await List("group-mappings", "group_mappings")).Single()!;
        Assert.Equal("retail", (string)mapping["project"]!);
        Assert.Equal(204, (await Call("DELETE", $"group-mappings/{(string)mapping["id"]!}")).Status);
        Assert.Empty(await List("group-mappings", "group_mappings"));

        // service accounts and their tokens; a person's token is listed and revoked too
        Assert.Equal(200, (await Call("POST", "service-accounts", new { name = "nightly", description = "the 2am refresh" })).Status);
        var made = await Call("POST", "service-accounts/nightly/tokens", new { name = "report server", no_expiry = true });
        Assert.Equal(200, made.Status);
        var secret = (string)made.Body["token"]!;
        var tokens = new AccessTokens(state, new IdentityUserStore(state));
        Assert.NotNull(tokens.Verify("nightly", secret));
        var adasToken = tokens.Create(ada.Id, "Excel", ada.Id);
        var listed = await List("tokens", "tokens");
        Assert.Equal(2, listed.Count);
        Assert.DoesNotContain(secret.Split('_', 3)[2], listed.ToJsonString());
        Assert.Equal(204, (await Call("DELETE", $"tokens/{adasToken.Record.Id}")).Status);
        Assert.Null(tokens.Verify(ada.Id, adasToken.Secret));
        Assert.Single(await List("service-accounts", "service_accounts"));
        Assert.Equal(204, (await Call("DELETE", "service-accounts/nightly")).Status);
        Assert.Null(tokens.Verify("nightly", secret));
        Assert.Empty(await List("service-accounts", "service_accounts"));
    }

    [Fact]
    public async Task Every_call_is_refused_to_anyone_who_is_not_an_administrator()
    {
        var calls = new (string Method, string Path, object? Body)[]
        {
            ("GET", "people", null), ("POST", "people", new { email = "x@example.invalid" }), ("DELETE", "people/x", null),
            ("GET", "groups", null), ("POST", "groups", new { name = "g" }), ("DELETE", "groups/x", null),
            ("GET", "assignments", null), ("POST", "assignments", new { user = "x", server = "s", roles = "viewer" }), ("DELETE", "assignments/x", null),
            ("GET", "clients", null), ("POST", "clients", new { name = "c", redirect_uris = new[] { "https://c.invalid/cb" } }), ("DELETE", "clients/x", null), ("POST", "clients/x/redirect-uris", new { redirect_uris = new[] { "https://c.invalid/cb" } }),
            ("GET", "group-mappings", null), ("POST", "group-mappings", new { source = "entra", group = "g", server = "s", roles = "viewer" }), ("DELETE", "group-mappings/x", null),
            ("GET", "tokens", null), ("DELETE", "tokens/x", null),
            ("GET", "service-accounts", null), ("POST", "service-accounts", new { name = "s" }), ("DELETE", "service-accounts/s", null),
            ("POST", "service-accounts/s/tokens", new { name = "t" }),
        };
        foreach (var (method, path, body) in calls)
            Assert.Equal(403, (await Call(method, path, body, ServerRole.Viewer | ServerRole.Operator)).Status);
        // nothing was made by any of them
        Assert.Empty(new HomeDirectory(state).Groups());
        Assert.Empty(new OidcClients(state).List());
        Assert.Empty(new AccessTokens(state, new IdentityUserStore(state)).ServiceAccounts());
    }

    [Fact]
    public async Task A_change_on_the_screens_is_one_entry_written_by_its_operation_a_refusal_is_recorded_and_a_read_is_not()
    {
        Assert.Equal(200, (await Call("POST", "groups", new { name = "Auditors" })).Status);
        await List("groups", "groups");
        await List("assignments", "assignments");
        var refused = await Call("POST", "groups", new { name = "Others" }, ServerRole.Viewer | ServerRole.Operator);
        Assert.Equal(403, refused.Status);
        Assert.StartsWith("'group create' needs the role 'admin', and grace holds ", (string)refused.Body["error"]!);

        // the click as one entry with the group's name as its target, the refusal as another naming the group it would have made, the reads not at all
        Assert.Equal(2, audit.Entries.Count);
        Assert.All(audit.Entries, e => Assert.Equal(("group.create", "grace"), (e.Command, e.UserId)));
        Assert.Equal(("Auditors", "ok"), (audit.Entries[0].Target, audit.Entries[0].Outcome));
        Assert.Equal("Others", audit.Entries[1].Target);
        Assert.StartsWith("role: 'group create' needs the role 'admin'", audit.Entries[1].Outcome);
    }

    [Fact]
    public async Task Adding_a_person_to_a_group_names_the_person_as_its_target_and_the_group_in_its_details()
    {
        var bo = new IdentityUserStore(state).CreateUser("Bo", "bo@example.invalid", emailVerified: true);
        var analysts = (string)(await Call("POST", "groups", new { name = "Analysts" })).Body["id"]!;

        Assert.Equal(204, (await Call("POST", $"groups/{analysts}/members", new { user = bo.Id })).Status);
        Assert.Equal(204, (await Call("DELETE", $"groups/{analysts}/members/{bo.Id}")).Status);

        // an auditor finds Bo's entries by Bo's id; the group is in the details
        var members = audit.Entries.Where(e => e.Command.StartsWith("group.member-", StringComparison.Ordinal)).ToList();
        Assert.Equal([("group.member-add", bo.Id, "ok"), ("group.member-remove", bo.Id, "ok")], members.Select(e => (e.Command, e.Target, e.Outcome)));
        Assert.All(members, e => Assert.Equal($"group '{analysts}'", e.Detail));
    }

    /// <summary>An operation audit held in memory.</summary>
    private sealed class Recorded : DbDataKit.Operations.IOperationAudit
    {
        public List<DbDataKit.Operations.OperationAuditEntry> Entries { get; } = [];
        public void Record(DbDataKit.Operations.OperationAuditEntry entry) => Entries.Add(entry);
    }

    [Fact]
    public async Task A_persons_read_of_the_home_is_not_recorded_and_an_agents_same_read_is()
    {
        var recorded = new Recorded();
        var pipeline = new DbDataKit.Operations.OperationPipeline(new DbDataKit.Operations.OperationPipelineOptions { Audit = recorded });
        var operations = new IdentityOperations(state, "https://gateway.example.invalid:7820/identity/");
        var roles = OperationEndpoints.RoleNames(ServerRole.Admin);

        var person = await pipeline.InvokeAsync(operations.GroupList, new DbDataKit.Operations.OperationCaller("grace", roles, DbDataKit.Operations.OperationConnection.Web), null);
        Assert.Null(person.Error);
        Assert.Empty(recorded.Entries);

        var agent = await pipeline.InvokeAsync(operations.GroupList, new DbDataKit.Operations.OperationCaller("grace", roles, DbDataKit.Operations.OperationConnection.McpClient, "claude-desktop"), null);
        Assert.Null(agent.Error);
        Assert.Equal("group list", Assert.Single(recorded.Entries).Operation);
    }
}
