using System.ComponentModel;
using System.Text.Json.Nodes;
using DbDataKit.Cli;

namespace DbDataKit.Operations.Tests;

public sealed record FileWriteInput(
    [property: Description("The project.")] string Project,
    [property: Description("The file's path.")] string Path,
    [property: Description("The file's text.")] string Content);

public sealed record FileCopyInput(string FromProject, string ToProject, string Path);

public sealed record RunOutputSaveInput(string Runner, string Run, string Workspace, string Project);

public sealed record FileDone(string Path);

/// <summary>
/// The first version of permissions: an operation lists its needs, each a role on the server or on one object the input names; every need must hold, the caller's roles for a need being their roles
/// on the server and on that object, an administrator holding every role. Bo is a viewer on the server and an author in the project <c>sales</c>.
/// </summary>
public sealed class NeedsTests
{
    private static readonly OperationCaller Bo = OperationCaller.Of("bo", ["viewer"], OperationConnection.Web) with
    {
        Grants = [OperationGrant.Of("project", "sales", ["author", "viewer"])],
    };

    private readonly List<string> _written = [];

    private Operation<FileWriteInput, FileDone> FileWrite => new("file", "write", "Writes a file of a project", EffectClass.RepoFilesOnly, (_, input, _) =>
    {
        _written.Add($"{input.Project}/{input.Path}");
        return Task.FromResult(new FileDone(input.Path));
    })
    {
        Needs = [Need.On("project", (FileWriteInput i) => i.Project, role: "author")],
        TargetInput = ["path"],
    };

    private Operation<FileCopyInput, FileDone> FileCopy => new("file", "copy", "Copies a file from one project into another", EffectClass.RepoFilesOnly, (_, input, _) =>
    {
        _written.Add($"{input.ToProject}/{input.Path}");
        return Task.FromResult(new FileDone(input.Path));
    })
    {
        Needs =
        [
            Need.On("project", (FileCopyInput i) => i.FromProject, role: "viewer"),
            Need.On("project", (FileCopyInput i) => i.ToProject, role: "author"),
        ],
    };

    private static JsonObject Write(string project) => new() { ["project"] = project, ["path"] = "models/orders.sql", ["content"] = "select 1" };

    [Fact]
    public async Task A_viewer_on_the_server_and_author_in_sales_writes_in_sales_and_is_refused_in_orders_by_one_sentence()
    {
        var pipeline = new OperationPipeline();

        Assert.True((await pipeline.InvokeAsync(FileWrite, Bo, Write("sales"))).Ok);
        var refused = await pipeline.InvokeAsync(FileWrite, Bo, Write("orders"));

        Assert.Equal(OperationErrorKinds.Role, refused.Error!.Kind);
        Assert.Equal("'file write' needs 'author' on project 'orders', and bo holds viewer there. Nothing ran.", refused.Error.Message);
        Assert.Equal(["sales/models/orders.sql"], _written);
    }

    [Fact]
    public async Task The_console_reads_the_project_from_the_input_of_a_relayed_operation_as_the_server_does_and_refuses_with_the_same_sentence()
    {
        // the server lists its operation; the console reads the description back and runs it through its own pipeline, with the person's roles on that server and its projects
        var serverPipeline = new OperationPipeline();
        var sent = new List<JsonObject>();
        var (relayed, problem) = RelayedOperation.From(OperationDescriptions.Of(FileWrite), "workspace-1", async (caller, input, ct) =>
        {
            sent.Add(input);
            var answer = await serverPipeline.InvokeAsync(FileWrite, caller, input, cancellation: ct);
            return answer.Output ?? throw new OperationFailedException(answer.Error!.Message);
        });
        Assert.True(relayed is not null, problem);
        Assert.Equal([Need.On("project", "project", "author")], relayed.Needs);

        var console = new OperationPipeline();
        Assert.True((await console.InvokeAsync(relayed, Bo, Write("sales"))).Ok);
        var refused = await console.InvokeAsync(relayed, Bo, Write("orders"));

        Assert.Equal("'file write on workspace-1' needs 'author' on project 'orders', and bo holds viewer there. Nothing ran.", refused.Error!.Message);
        Assert.Equal((await serverPipeline.InvokeAsync(FileWrite, Bo, Write("orders"))).Error!.Message, refused.Error.Message.Replace(" on workspace-1'", "'", StringComparison.Ordinal));
        Assert.Single(sent);        // the refused call was never sent
    }

    [Fact]
    public async Task An_operation_of_two_needs_runs_only_when_both_hold_and_its_refusal_names_each_that_does_not()
    {
        var pipeline = new OperationPipeline();
        JsonObject Copy(string from, string to) => new() { ["from_project"] = from, ["to_project"] = to, ["path"] = "models/orders.sql" };

        Assert.True((await pipeline.InvokeAsync(FileCopy, Bo, Copy("orders", "sales"))).Ok);     // viewer is enough to read orders
        Assert.Equal("'file copy' needs 'author' on project 'orders', and bo holds viewer there. Nothing ran.",
            (await pipeline.InvokeAsync(FileCopy, Bo, Copy("sales", "orders"))).Error!.Message);
        var nobody = OperationCaller.Of("cy", [], OperationConnection.Web);
        Assert.Equal("'file copy' needs 'viewer' on project 'sales', and cy holds no role there; and 'author' on project 'orders', and cy holds no role there. Nothing ran.",
            (await pipeline.InvokeAsync(FileCopy, nobody, Copy("sales", "orders"))).Error!.Message);
        Assert.Equal(["sales/models/orders.sql"], _written);
    }

