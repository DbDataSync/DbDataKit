using DbDataKit.Operations;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace DbDataKit.Web.Tests;

/// <summary>
/// A server's record of a call the console relays: the call is the person's own, and when an outside agent made it, the details name the MCP client the console said it came through.
/// </summary>
public sealed class ServerOperationAuditTests
{
    private sealed class Entries : IAuditLog
    {
        public List<AuditEntry> All { get; } = [];

        public void Append(AuditEntry entry) => All.Add(entry);

        public IReadOnlyList<AuditEntry> Read(int limit = 100) => All;
    }

    private static AuditEntry Recorded(string? header, string? provider = null)
    {
        var context = new DefaultHttpContext();
        if (header is not null) context.Request.Headers[ServerOperations.ClientHeader] = header;
        if (provider is not null) context.Request.Headers[ServerOperations.ProviderHeader] = provider;
        var log = new Entries();
        new ServerOperationAudit(log, new HttpContextAccessor { HttpContext = context }).Record(
            new OperationAuditEntry(DateTimeOffset.UnixEpoch, "file write", OperationCaller.Of("user-7", ["author"], OperationConnection.Web), OperationAuditOutcomes.Ran, null, null, null)
            {
                Target = "sales",
            });
        return Assert.Single(log.All);
    }

    [Fact]
    public void An_agents_relayed_call_names_its_client_in_the_details()
    {
        var entry = Recorded(ServerOperations.ClientHeaderValue("claude-desktop"));
        Assert.Equal(("user-7", "file.write", "sales", "ok"), (entry.UserId, entry.Command, entry.Target, entry.Outcome));
        Assert.Equal("MCP client 'claude-desktop'", entry.Detail);
    }

    [Fact]
    public void A_persons_own_call_names_no_client()
    {
        Assert.Null(Recorded(null).Detail);
    }

    [Fact]
    public void A_client_name_with_spaces_and_letters_outside_ascii_reads_back_as_it_was()
    {
        Assert.Equal("MCP client 'Ana's Cursor – laptop'", Recorded(ServerOperations.ClientHeaderValue("Ana's Cursor – laptop")).Detail);
    }

    [Fact]
    public void A_name_that_cannot_be_read_is_recorded_as_unreadable_and_a_long_one_is_cut()
    {
        Assert.Equal("MCP client '(unreadable)'", Recorded(ServerOperations.ClientHeaderValue("line\nbreak")).Detail);
        Assert.Equal($"MCP client '{new string('c', ServerOperations.ClientNameLength)}'", Recorded(new string('c', 300)).Detail);
    }

    [Fact]
    public void A_call_the_built_in_agent_relays_names_the_model_provider_that_answered_its_turn()
    {
        Assert.Equal("built-in agent on 'claude-prod'", Recorded(null, ServerOperations.ProviderHeaderValue("claude-prod")).Detail);
        Assert.Equal("built-in agent on '(unreadable)'", Recorded(null, ServerOperations.ProviderHeaderValue("line\nbreak")).Detail);
    }
}
