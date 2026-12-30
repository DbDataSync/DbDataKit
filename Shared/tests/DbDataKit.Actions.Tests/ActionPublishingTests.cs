using System.Text;
using DbDataKit.State;
using DbDataKit.Testing.State;

namespace DbDataKit.Actions.Tests;

/// <summary>
/// The published kind <c>action</c>: a version is staged, refused when it asks to serve at once, cannot become active until an administrator approved that exact version, and becomes active once approved; a declarative
/// action with a field or a state its Store model does not have is refused naming it. Run on the state database of every engine (SQLite, and SQL Server and PostgreSQL when their variables name a server).
/// </summary>
public sealed class ActionPublishingTests : IDisposable
{
    private readonly TestStateDatabases _engines = new();

    public void Dispose() => _engines.Dispose();

    private sealed record Setup(DefinitionPublisher Publisher, PayloadStore Payloads);

    private Setup Open(string engine, Func<string, string?>? models = null)
    {
        var database = _engines.Create(engine).Open([DefinitionsModule.Module, PayloadStore.Module], new StateScope(Group: "main"));
        var payloads = new PayloadStore(database);
        var kinds = ActionDefinitions.Register(new DefinitionKinds(), models ?? (name => name == "expenses" ? ActionFiles.ExpensesModel : null));
        return new Setup(new DefinitionPublisher(database, kinds, payloads, "serving"), payloads);
    }

    private static PublishRequest Request(string name, string text, PublishMode? mode = null, ArtifactRef[]? files = null) =>
        new(ActionDefinitions.Kind, name, text, "ada", "prod", mode, null, Artifacts: files);

    [Fact]
    public void The_kind_is_trusted_code_staged_by_default_on_a_serving_target()
    {
        var kind = ActionDefinitions.Register(new DefinitionKinds(), _ => null).Require("action");
        Assert.True(kind.RequiresApproval);
        Assert.Equal(PublishMode.Stage, kind.DefaultMode);
        Assert.Equal(["serving"], kind.TargetTypes);
        Assert.Equal(1, kind.FormatOf!(ActionFiles.LookupOrder));
    }

    [Theory]
    [MemberData(nameof(TestEngines.Servers), MemberType = typeof(TestEngines))]
    public void An_action_is_published_refused_unapproved_approved_and_made_active(string engine)
    {
        var s = Open(engine);
        var body = new PublishArtifacts(s.Payloads, s.Publisher, "ada").Add("lookup-order.sql", Encoding.UTF8.GetBytes("SELECT status FROM sales.orders WHERE order_id = @order_id\n"), "application/sql");

        var serve = Assert.Throws<PublishRefusedException>(() => s.Publisher.Publish(Request("lookup-order", ActionFiles.LookupOrder, PublishMode.Serve, [body])));
        Assert.Contains("trusted code", serve.Message);

        var staged = s.Publisher.Publish(Request("lookup-order", ActionFiles.LookupOrder, files: [body]));
        Assert.Equal(PublishMode.Stage, staged.Mode);
        Assert.Equal(1, staged.Version.Version);

        var unapproved = Assert.Throws<PublishRefusedException>(() => s.Publisher.Activate("action", "lookup-order", "ada", "prod"));
        Assert.Contains("has not been approved by an administrator", unapproved.Message);
        Assert.False(s.Publisher.IsApproved("action", "lookup-order", 1));

        s.Publisher.Approve("action", "lookup-order", 1, "root");
        Assert.True(s.Publisher.IsApproved("action", "lookup-order", 1));
        Assert.Equal(1, s.Publisher.Activate("action", "lookup-order", "ada", "prod").Version);

        // a new version needs an approval of its own: the approval was of version 1 only
        s.Publisher.Publish(Request("lookup-order", ActionFiles.LookupOrder.Replace("Gives the status", "Gives the current status"), files: [body]));
        Assert.Throws<PublishRefusedException>(() => s.Publisher.Activate("action", "lookup-order", "ada", "prod"));
    }

    [Theory]
    [MemberData(nameof(TestEngines.Servers), MemberType = typeof(TestEngines))]
    public void A_declarative_action_with_an_unknown_field_or_state_is_refused_naming_it(string engine)
    {
        var s = Open(engine);
        Assert.Equal(1, s.Publisher.Publish(Request("submit-claim", ActionFiles.SubmitClaim)).Version.Version);

        var field = Assert.Throws<PublishRefusedException>(() => s.Publisher.Publish(Request("decide-claim", ActionFiles.DecideClaim.Replace("fields: [status, comment]", "fields: [status, note]").Replace("{name: comment,", "{name: note,"))));
        Assert.Contains("no attribute `note`", field.Message);
        Assert.Contains("actions/decide-claim.yaml:13", field.Message);

        var state = Assert.Throws<PublishRefusedException>(() => s.Publisher.Publish(Request("submit-claim", ActionFiles.SubmitClaim.Replace("from_state: Draft", "from_state: Open"))));
        Assert.Contains("`Open` is not a state of `claim`", state.Message);

        var noModel = Assert.Throws<PublishRefusedException>(() => s.Publisher.Publish(Request("submit-claim", ActionFiles.SubmitClaim.Replace("model: expenses", "model: travel"))));
        Assert.Contains("the Store model `travel`, which this server does not hold", noModel.Message);
    }

    [Fact]
    public void The_validator_refuses_a_missing_body_a_stray_file_and_another_name()
    {
        string? Check(string name, string text, params ArtifactRef[] files) =>
            ActionDefinitions.Validate(new DefinitionCandidate("action", name, text, files, [], 1), _ => ActionFiles.ExpensesModel);
        var body = new ArtifactRef("lookup-order.sql", new string('a', 64), 10, "application/sql");

        Assert.Null(Check("lookup-order", ActionFiles.LookupOrder, body));
        Assert.Contains("`lookup-order.sql` is not among the files", Check("lookup-order", ActionFiles.LookupOrder)!);
        Assert.Contains("published as `other`", Check("other", ActionFiles.LookupOrder, body)!);
        Assert.Contains("A declarative action has no files", Check("submit-claim", ActionFiles.SubmitClaim, body)!);
        Assert.Contains("`notes.txt` is not part of the action", Check("lookup-order", ActionFiles.LookupOrder, body, body with { Path = "notes.txt" })!);
    }
}
