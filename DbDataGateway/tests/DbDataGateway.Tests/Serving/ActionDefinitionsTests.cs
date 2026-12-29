using System.Text.Json;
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
        var api = new DbDataGateway.Server.Management.GatewayDefinitionsManagement(database, Copy());
        var root = DbDataGateway.Server.Management.ManagementCaller.Local("root");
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
        var approved = api.Handle("POST", "/api/v1/definitions/action/submit-claim/approve", "{\"version\": 1}", root);
        Assert.Equal(200, approved.Status);
        Assert.True((bool)approved.Body["approved"]!);
        Assert.True((bool)api.Handle("GET", "/api/v1/definitions/action/submit-claim", null, root).Body["versions"]![0]!["approved"]!);
        Assert.Equal(1, (int)api.Handle("POST", "/api/v1/definitions/action/submit-claim/activate", "{}", root).Body["active"]!);

        // a kind that is not trusted code has nothing to approve
        Assert.Equal(409, api.Handle("POST", "/api/v1/definitions/app-nav/menu/approve", "{\"version\": 1}", root).Status);

        var unknown = api.Handle("PUT", "/api/v1/definitions/action/submit-claim", Body(SubmitClaim.Replace("where: owner = caller.id", "where: author = caller.id")), root);
        Assert.Equal(400, unknown.Status);
        Assert.Contains("no attribute `author`", (string)unknown.Body["message"]!);
    }
}
