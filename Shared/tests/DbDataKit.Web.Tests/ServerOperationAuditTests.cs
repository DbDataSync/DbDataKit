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

    private static AuditEntry Recorded(string? header, IReadOnlyList<string>? details = null)
    {
        var context = new DefaultHttpContext();
        if (header is not null) context.Request.Headers[ServerOperations.ClientHeader] = header;
        var log = new Entries();
        new ServerOperationAudit(log, new HttpContextAccessor { HttpContext = context }).Record(
            new OperationAuditEntry(DateTimeOffset.UnixEpoch, "file write", OperationCaller.Of("user-7", ["author"], OperationConnection.Web), OperationAuditOutcomes.Ran, null, null, null)
            {
                Target = "sales",
                Details = details ?? [],
            });
        return Assert.Single(log.All);
    }

    [Fact]
    public void An_agents_relayed_call_names_its_client_after_the_rest_of_the_details()
    {
        var entry = Recorded(ServerOperations.ClientHeaderValue("claude-desktop"), ["path 'models/orders.sql'"]);
        Assert.Equal(("user-7", "file.write", "sales", "ok"), (entry.UserId, entry.Command, entry.Target, entry.Outcome));
        Assert.Equal("path 'models/orders.sql'; MCP client 'claude-desktop'", entry.Detail);
    }

    [Fact]
    public void A_persons_own_call_names_no_client()
    {
        Assert.Null(Recorded(null).Detail);
        Assert.Equal("path 'models/orders.sql'", Recorded(null, ["path 'models/orders.sql'"]).Detail);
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
}
