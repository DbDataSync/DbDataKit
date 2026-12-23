using System.Diagnostics;
using DbDataKit.Outbound;
using DbDataKit.Telemetry;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;

namespace DbDataKit.Hosting.Tests;

/// <summary>
/// A host with an outbound gate: the telemetry endpoint is on the service's list without being listed, and the exporter's connections go through the gate, so a redirect from the collector to an address that
/// is not listed is refused and audited as <c>telemetry.export</c>.
/// </summary>
public sealed class OutboundHostTests
{
    private sealed class Audit : IOutboundAudit
    {
        public List<OutboundRefusal> Entries { get; } = [];
        public void Refused(OutboundRefusal refusal) { lock (Entries) Entries.Add(refusal); }
    }

    [Fact]
    public async Task The_telemetry_endpoint_is_added_and_the_export_goes_through_the_gate()
    {
        var received = 0;
        var collectorBuilder = WebApplication.CreateSlimBuilder();
        collectorBuilder.Logging.ClearProviders();
        collectorBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var collector = collectorBuilder.Build();
        collector.MapPost("/v1/traces", (HttpContext context) =>
        {
            Interlocked.Increment(ref received);
            // the collector sends the exporter on to an address the list does not have
            return Results.Redirect($"http://127.0.0.2:{context.Connection.LocalPort}/v1/traces", permanent: false, preserveMethod: true);
        });
        await collector.StartAsync();
        var endpoint = new Uri(collector.Urls.First());

        var audit = new Audit();
        var gate = new OutboundGate(OutboundList.Nothing, "test", audit);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.UseDbDataHost(o =>
        {
            o.Product = "outbound-test";
            o.Telemetry = new TelemetrySettings(Enabled: true, Endpoint: endpoint, Protocol: "http");
            o.Outbound = gate;
        }, args: []);
        await using var app = builder.Build();
        await app.StartAsync();

        Assert.Same(gate, app.Services.GetRequiredService<OutboundGate>());
        Assert.Equal([new OutboundAddition(OutboundReasons.Telemetry, new OutboundDestination("127.0.0.1", endpoint.Port))], gate.Additions);

        using (SuiteTelemetry.Source.StartActivity("exported")) { }
        // ForceFlush returns once the batch processor has read the batch, which it checks once a second, so it can return while the exporter is
        // still sending (seen on a slow runner as nothing received). Shutting the provider down waits for the exporter's thread to end, the send included.
        Assert.True(app.Services.GetRequiredService<TracerProvider>().Shutdown(10_000), "the exporter finished within 10 s");

        Assert.True(received >= 1, "the export reached the listed collector");
        var refused = Assert.Single(audit.Entries.Where(e => e.Host == "127.0.0.2").DistinctBy(e => e.Operation));
        Assert.Equal(OutboundReasons.TelemetryOperation, refused.Operation);
        Assert.Equal(endpoint.Port, refused.Port);
    }

    [Fact]
    public void Telemetry_off_adds_nothing_and_the_default_endpoint_is_the_exporters()
    {
        Assert.Null(TelemetrySettings.Off.ExportEndpoint());
        Assert.Equal(new Uri("http://localhost:4317"), new TelemetrySettings(Enabled: true).ExportEndpoint(_ => null));
        Assert.Equal(new Uri("http://localhost:4318"), new TelemetrySettings(Enabled: true, Protocol: "http").ExportEndpoint(_ => null));
        Assert.Equal(new Uri("http://otel.internal:4317"), new TelemetrySettings(Enabled: true).ExportEndpoint(_ => "http://otel.internal:4317"));

        var gate = new OutboundGate(OutboundList.Nothing, "test");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.UseDbDataHost(o => { o.Product = "outbound-test"; o.Outbound = gate; }, args: []);
        Assert.Empty(gate.Additions);
    }
}
