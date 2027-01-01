using DbDataKit.Scripting.Abstractions;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Config.Yaml;
using DbDataKit.Operations;

namespace DbDataKit.Actions.Tests;

/// <summary>The <c>action/1</c> reader, the check of a declarative action against its Store model, and the command spec an action is offered as.</summary>
public sealed class ActionDefinitionTests
{
    private static ActionDefinition Load(string text, string file = "actions/a.yaml")
    {
        var loaded = ActionDefinitionLoader.Load(text, file);
        Assert.True(loaded.Ok, string.Join("\n", loaded.Diagnostics));
        return loaded.Definition!;
    }

    private static IReadOnlyList<ConfigDiagnostic> Errors(string text) =>
        [.. ActionDefinitionLoader.Load(text, "actions/a.yaml").Diagnostics.Where(d => d.Severity == ConfigSeverity.Error)];

    private static DbDataKit.DataModel.DataModel Expenses() => DbDataKit.DataModel.DataModelLoader.Load(ActionFiles.ExpensesModel, "expenses.yaml").Model!;

    [Fact]
    public void A_declarative_and_a_code_action_are_read_with_their_parameters_and_body()
    {
        var submit = Load(ActionFiles.SubmitClaim);
        Assert.Equal("submit-claim", submit.Name);
        Assert.Null(submit.Code);
        Assert.Equal(("expenses", "claim", "status", "Submitted"), (submit.Declarative!.Model.Value, submit.Declarative.Entity.Value, submit.Declarative.State!.Value, submit.Declarative.ToState!.Value));
        Assert.Equal(["Draft"], submit.Declarative.FromStates.Select(s => s.Value));
        Assert.Equal(("owner", "=", "caller.id"), (submit.Declarative.Where[0].Attribute.Value, submit.Declarative.Where[0].Operator, submit.Declarative.Where[0].Value));
        Assert.Equal(EffectClass.TargetDataWrites, submit.Effect);
        Assert.Equal(OperationRoles.Viewer, submit.CallerRole);

        var lookup = Load(ActionFiles.LookupOrder);
        Assert.Equal((ScriptLanguage.Sql, EffectClass.TargetReadOnly, "orders"), (lookup.Code!.Language, lookup.Code.Effect, lookup.Code.Connection!.Value));
        Assert.Equal("actions/lookup-order.sql", lookup.CodeFile);
        Assert.Equal(OperationRoles.Viewer, lookup.CallerRole);
        Assert.Equal(ParameterType.Text, lookup.Output!.Single().Type);
    }

    [Fact]
    public void A_file_is_refused_naming_an_unknown_key_a_newer_format_the_elevated_trait_and_a_sql_action_without_its_connection()
    {
        var unknown = Errors(ActionFiles.SubmitClaim.Replace("  to_state: Submitted", "  to_state: Submitted\n  grants: [claim]"));
        Assert.Contains(unknown, d => d.Code == SharedCodes.UnknownKey && d.Message.Contains("`grants`") && d.Line == 17);

        var newer = Errors(ActionFiles.LookupOrder.Replace("action: 1", "action: 2"));
        Assert.Contains(newer, d => d.Code == ActionDefinitionLoader.FormatNumber && d.Message.Contains("format 2") && d.Message.Contains("actions/a.yaml"));

        var elevated = Errors(ActionFiles.LookupOrder.Replace("  connection: orders", "  connection: orders\n  traits: [elevated]"));
        Assert.Contains(elevated, d => d.Message.Contains("`elevated` is not a trait an action can declare"));

        var noConnection = Errors(ActionFiles.LookupOrder.Replace("  connection: orders\n", "").Replace("  connection: orders", ""));
        Assert.Contains(noConnection, d => d.Message.Contains("names the connection slot"));

        var both = Errors(ActionFiles.LookupOrder + "\ndeclarative: {model: expenses, entity: claim, fields: [status]}\n");
        Assert.Contains(both, d => d.Message.Contains("one body"));

        var noParameter = Errors(ActionFiles.DecideClaim.Replace("  - {name: comment, type: text}\n", ""));
        Assert.Contains(noParameter, d => d.Message.Contains("`comment` has no parameter of the same name"));

        var badWhere = Errors(ActionFiles.SubmitClaim.Replace("owner = caller.id", "owner like caller.id"));
        Assert.Contains(badWhere, d => d.Message.Contains("`owner like caller.id` is not a comparison"));
    }

    [Fact]
    public void A_declarative_action_is_checked_against_its_model_naming_an_unknown_field_or_state()
    {
        Assert.Empty(DeclarativeCheck.Check(Load(ActionFiles.SubmitClaim), Expenses(), "actions/submit-claim.yaml"));
        Assert.Empty(DeclarativeCheck.Check(Load(ActionFiles.DecideClaim), Expenses(), "actions/decide-claim.yaml"));

        var field = DeclarativeCheck.Check(Load(ActionFiles.DecideClaim.Replace("fields: [status, comment]", "fields: [status, coment]").Replace("{name: comment,", "{name: coment,")), Expenses(), "actions/decide-claim.yaml").Single();
        Assert.Equal((DeclarativeCheck.UnknownField, "actions/decide-claim.yaml", 13), (field.Code, field.Path, field.Line));
        Assert.Contains("no attribute `coment`", field.Message);
        Assert.Contains("Did you mean `comment`?", field.Message);

        var state = DeclarativeCheck.Check(Load(ActionFiles.SubmitClaim.Replace("to_state: Submitted", "to_state: Sent")), Expenses(), "actions/submit-claim.yaml").Single();
        Assert.Equal((DeclarativeCheck.UnknownState, 16), (state.Code, state.Line));
        Assert.Contains("`Sent` is not a state of `claim`", state.Message);
        Assert.Contains("Draft, Submitted, Approved, Rejected", state.Message);

        var where = DeclarativeCheck.Check(Load(ActionFiles.SubmitClaim.Replace("owner = caller.id", "owner = caller.id and region = caller.region")), Expenses(), "a.yaml").Single();
        Assert.Contains("no attribute `region` (named in `where`)", where.Message);

        var entity = DeclarativeCheck.Check(Load(ActionFiles.SubmitClaim.Replace("entity: claim", "entity: claims")), Expenses(), "a.yaml").Single();
        Assert.Contains("has no entity `claims`", entity.Message);
    }

