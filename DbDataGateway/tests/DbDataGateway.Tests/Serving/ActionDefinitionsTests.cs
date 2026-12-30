using System.Text.Json;
using DbDataGateway.Server.Management;
using DbDataKit.Web;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Serving;
using DbDataKit.State;
using DbDataKit.Testing.State;

namespace DbDataGateway.Tests.Serving;

/// <summary>
/// Actions on the Gateway's shared publish routes: a version is staged, cannot become active until an administrator approves that exact version (<c>POST .../approve</c>), and becomes active once approved; a declarative
/// action is checked against the Store model the Gateway holds, and one with a field the model does not have is refused naming it.
/// </summary>
public sealed class ActionDefinitionsTests : IDisposable
{
    private TestStateDatabase? _database;

    private TestStateDatabase Database => _database ??= TestStateDatabase.Create();

    private readonly DirectoryInfo _config = Directory.CreateTempSubdirectory("gateway-config-");

    private DbDataKit.Config.Git.LocalConfigCopy Copy() => new(_config.FullName, [""]);

    public void Dispose()
    {
        try { _config.Delete(recursive: true); } catch (IOException) { }
        _database?.Dispose();
    }

    private sealed class ListAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];
        public void Append(AuditEntry entry) => Entries.Add(entry);
        public IReadOnlyList<AuditEntry> Read(int limit = 100) => Entries;
    }

    private static ManagementCaller Holding(ServerRole roles, string name)
    {
        var client = new TrustedTokenIssuer("console-1", "Console", [], ServerRole.Admin);
        var now = DateTimeOffset.UtcNow;
        return new ManagementCaller(new ValidatedToken(client, name, name, false, roles, new Dictionary<string, ServerRole>(), "token-" + name, now, now.AddMinutes(5)));
    }

    private const string Model = """
        schemaVersion: 2
        name: expenses
        storage: {connection: mdm}
        approval: {changes: none}
        entities:
          claim:
            key: [claim_id]
            attributes:
              claim_id: {type: INTEGER, required: true}
              owner:    {type: VARCHAR(100), required: true}
              status:   {type: VARCHAR(20), required: true, allowed: [Draft, Submitted]}
        """;

    private const string SubmitClaim = """
        action: 1
        name: submit-claim
        description: Moves your own expense claim from Draft to Submitted.
        parameters:
          - {name: claim_id, type: number, required: true}
        declarative:
          model: expenses
          entity: claim
          where: owner = caller.id
          state: status
          from_state: Draft
          to_state: Submitted
        """;

    private static string Body(string manifest) => JsonSerializer.Serialize(new { manifest });

    [Fact]
    public void An_action_is_staged_refused_unapproved_approved_by_an_administrator_and_made_active()
    {
        var database = Database.Open([DefinitionsModule.Module, PayloadStore.Module, DbDataKit.Web.Trust.TrustModule.Module], new StateScope(Group: "main"));
        ServingKinds.StoreOf(database).Publish("entity-model", "expenses", JsonSerializer.Serialize(new { model = Model, dataSource = "mdm" }), "ada", format: 2);
        var audit = new ListAudit();
        var api = new GatewayDefinitionsManagement(database, Copy(), audit);
        var root = ManagementCaller.Local("root");
        Assert.Equal(200, api.Handle("PUT", "/api/v1/settings/group", "{\"mode\":\"test\"}", root).Status);

        var published = api.Handle("PUT", "/api/v1/definitions/action/submit-claim", Body(SubmitClaim), root);
        Assert.Equal(200, published.Status);
        Assert.Equal(("stage", 1), ((string?)published.Body["mode"], (int?)published.Body["version"]));
        Assert.False((bool)api.Handle("GET", "/api/v1/definitions/action/submit-claim", null, root).Body["versions"]![0]!["approved"]!);

        var unapproved = api.Handle("POST", "/api/v1/definitions/action/submit-claim/activate", "{}", root);
        Assert.Equal(409, unapproved.Status);
        Assert.Contains("has not been approved by an administrator", (string)unapproved.Body["message"]!);

        Assert.Equal(400, api.Handle("POST", "/api/v1/definitions/action/submit-claim/approve", "{}", root).Status);
        Assert.Equal(404, api.Handle("POST", "/api/v1/definitions/action/submit-claim/approve", "{\"version\": 2}", root).Status);
        // an approval is an administrator's: a publisher is refused, and the refusal is in the audit
        var publisher = api.Handle("POST", "/api/v1/definitions/action/submit-claim/approve", "{\"version\": 1}", Holding(ServerRole.Publisher | ServerRole.Viewer, "pat"));
        Assert.Equal(403, publisher.Status);
        Assert.False((bool)api.Handle("GET", "/api/v1/definitions/action/submit-claim", null, root).Body["versions"]![0]!["approved"]!);
        var refusal = Assert.Single(audit.Entries, e => e.Command == "definition.approve");
        Assert.StartsWith("action/submit-claim", refusal.Target);
        Assert.Equal(("pat", "refused"), (refusal.UserName, refusal.Outcome));

        var approved = api.Handle("POST", "/api/v1/definitions/action/submit-claim/approve", "{\"version\": 1}", root);
        Assert.Equal(200, approved.Status);
        Assert.True((bool)approved.Body["approved"]!);
        var recorded = audit.Entries.Last(e => e.Command == "definition.approve");
        Assert.Equal(("ok", "action/submit-claim"), (recorded.Outcome, recorded.Target));
        Assert.True((bool)api.Handle("GET", "/api/v1/definitions/action/submit-claim", null, root).Body["versions"]![0]!["approved"]!);
        Assert.Equal(1, (int)api.Handle("POST", "/api/v1/definitions/action/submit-claim/activate", "{}", root).Body["active"]!);

        // a kind that is not trusted code has nothing to approve
        Assert.Equal(409, api.Handle("POST", "/api/v1/definitions/app-nav/menu/approve", "{\"version\": 1}", root).Status);

        var unknown = api.Handle("PUT", "/api/v1/definitions/action/submit-claim", Body(SubmitClaim.Replace("where: owner = caller.id", "where: author = caller.id")), root);
        Assert.Equal(400, unknown.Status);
        Assert.Contains("no attribute `author`", (string)unknown.Body["message"]!);
    }
}
