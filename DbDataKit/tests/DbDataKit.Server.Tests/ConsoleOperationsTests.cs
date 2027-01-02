using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.Server;
using DbDataKit.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>A console built over a temporary directory, not started: what a test needs to read its operations and call them through its own pipeline.</summary>
public sealed class ConsoleOperationsHost : IAsyncDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ddk-console-ops-" + Guid.NewGuid().ToString("N")[..8]);

    public ConsoleOperationsHost()
    {
        var settings = new ConsoleSettings(_directory, new Uri("https://localhost:0"));
        App = TestConsole.Build(settings, ConsoleHost.Certificate(_directory), _ => { });
    }

    public WebApplication App { get; }

    public IReadOnlyList<Operation> Operations => ConsoleOperations.All(App.Services);

    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        TestFolders.Delete(_directory);
    }
}

/// <summary>An approver that says yes and counts what it was asked.</summary>
public sealed class YesApprover : IOperationApprover
{
    public List<OperationApprovalPrompt> Asked { get; } = [];

    public Task<ApprovalDecision> AskAsync(OperationApprovalPrompt prompt, CancellationToken cancellation)
    {
        Asked.Add(prompt);
        return Task.FromResult(new ApprovalDecision(true, null));
    }
}

/// <summary>
/// The console's operations: each passes the suite's audit of operations, each that acts on one thing names the input that says which, and an agent's call is recorded in the install's audit with that
/// value as its target and nothing else of the input.
/// </summary>
public sealed class ConsoleOperationsTests
{
    [Fact]
    public async Task Every_operation_of_the_console_passes_the_audit_of_operations()
    {
        await using var host = new ConsoleOperationsHost();
        Assert.Empty(OperationSurface.Audit("dbdatakit", host.Operations));
    }

    [Fact]
    public async Task The_join_tokens_that_keep_a_role_ceiling_are_marked_as_storing_roles_and_no_other_server_operation_is()
    {
        await using var host = new ConsoleOperationsHost();
        var servers = host.Operations.Where(o => o.Noun is "server" or "join-token").ToList();
        Assert.Equal(["join-token list", "join-token create"], OperationSurface.RoleStoring(servers));
    }

    [Fact]
    public async Task Every_operation_that_changes_something_names_the_input_that_says_what_it_acts_on()
    {
        await using var host = new ConsoleOperationsHost();
        // `outbound set`, `channels set`, `vault-audit set` and `backup-set set` replace one thing of the console's, so there is nothing to name; what each stored is in the commit of its file
        string[] whole = ["outbound set", "channels set", "vault-audit set", "backup-set set"];
        var unnamed = host.Operations.Where(o => o.Traits.Changes() && o.TargetInput.Count == 0 && !whole.Contains(o.Name)).Select(o => o.Name).ToList();
        Assert.Empty(unnamed);
    }