    [Fact]
    public void An_action_is_offered_as_a_command_spec_an_operation_reads_back_as_a_tool()
    {
        var description = ActionCommand.Describe(Load(ActionFiles.DecideClaim));
        var (operation, problem) = RelayedOperation.From(description, "gateway", (_, _, _) => Task.FromResult(new JsonObject()));
        Assert.Null(problem);
        Assert.Equal(("action decide-claim on gateway", "action_decide_claim_on_gateway"), (operation!.Name, operation.ToolName));
        Assert.Equal(EffectClass.TargetDataWrites, operation.Effect);
        Assert.Equal(["reads-data", "writes-data"], operation.Traits.Names());
        Assert.Equal(OperationRoles.Viewer, operation.Needs.Single().Role);
        Assert.Equal(["claim_id"], operation.TargetInput);

        var tool = OperationMcp.Describe(operation);
        Assert.Equal("Approves or rejects a submitted claim of your team, with a comment. [Target writes (data only)]".Replace(" [", ", on the server gateway ["), (string?)tool["description"]);
        Assert.False((bool)tool["annotations"]!["readOnlyHint"]!);

        // the input is checked against the parameters: a choice outside the dropdown and a field the action does not take are refused
        Assert.Empty(operation.CheckInput(JsonNode.Parse("""{"claim_id": 7, "status": "Approved", "comment": "fine"}""")));
        Assert.NotEmpty(operation.CheckInput(JsonNode.Parse("""{"claim_id": 7, "status": "Paid"}""")));
        Assert.NotEmpty(operation.CheckInput(JsonNode.Parse("""{"claim_id": 7, "status": "Approved", "amount": 1}""")));
        Assert.NotEmpty(operation.CheckInput(JsonNode.Parse("""{"status": "Approved"}""")));

        // the output a declarative action gives back is its key and what it wrote, closed
        Assert.Empty(operation.CheckOutput(JsonNode.Parse("""{"claim_id": 7, "status": "Approved", "comment": "fine"}""")!.AsObject()));
        Assert.NotEmpty(operation.CheckOutput(JsonNode.Parse("""{"claim_id": 7, "amount": 12.5}""")!.AsObject()));

        var submit = OperationMcp.Describe(RelayedOperation.From(ActionCommand.Describe(Load(ActionFiles.SubmitClaim)), "gateway", (_, _, _) => Task.FromResult(new JsonObject())).Operation!);
        Assert.Equal(["claim_id", "status"], submit["outputSchema"]!["properties"]!.AsObject().Select(p => p.Key));

        var lookup = RelayedOperation.From(ActionCommand.Describe(Load(ActionFiles.LookupOrder)), "gateway", (_, _, _) => Task.FromResult(new JsonObject())).Operation!;
        Assert.Equal(["reads-definitions", "reads-data"], lookup.Traits.Names());
        Assert.True((bool)OperationMcp.Describe(lookup)["annotations"]!["readOnlyHint"]!);
    }

    [Fact]
    public void The_schema_has_the_keys_the_reader_reads()
    {
        using var schema = JsonDocument.Parse(ActionDefinitionLoader.Schema());
        var properties = schema.RootElement.GetProperty("properties");
        Assert.Equal(ActionDefinitionLoader.Keys.Order(StringComparer.Ordinal), properties.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(ActionDefinitionLoader.CodeKeys.Order(StringComparer.Ordinal), properties.GetProperty("code").GetProperty("properties").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(ActionDefinitionLoader.DeclarativeKeys.Order(StringComparer.Ordinal), properties.GetProperty("declarative").GetProperty("properties").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        var language = properties.GetProperty("code").GetProperty("properties").GetProperty("language");
        Assert.Equal(ActionDefinitionLoader.LanguageNames, language.GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        var value = schema.RootElement.GetProperty("$defs").GetProperty("value");
        Assert.Equal(ActionDefinitionLoader.ValueKeys.Order(StringComparer.Ordinal), value.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(ActionDefinitionLoader.TypeNames, value.GetProperty("properties").GetProperty("type").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));

        // the files of the tests fit the schema the Workspace's form is drawn from
        var validator = Json.Schema.JsonSchema.FromText(ActionDefinitionLoader.Schema());
        foreach (var text in new[] { ActionFiles.SubmitClaim, ActionFiles.DecideClaim, ActionFiles.LookupOrder })
        {
            var node = JsonNode.Parse(JsonSerializer.Serialize(new YamlDotNet.Serialization.DeserializerBuilder().WithAttemptingUnquotedStringTypeDeserialization().Build().Deserialize<object>(text)));
            Assert.True(validator.Evaluate(node).IsValid, text);
        }
    }
}
