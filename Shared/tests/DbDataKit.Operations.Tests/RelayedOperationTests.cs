using System.Text.Json.Nodes;
using DbDataKit.Cli;

namespace DbDataKit.Operations.Tests;

/// <summary>
/// A server's operations as it lists them, and each read back as an operation another service offers: the same name with the server's, the same schemas, traits, role and inputs; a description this
/// version cannot read is refused naming it; the call goes through the offering service's pipeline before it is sent, and an output that does not fit the listed schema is a failure.
/// </summary>
public sealed class RelayedOperationTests
{
    private static readonly OperationCaller Ana = OperationCaller.Of("ana", ["viewer", "author"], OperationConnection.McpClient, "claude-desktop");

    private static (RelayedOperation Operation, List<JsonObject> Sent) Relayed(Operation operation, Func<JsonObject, JsonObject>? answer = null)
    {
        var sent = new List<JsonObject>();
        var (relayed, problem) = RelayedOperation.From(OperationDescriptions.Of(operation), "runner-east", (_, input, _) =>
        {
            sent.Add(input);
            return Task.FromResult(answer?.Invoke(input) ?? new JsonObject());
        });
        Assert.Null(problem);
        return (relayed!, sent);
    }

    [Fact]
    public void A_listed_operation_reads_back_with_its_schemas_traits_role_and_inputs_and_the_servers_name()
    {
        var notes = new Notes();
        var listing = OperationDescriptions.Listing(notes.Offered);

        var read = listing["operations"]!.AsArray().Select(d => RelayedOperation.From(d!.AsObject(), "runner-east", (_, _, _) => Task.FromResult(new JsonObject())).Operation!).ToList();

        Assert.Equal(["note_add_on_runner_east", "note_list_on_runner_east", "note_remove_on_runner_east", "note_search_on_runner_east"], read.Select(o => o.ToolName));
        foreach (var (own, relayed) in notes.Offered.Zip(read))
        {
            Assert.Equal($"{own.Name} on runner-east", relayed.Name);
            Assert.Equal((own.Summary, own.Effect, own.Traits, own.ChannelInput, own.AsksEveryTime), (relayed.Summary, relayed.Effect, relayed.Traits, relayed.ChannelInput, relayed.AsksEveryTime));
            Assert.Equal(own.Needs.Select(n => n.ToString()), relayed.Needs.Select(n => n.ToString()));
            Assert.Equal(own.TargetInput, relayed.TargetInput);
            Assert.Equal(own.InputSchema.ToJsonString(), relayed.InputSchema.ToJsonString());
            Assert.Equal(own.OutputSchema.ToJsonString(), relayed.OutputSchema.ToJsonString());
        }
        Assert.Equal("repo-files-only", (string)OperationDescriptions.Of(notes.Add)["effect"]!);
    }

    [Fact]
    public void A_listed_operation_keeps_its_targets_in_order_and_whether_it_asks_every_time()
    {
        var invite = new Operation<NoteSearchInput, Removed>("note", "share", "Shares a note", EffectClass.RepoFilesOnly, (_, _, _) => Task.FromResult(new Removed("n1")))
        {
            TargetInput = ["prefix"],
            DetailInput = ["channel"],
            AsksEveryTime = true,
        };
        var description = OperationDescriptions.Of(invite);
        Assert.Equal(("""["prefix"]""", """["channel"]"""), (description["target_input"]!.ToJsonString(), description["detail_input"]!.ToJsonString()));

        var relayed = RelayedOperation.From(description, "runner-east", (_, _, _) => Task.FromResult(new JsonObject())).Operation!;

        Assert.Equal(["prefix"], relayed.TargetInput);
        Assert.Equal(["channel"], relayed.DetailInput);
        Assert.True(relayed.AsksEveryTime);
        description["detail_input"] = "channel";
        Assert.Contains("gives its detail input as other than a list of names", RelayedOperation.From(description, "runner-east", (_, _, _) => Task.FromResult(new JsonObject())).Problem);
        description["target_input"] = "prefix";
        Assert.Contains("gives its target input as other than a list of names", RelayedOperation.From(description, "runner-east", (_, _, _) => Task.FromResult(new JsonObject())).Problem);
    }