    [Fact]
    public async Task An_agents_change_to_a_user_is_recorded_with_the_users_id_as_its_target_and_nothing_else_of_the_input()
    {
        await using var host = new ConsoleOperationsHost();
        var services = host.App.Services;
        var users = services.GetRequiredService<IUserAccounts>();
        var admin = users.CreateUser("Ana", "ana@example.com", emailVerified: true);
        var bo = users.CreateUser("Bo", "bo@example.com", emailVerified: true);
        var update = host.Operations.Single(o => o.Name == "user update");
        var agent = OperationCaller.Of(admin.Id, ["admin", "approver", "author", "operator", "viewer"], OperationConnection.McpClient, "claude-desktop");
        var approver = new YesApprover();

        var result = await services.GetRequiredService<OperationPipeline>().InvokeAsync(update, agent, new JsonObject { ["id"] = bo.Id, ["email"] = "bo.new@example.com" }, approver);

        Assert.True(result.Ok, result.Error?.Message);
        Assert.Single(approver.Asked);                                    // a change waits for the person
        Assert.Equal("bo.new@example.com", users.Get(bo.Id)!.Email);
        var entry = services.GetRequiredService<AuditLog>().Read(new AuditQuery(Verb: "user.update")).Single().Entry;
        Assert.Equal((admin.Id, AuditEvent.Ok, "mcp_client", "claude-desktop", "user", bo.Id), (entry.ActorId, entry.Outcome, entry.ViaKind, entry.ViaId, entry.TargetKind, entry.TargetId));
        Assert.DoesNotContain("bo.new", entry.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_persons_user_list_is_not_recorded_and_their_agents_is()
    {
        await using var host = new ConsoleOperationsHost();
        var services = host.App.Services;
        var users = services.GetRequiredService<IUserAccounts>();
        var admin = users.CreateUser("Ana", "ana@example.com", emailVerified: true);
        var list = host.Operations.Single(o => o.Name == "user list");
        var pipeline = services.GetRequiredService<OperationPipeline>();

        Assert.True((await pipeline.InvokeAsync(list, OperationCaller.Of(admin.Id, ["admin", "viewer"], OperationConnection.Web), null)).Ok);
        Assert.Empty(services.GetRequiredService<AuditLog>().Read(new AuditQuery(VerbPrefix: "user.")));

        Assert.True((await pipeline.InvokeAsync(list, OperationCaller.Of(admin.Id, ["admin", "viewer"], OperationConnection.McpClient, "claude-desktop"), null)).Ok);
        var entry = services.GetRequiredService<AuditLog>().Read(new AuditQuery(VerbPrefix: "user.")).Single().Entry;
        Assert.Equal(("user.list", "mcp_client", (string?)null), (entry.Verb, entry.ViaKind, entry.TargetId));
    }

    [Fact]
    public async Task An_agents_second_change_to_people_in_one_session_waits_for_the_person_again()
    {
        await using var host = new ConsoleOperationsHost();
        var services = host.App.Services;
        // an invitation link names the server's address, which a call over the web carries
        services.GetRequiredService<IHttpContextAccessor>().HttpContext = new DefaultHttpContext { Request = { Scheme = "https", Host = new HostString("console.example") } };
        var users = services.GetRequiredService<IUserAccounts>();
        var admin = users.CreateUser("Ana", "ana@example.com", emailVerified: true);
        var bo = users.CreateUser("Bo", "bo@example.com", emailVerified: true);
        var pipeline = services.GetRequiredService<OperationPipeline>();
        var agent = OperationCaller.Of(admin.Id, ["admin", "approver", "author", "operator", "viewer"], OperationConnection.McpClient, "claude-desktop");
        var session = new OperationSession();
        var update = host.Operations.Single(o => o.Name == "user update");
        var invite = host.Operations.Single(o => o.Name == "invite create");

        var updates = new YesApprover();
        Assert.True((await pipeline.InvokeAsync(update, agent, new JsonObject { ["id"] = bo.Id, ["enabled"] = false }, updates, session)).Ok);
        Assert.True((await pipeline.InvokeAsync(update, agent, new JsonObject { ["id"] = bo.Id, ["enabled"] = true }, updates, session)).Ok);
        Assert.Equal(2, updates.Asked.Count);

        var invites = new YesApprover();
        Assert.True((await pipeline.InvokeAsync(invite, agent, new JsonObject { ["email"] = "cy@example.com" }, invites, session)).Ok);
        Assert.True((await pipeline.InvokeAsync(invite, agent, new JsonObject { ["email"] = "di@example.com" }, invites, session)).Ok);
        Assert.Equal(2, invites.Asked.Count);
        Assert.Contains(Traits.Outward, invites.Asked.Select(p => p.Traits & Traits.Outward));
    }

    [Fact]
    public void The_audits_verb_of_an_operation_is_its_noun_and_verb_in_the_audits_spelling()
    {
        Assert.Equal("user.credential_remove", ConsoleOperationAudit.VerbOf("user credential-remove"));
    }
}
