using DbDataKit.Testing.State;
using System.Net;
using DbDataKit.Web.Trust;

namespace DbDataRunner.Tests;

/// <summary>Where a task's schedule stands, over the management API of a real server (<c>GET .../schedule</c>): a viewer reads it, and the runner schedules every task it serves, so no call sets another owner.</summary>
public sealed class ScheduleApiTests
{
    public static TheoryData<string> Engines => [.. TestEngines.ServerIds];

    private const string Schedule = "/api/v1/tasks/sample/dev/ok/schedule";

    [Theory, MemberData(nameof(Engines))]
    public async Task A_viewer_reads_the_position_the_pause_and_the_version_and_a_pause_shows_in_it(string engine)
    {
        await using var h = new RunnerHarness(engine);
        h.Install(SamplePackage.Task("ok"));
        await h.StartAsync();

        var (status, before) = await h.CallAsync(HttpMethod.Get, Schedule, ServerRole.Viewer);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(("sample/dev/ok", false, "1"), ((string)before!["task"]!, (bool)before["paused"]!, (string?)before["version"]));
        Assert.Null(before["owner"]);

        Assert.Equal(HttpStatusCode.OK, (await h.CallAsync(HttpMethod.Post, "/api/v1/tasks/sample/dev/ok/pause", ServerRole.Operator, null, "ada")).Status);
        var (_, after) = await h.GetAsync(Schedule);
        Assert.True((bool)after!["paused"]!);
        Assert.NotNull((string?)after["paused_by"]);
        Assert.Null((await h.GetAsync("/api/v1/status")).Body!["tasks"]![0]!["owner"]);
    }

    [Fact]
    public async Task The_calls_that_set_another_scheduler_as_the_owner_are_gone()
    {
        await using var h = new RunnerHarness();
        h.Install(SamplePackage.Task("ok"));
        await h.StartAsync();

        var (owner, _) = await h.CallAsync(HttpMethod.Put, "/api/v1/tasks/sample/dev/ok/owner", ServerRole.Operator, new { owner = "old" });
        var (decisions, _) = await h.CallAsync(HttpMethod.Get, "/api/v1/tasks/sample/dev/ok/decisions", ServerRole.Viewer);
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (owner, decisions));
    }
}
