using DbDataKit.Build.Commands.Runner;
using DbDataKit.Build.Runner;
using DbDataKit.Runner.EngineHost;
using Xunit;

namespace DbDataBuild.Tests.Unit;

/// <summary>
/// The program of Build's runtime package runs the job class of every task a Build package names (the operations, the views, the preflight, the quality check, the catch-up), and the refresh for a task named after a
/// refresh plan.
/// </summary>
public sealed class BuildRuntimeTests
{
    private static readonly IReadOnlyList<Type> Jobs = TaskJobs.Of(typeof(RefreshJob).Assembly);

    public static TheoryData<string, Type> Tasks => new()
    {
        { BuildOperations.ApplyPlan, typeof(ApplyPlanJob) },
        { BuildOperations.Ack, typeof(AckJob) },
        { BuildOperations.DeployPlan, typeof(DeployPlanJob) },
        { BuildOperations.SampleData, typeof(SampleDataJob) },
        { BuildOperations.Seeds, typeof(SeedsJob) },
        { BuildOperations.Init, typeof(InitJob) },
        { BuildOperations.Publish, typeof(PublishJob) },
        { BuildOperations.KeyMapRepair, typeof(KeyMapRepairJob) },
        { BuildViews.Tests, typeof(TestsViewJob) },
        { BuildViews.Status, typeof(StatusViewJob) },
        { BuildViews.Compare, typeof(CompareViewJob) },
        { BuildViews.Inspect, typeof(InspectViewJob) },
        { BuildViews.Monitor, typeof(MonitorViewJob) },
        { BuildViews.SemanticCheck, typeof(SemanticCheckViewJob) },
        { BuildViews.KeyMapShow, typeof(KeyMapShowViewJob) },
        { DbDataKit.Runner.Preflight.TaskName, typeof(PreflightJob) },
        { DbDataKit.Quality.QualityCheckTask.Name, typeof(CheckJob) },
        { CatchUpJob.TaskName, typeof(CatchUpJob) },
        { "warehouse-daily", typeof(RefreshJob) },
    };

    [Theory]
    [MemberData(nameof(Tasks))]
    public void Each_task_runs_its_job(string task, Type job)
    {
        Assert.Equal(job, EngineRuntime.JobFor(BuildRuntime.Options, Jobs, task).Job);
    }

    [Fact]
    public void Every_operation_and_view_has_a_job_of_its_own()
    {
        foreach (var task in BuildOperations.All.Concat(BuildViews.All))
            Assert.NotEqual(typeof(RefreshJob), EngineRuntime.JobFor(BuildRuntime.Options, Jobs, task).Job);
    }
}
