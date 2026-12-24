using DbDataKit.Connectors.Hosted;
using DbDataKit.Testing.State;
using DbDataKit.Connections.Api.Http;
using DbDataKit.Jobs;
using DbDataKit.State;

namespace DbDataKit.Runner.Connectors.Tests;

/// <summary>The <c>connections:</c> section of the Runner's <c>server.yaml</c>: read strictly, and what each value changes.</summary>
public sealed class HostedConnectionSettingsTests : IDisposable
{
    private readonly TestStateDatabases states = new();
    private readonly string _root = Directory.CreateTempSubdirectory("dbdatakit-hosted-settings-").FullName;

    public void Dispose()
    {
        states.Dispose();
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp */ }
    }

    private string File(string text)
    {
        var path = Path.Combine(_root, "server.yaml");
        System.IO.File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void A_file_without_the_section_audits_every_call_and_allows_16_connections_and_64_files_or_results()
    {
        Assert.Equal(HostedConnectionSettings.Default, HostedConnectionSettings.Load(Path.Combine(_root, "absent.yaml")));
        var settings = HostedConnectionSettings.Load(File("listen: https://0.0.0.0:7840\n"));
        Assert.Equal(HostedAuditLevel.All, settings.Audit);
        Assert.Equal(16, settings.Limits.Connections);
        Assert.Equal(64, settings.Limits.Data);
    }

    [Fact]
    public void The_section_sets_the_audit_and_the_limits_and_a_key_left_out_keeps_its_default()
    {
        var settings = HostedConnectionSettings.Load(File("connections:\n  audit: refusals\n  max_connections: 4\n  max_data_handles: 200\n"));
        Assert.Equal(HostedAuditLevel.OpensAndRefusals, settings.Audit);
        Assert.Equal(4, settings.Limits.Connections);
        Assert.Equal(200, settings.Limits.Data);

        settings = HostedConnectionSettings.Load(File("connections: { audit: all }\n"));
        Assert.Equal(HostedConnectionSettings.Default, settings);
    }

    [Fact]
    public void An_open_http_connection_is_refused_unless_an_administrator_sets_allow_any_host()
    {
        Assert.False(HostedConnectionSettings.Default.AllowAnyHost);
        Assert.False(HostedConnectionSettings.Load(File("connections:\n  audit: all\n")).AllowAnyHost);
        Assert.True(HostedConnectionSettings.Load(File("connections:\n  allow_any_host: true\n")).AllowAnyHost);
        Assert.Contains("connections.allow_any_host: true", HostedConnectionSettings.AllowAnyHostSetting, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("connections:\n  audit: everything\n", "connections.audit", 2)]
    [InlineData("connections:\n  audit: \"all\"\n", "connections.audit", 2)]
    [InlineData("connections:\n  max_connections: 0\n", "connections.max_connections", 2)]
    [InlineData("connections:\n  audit: all\n  max_data_handles: 5000\n", "connections.max_data_handles", 3)]
    [InlineData("connections:\n  max_data_handles: many\n", "connections.max_data_handles", 2)]
    [InlineData("connections:\n  max_handles: 8\n", "connections.max_handles", 2)]
    [InlineData("connections:\n  allow_any_host: yes\n", "connections.allow_any_host", 2)]
    [InlineData("listen: x\nconnections: all\n", "`connections`", 2)]
    public void A_value_the_section_does_not_take_stops_naming_the_file_the_key_and_the_line(string text, string key, int line)
    {
        var path = File(text);
        var refused = Assert.Throws<HostedConnectionSettingsException>(() => HostedConnectionSettings.Load(path));
        Assert.Contains(path, refused.Message);
        Assert.Contains(key, refused.Message);
        Assert.Contains($"line {line}", refused.Message);
    }

    [Fact]
    public void At_refusals_the_audit_keeps_the_opening_every_refusal_and_every_failure_and_leaves_the_calls_that_succeed_to_the_trace()
    {
        var state = states.Open("state.db", [AuditModule.Module], StateScope.Standalone);
        var log = new AuditLog(state, "runner");
        var binding = new HostedBinding(Guid.NewGuid(), new TaskRef("orders", "prod", "pull"), "supplier", "supplier_api", HttpApi.Id, "http", ReadOnly: false);
        HostedCall Call(string operation, HostedCallOutcome outcome, string? code = null) =>
            new(DateTimeOffset.UtcNow, binding, operation, "GET orders", outcome, code, 200, 10, null, TimeSpan.FromMilliseconds(5));

        var calls = new[]
        {
            Call("open", HostedCallOutcome.Succeeded),
            Call("http.page", HostedCallOutcome.Succeeded),
            Call("http.page", HostedCallOutcome.Succeeded),
            Call("http.send", HostedCallOutcome.Refused, "binding-read-only"),
            Call("http.send", HostedCallOutcome.Failed, "timeout"),
        };
        var refusals = new StateHostedCallAudit(log, HostedAuditLevel.OpensAndRefusals);
        foreach (var call in calls) refusals.Record(call);
        var kept = log.Read(new AuditQuery(VerbPrefix: StateHostedCallAudit.VerbPrefix, Limit: 20));
        Assert.Equal(["connection.http.send", "connection.http.send", "connection.open"], kept.Select(r => r.Entry.Verb).Order().ToArray());

        var all = new StateHostedCallAudit(log, HostedAuditLevel.All);
        foreach (var call in calls) all.Record(call);
        Assert.Equal(3 + calls.Length, log.Read(new AuditQuery(VerbPrefix: StateHostedCallAudit.VerbPrefix, Limit: 20)).Count);
    }
}