    [Fact]
    public async Task An_administrator_holds_every_role_on_their_scope()
    {
        var pipeline = new OperationPipeline();
        var admin = OperationCaller.Of("ada", ["admin", "operator", "viewer"], OperationConnection.Web);
        var adminOfSales = OperationCaller.Of("di", [], OperationConnection.Web) with { Grants = [OperationGrant.Of("project", "sales", ["admin"])] };

        Assert.True((await pipeline.InvokeAsync(FileWrite, admin, Write("orders"))).Ok);
        Assert.True((await pipeline.InvokeAsync(FileWrite, adminOfSales, Write("sales"))).Ok);
        Assert.Equal("'file write' needs 'author' on project 'orders', and di holds no role there. Nothing ran.", (await pipeline.InvokeAsync(FileWrite, adminOfSales, Write("orders"))).Error!.Message);
    }

    [Fact]
    public void The_property_a_lambda_names_is_the_name_the_input_schema_spells()
    {
        var need = Need.On("project", (FileCopyInput i) => i.ToProject, role: "author");

        Assert.Equal(("project", "to_project", "author"), (need.Kind, need.Input, need.Role));
        Assert.Contains("to_project", FileCopy.InputSchema["properties"]!.AsObject().Select(p => p.Key));
        Assert.Throws<ArgumentException>(() => Need.On("project", (FileCopyInput i) => i.ToProject.ToUpperInvariant(), role: "author"));
    }

    [Fact]
    public void The_catalog_refuses_a_need_that_names_a_property_the_input_lacks_or_was_written_over_another_type()
    {
        var unknown = new Operation<FileWriteInput, FileDone>("file", "touch", "Touches a file", EffectClass.RepoFilesOnly, (_, i, _) => Task.FromResult(new FileDone(i.Path)))
        {
            Needs = [Need.On("project", "workspace", "author")],
        };
        var other = new Operation<FileWriteInput, FileDone>("file", "stamp", "Stamps a file", EffectClass.RepoFilesOnly, (_, i, _) => Task.FromResult(new FileDone(i.Path)))
        {
            Needs = [Need.On("project", (FileCopyInput i) => i.ToProject, role: "author")],
        };

        Assert.Equal("The operation 'file touch' has the need 'author' on the project named by 'workspace', and its input has no text or number property 'workspace'.",
            Assert.Throws<ArgumentException>(() => new OperationCatalog([unknown])).Message);
        Assert.Contains("written over the type FileCopyInput; its input is FileWriteInput", Assert.Throws<ArgumentException>(() => new OperationCatalog([other])).Message);
        var none = new Operation<FileWriteInput, FileDone>("file", "none", "Nothing", EffectClass.OfflineOnly, (_, i, _) => Task.FromResult(new FileDone(i.Path))) { Needs = [] };
        Assert.Contains("names no role", Assert.Throws<ArgumentException>(() => new OperationCatalog([none])).Message);
    }

    [Fact]
    public async Task The_audit_records_the_first_object_as_the_target_and_the_others_in_its_details()
    {
        var audit = new OperationAuditLog();
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Audit = audit });

        await pipeline.InvokeAsync(FileCopy, Bo, new JsonObject { ["from_project"] = "orders", ["to_project"] = "sales", ["path"] = "models/orders.sql" });
        await pipeline.InvokeAsync(FileWrite, Bo, Write("sales"));
        await pipeline.InvokeAsync(FileWrite, Bo, Write("orders"));

        var (copy, write, refused) = (audit.Entries[0], audit.Entries[1], audit.Entries[2]);
        Assert.Equal("orders", copy.Target);
        Assert.Equal(["project 'sales'"], copy.Details);
        Assert.Equal([new OperationObject("project", "orders"), new OperationObject("project", "sales")], copy.Objects);
        // the value of the input that names what the call acts on goes in the details
        Assert.Equal(("ran", "sales"), (write.Outcome, write.Target));
        Assert.Equal(["path 'models/orders.sql'"], write.Details);
        // a refusal for the role still names the object the call was about, though its input was not read
        Assert.Equal((OperationErrorKinds.Role, "orders"), (refused.Outcome, refused.Target));
        Assert.Contains("author, viewer in project 'sales'", refused.Caller.Describe());
    }

    [Fact]
    public async Task A_need_of_an_operation_that_spans_servers_reads_the_roles_on_the_server_its_input_names()
    {
        var saved = new List<string>();
        var save = new Operation<RunOutputSaveInput, FileDone>("run-output", "save", "Saves a run's output into a project", EffectClass.RepoFilesOnly, (_, input, _) =>
        {
            saved.Add(input.Project);
            return Task.FromResult(new FileDone(input.Run));
        })
        {
            Needs =
            [
                Need.On("run", (RunOutputSaveInput i) => i.Run, role: "viewer", server: (RunOutputSaveInput i) => i.Runner),
                Need.On("project", (RunOutputSaveInput i) => i.Project, role: "author", server: (RunOutputSaveInput i) => i.Workspace),
            ],
        };
        _ = new OperationCatalog([save]);
        // viewer on the Runner east, author in sales on the Workspace; nothing on this console itself
        var eve = OperationCaller.Of("eve", [], OperationConnection.Web) with
        {
            Grants = [OperationGrant.Of("server", "runner-east", ["viewer"]), OperationGrant.Of("project", "sales", ["author"], server: "workspace-1")],
        };
        JsonObject Input(string project) => new() { ["runner"] = "runner-east", ["run"] = "r1", ["workspace"] = "workspace-1", ["project"] = project };

        Assert.True((await new OperationPipeline().InvokeAsync(save, eve, Input("sales"))).Ok);
        Assert.Equal("'run-output save' needs 'author' on project 'orders' on workspace-1, and eve holds no role there. Nothing ran.",
            (await new OperationPipeline().InvokeAsync(save, eve, Input("orders"))).Error!.Message);
        Assert.Equal(["sales"], saved);
    }
}