    [Theory]
    [InlineData("traits", """["reads-definitions","teleports"]""", "has the trait 'teleports', which this console does not know")]
    [InlineData("effect", "\"rewrites-history\"", "has the effect class 'rewrites-history', which this console does not know")]
    [InlineData("traits", """["reads-definitions"]""", "leave out what its effect class implies")]
    [InlineData("needs", "null", "is described without its noun, verb, summary or needs")]
    [InlineData("needs", """[{"role":"author","kind":"project"}]""", "lists a need on an object without both its kind and its input")]
    [InlineData("needs", """[{"role":"author","kind":"project","input":"workspace"}]""", "its input has no text or number property 'workspace'")]
    [InlineData("input_schema", "null", "is described without its input or output schema")]
    public void A_description_this_version_cannot_read_is_refused_naming_the_operation_and_the_server(string part, string value, string expected)
    {
        var description = OperationDescriptions.Of(new Notes().Add);
        description[part] = JsonNode.Parse(value);

        var (operation, problem) = RelayedOperation.From(description, "runner-east", (_, _, _) => Task.FromResult(new JsonObject()));

        Assert.Null(operation);
        Assert.Contains("note add", problem);
        Assert.Contains(expected, problem);
    }

    [Theory]
    [InlineData("runner-east", "runner-east")]
    [InlineData("Runner East", "runner-east")]
    [InlineData("  Build #2 (eu) ", "build-2-eu")]
    [InlineData("9f3c-11", "server-9f3c-11")]
    [InlineData("???", "server")]
    public void A_servers_name_becomes_lower_case_words(string name, string expected) => Assert.Equal(expected, RelayedOperation.ServerName(name));

    [Fact]
    public async Task A_call_goes_through_the_offering_services_pipeline_before_it_is_sent()
    {
        var notes = new Notes();
        var (add, sent) = Relayed(notes.Add, input => new JsonObject
        {
            ["id"] = "n1", ["title"] = (string)input["title"]!, ["priority"] = 0, ["tags"] = new JsonArray(), ["pinned"] = false, ["added_by"] = "ana",
        });
        var pipeline = new OperationPipeline();

        // the step asks the person first; a no sends nothing
        var denied = await pipeline.InvokeAsync(add, Ana, new JsonObject { ["title"] = "Q3" }, new RecordingApprover(false));
        Assert.Equal(OperationErrorKinds.NotApproved, denied.Error!.Kind);
        Assert.Empty(sent);

        // an input that does not fit the listed schema is refused here
        var wrong = await pipeline.InvokeAsync(add, Ana, new JsonObject { ["title"] = "Q3", ["colour"] = "red" }, new RecordingApprover(true));
        Assert.Equal(OperationErrorKinds.Input, wrong.Error!.Kind);
        Assert.Empty(sent);

        var approver = new RecordingApprover(true);
        var ran = await pipeline.InvokeAsync(add, Ana, new JsonObject { ["title"] = "Q3" }, approver);
        Assert.True(ran.Ok, ran.Error?.Message);
        Assert.Equal("""{"title":"Q3"}""", Assert.Single(sent).ToJsonString());
        Assert.Equal("Q3", (string)ran.Output!["title"]!);
        Assert.StartsWith("note add on runner-east {\"title\":\"Q3\"}", Assert.Single(approver.Asked).Preview);
    }

    [Fact]
    public async Task An_output_that_does_not_fit_the_listed_schema_is_a_failure()
    {
        var (list, _) = Relayed(new Notes().List, _ => new JsonObject { ["notes"] = new JsonArray(), ["secret"] = "x" });

        var result = await new OperationPipeline().InvokeAsync(list, Ana, new JsonObject());

        Assert.Equal(OperationErrorKinds.Failed, result.Error!.Kind);
        Assert.StartsWith("runner-east answered 'note list' with an output that does not fit the schema it listed", result.Error.Message);
    }

    [Fact]
    public void The_catalog_refuses_a_server_named_in_other_than_lower_case_words()
    {
        var (add, _) = Relayed(new Notes().Add);

        Assert.Equal("The operation 'note add on Runner East' names its server in other than lower-case letters, digits and hyphens.", OperationCatalog.Problem(new Notes().Add.WithServer("Runner East")));
        Assert.Null(OperationCatalog.Problem(add));
    }
}

internal static class OperationServer
{
    public static Operation<TInput, TOutput> WithServer<TInput, TOutput>(this Operation<TInput, TOutput> operation, string server) where TOutput : class =>
        new(operation.Noun, operation.Verb, operation.Summary, operation.Effect, (Func<OperationCaller, TInput, CancellationToken, Task<TOutput>>)operation.Handler) { Server = server };
}
