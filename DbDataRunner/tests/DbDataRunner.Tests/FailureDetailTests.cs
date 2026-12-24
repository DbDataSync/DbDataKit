using System.Net;
using DbDataKit.Testing.State;
using DbDataKit.Runner;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataRunner.Tests;

/// <summary>
/// A run that fails on a database's refusal: everyone who reads the run gets the classified words and the id of the failure; an administrator of the Runner reads the database's own
/// message, which names the column, by that id (failure show, and the screens' route), and a viewer is refused it.
/// </summary>
public sealed class FailureDetailTests
{
    public static TheoryData<string> Engines => [.. TestEngines.ServerIds];

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task A_read_of_a_misspelled_column_shows_a_viewer_the_words_and_the_id_and_an_administrator_the_engines_message(string engine)
    {
        await using var h = new RunnerHarness(engine);
        h.Install(SamplePackage.Task("reads-misspelled") with { Inputs = [new TaskInput("engine", Default: ""), new TaskInput("connection", Default: "")] });
        await h.StartAsync();
        var sqlServer = h.Settings.State.EngineId == StateEngineIds.SqlServer;
        await h.WaitAsync(async () => (await h.PostAsync("/api/v1/operations/task/list", ServerRole.Viewer, new { package = "sample" })).Body!["tasks"]!.AsArray().FirstOrDefault(), "the task to be scheduled");

        var (started, run) = await h.PostAsync("/api/v1/operations/task/run", ServerRole.Operator, new
        {
            package = "sample", channel = "dev", task = "reads-misspelled",
            inputs = new Dictionary<string, string> { ["engine"] = sqlServer ? "mssql" : "postgres", ["connection"] = h.Settings.State.ConnectionString! },
        });
        Assert.True(started == HttpStatusCode.OK, $"{started} {run}");
        var id = (string)run!["run"]!;
        var ended = await h.WaitAsync(async () =>
        {
            var (status, body) = await h.PostAsync("/api/v1/operations/run/show", ServerRole.Viewer, new { run = id });
            return status == HttpStatusCode.OK && (string)body!["run"]!["outcome"]! is not "running" ? body : null;
        }, "the run to end");

        // a viewer reads the classified words and the id, and nothing the database said
        var line = ended["run"]!;
        Assert.Equal("failed", (string)line["outcome"]!);
        var failure = (string?)line["failure_id"];
        Assert.False(string.IsNullOrEmpty(failure), ended.ToJsonString());
        if (!sqlServer) Assert.Equal("The statement was not accepted by the server. [db 42703]", (string)line["failure"]!);
        Assert.DoesNotContain("regoin", ended.ToJsonString(), StringComparison.Ordinal);
        var (_, listed) = await h.GetAsync($"/api/v1/runs/{id}");
        Assert.Equal(failure, (string?)listed!["failure"]!["id"]);
        Assert.DoesNotContain("regoin", listed.ToJsonString(), StringComparison.Ordinal);

        // a viewer is refused the detail, by the operation and on the screens' route
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostAsync("/api/v1/operations/failure/show", ServerRole.Viewer, new { failure })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync($"/api/v1/failures/{failure}", ServerRole.Viewer)).Status);

        // an administrator reads the database's own message, which names the column, and the stack
        var (shown, detail) = await h.PostAsync("/api/v1/operations/failure/show", ServerRole.Admin, new { failure });
        Assert.True(shown == HttpStatusCode.OK, $"{shown} {detail}");
        Assert.Equal(failure, (string)detail!["id"]!);
        Assert.Contains("regoin", (string)detail["engine_message"]!, StringComparison.Ordinal);
        if (!sqlServer) Assert.Equal("42703", (string)detail["engine_code"]!);
        Assert.Contains(detail["exceptions"]!.AsArray(), e => ((string?)e!["stack_trace"] ?? "").Contains("ReadsMisspelled", StringComparison.Ordinal));
        var (routed, same) = await h.GetAsync($"/api/v1/failures/{failure}", ServerRole.Admin);
        Assert.Equal(HttpStatusCode.OK, routed);
        Assert.Equal((string)detail["engine_message"]!, (string)same!["engine_message"]!);

        // an id the Runner did not give is not found
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostAsync("/api/v1/operations/failure/show", ServerRole.Admin, new { failure = "0123456789abcdef" })).Status);
    }

    [Fact]
    public async Task The_runner_writes_the_same_failure_entry_as_every_service()
    {
        await using var h = new RunnerHarness(TestEngines.ServerIds.First());
        await h.StartAsync();

        var (detail, entry) = DbDataKit.Testing.Suite.SameFailure.Write(h.Services);

        Assert.Equal(DbDataKit.Testing.Suite.SameFailure.Expected, entry);
        Assert.Equal(detail.Id, Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<DbDataKit.Failures.IFailureDetails>(h.Services).Find(detail.Id)?.Id);
    }
}
