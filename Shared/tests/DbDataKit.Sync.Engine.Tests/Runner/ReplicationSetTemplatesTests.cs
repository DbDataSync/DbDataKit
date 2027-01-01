using DbDataKit.Runner;
using DbDataKit.Sync.Packaging;
using DbDataKit.Sync.Engine.Runner;
using Xunit;

namespace DbDataKit.Sync.Engine.Tests.Runner;

/// <summary>
/// A replication set's package is made from the task declarations embedded in DbDataKit.Sync.Packaging, so the Workspace makes one without this engine. They are what this engine's jobs declare: a job whose inputs,
/// progress, limits or steps change fails here until the embedded copy is written again (<c>UPDATE_GOLDEN=1</c> writes it).
/// </summary>
public sealed class ReplicationSetTemplatesTests
{
    private static string ResourcePath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "Shared", "src", "DbDataKit.Sync.Packaging")))
                return Path.Combine(dir.FullName, "Shared", "src", "DbDataKit.Sync.Packaging", ReplicationSetTemplates.ResourceName);
        throw new DirectoryNotFoundException("Shared/src/DbDataKit.Sync.Packaging was not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void The_embedded_task_declarations_are_what_the_jobs_declare()
    {
        var actual = ReplicationSetTemplateSource.Text().Replace("\r\n", "\n");
        if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1") File.WriteAllText(ResourcePath(), actual);

        Assert.True(File.ReadAllText(ResourcePath()).Replace("\r\n", "\n") == actual,
            $"{ReplicationSetTemplates.ResourceName} of DbDataKit.Sync.Packaging is not what the jobs declare: run this test with UPDATE_GOLDEN=1 and commit the file.");
        Assert.Equal(File.ReadAllText(ResourcePath()).Replace("\r\n", "\n"), ReplicationSetTemplates.Text.Replace("\r\n", "\n"));
    }

    [Fact]
    public void The_embedded_declarations_read_back_as_they_were_written()
    {
        var read = PackageManifestReader.Read(ReplicationSetTemplates.Text, ReplicationSetTemplates.ResourceName);
        Assert.Equal(ReplicationSetTemplates.Text.Replace("\r\n", "\n"), PackageManifestWriter.Write(read).Replace("\r\n", "\n"));
    }

    [Fact]
    public void The_names_a_replication_may_not_take_are_the_jobs_own()
    {
        Assert.Equal(ReplicationSetPackage.ProvisionTask, ProvisionJobName());
        Assert.Equal(LibraryValidateJob.TaskName, ReplicationSetPackage.LibraryValidateTask);
        Assert.Equal(new[] { PreviewTasks.Preview, PreviewTasks.TryStrategy }, ReplicationSetPackage.PreviewTaskNames);
        Assert.Equal(new[] { SetCatalogSteps.Discover, SetCatalogSteps.Describe }, ReplicationSetPackage.CatalogTaskNames);
        Assert.Equal(TrialTasks.Name, DbDataKit.Jobs.ManifestGenerator.TaskOf(typeof(TrialJob)).Name);
        Assert.Equal(
            (string[])[ReplicationSetPackage.ProvisionTask, ReplicationSetPackage.PreflightTask, .. ReplicationSetPackage.PreviewTaskNames, .. ReplicationSetPackage.CatalogTaskNames, ReplicationSetPackage.LibraryValidateTask, ReplicationSetPackage.TrialTask],
            ReplicationSetTemplates.SetTasks.Select(t => t.Name));
    }

    private static string ProvisionJobName() => DbDataKit.Jobs.ManifestGenerator.TaskOf(typeof(ProvisionJob)).Name;
}
