using DbDataKit.Authoring;

namespace DbDataKit.Authoring.Tests;

/// <summary>The workspace file, <c>workspace.yaml</c> (<c>workspace/1</c>): read strictly, each problem naming the file and the line, and written back the same.</summary>
public sealed class WorkspaceLayoutTests
{
    [Fact]
    public void Reads_the_projects_with_their_kinds_and_folders()
    {
        var file = WorkspaceLayout.Parse("schema: workspace/1\nprojects:\n  models: {kind: build, path: models}\n  portal:\n    kind: app\n    path: ./apps/portal/\n");
        Assert.Equal([new WorkspaceProject("models", "build", "models"), new WorkspaceProject("portal", "app", "apps/portal")], file.Projects);
        Assert.Equal(file.Projects, WorkspaceLayout.Parse(file.Text()).Projects);
    }

    [Fact]
    public void The_example_file_of_the_format_reads()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "DbDataKit.slnx"))) folder = folder.Parent;
        Assert.NotNull(folder);
        var file = WorkspaceLayout.Read(Path.Combine(folder.FullName, "Shared", "tests", "DbDataKit.Authoring.Tests", "examples"));
        Assert.Equal(["models", "replication", "portal"], file.Projects.Select(p => p.Name));
    }

    [Fact]
    public void A_repository_without_the_file_is_refused_naming_the_file()
    {
        var folder = Directory.CreateTempSubdirectory("workspace-file-").FullName;
        try
        {
            var ex = Assert.Throws<WorkspaceLayoutException>(() => WorkspaceLayout.Read(folder));
            Assert.Contains("workspace.yaml", ex.Message);
            Assert.Contains("schema: workspace/1", ex.Message);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData("schema: workspace/2\nprojects: {}\n", "workspace.yaml:1:")]
    [InlineData("projects: {}\n", "no 'schema: workspace/1'")]
    [InlineData("schema: workspace/1\nreleases: []\n", "'releases' is not a key")]
    [InlineData("schema: workspace/1\nprojects:\n  Models: {kind: build, path: models}\n", "'Models' is not a project name")]
    [InlineData("schema: workspace/1\nprojects:\n  models: {kind: build, path: ../models}\n", "is not a folder of the repository")]
    [InlineData("schema: workspace/1\nprojects:\n  models: {kind: build, path: .git/x}\n", "is not a folder of the repository")]
    [InlineData("schema: workspace/1\nprojects:\n  models: {kind: build}\n", "has no path")]
    [InlineData("schema: workspace/1\nprojects:\n  models: {path: models}\n", "has no kind")]
    [InlineData("schema: workspace/1\nprojects:\n  models: {kind: build, path: models, type: x}\n", "'type' is not a key of a project")]
    [InlineData("schema: workspace/1\nprojects:\n  models: {kind: build, path: models}\n  more: {kind: app, path: models/app}\n", "is inside the folder of 'models'")]
    [InlineData("schema: workspace/1\nprojects:\n  models: {kind: build, path: .}\n  portal: {kind: app, path: portal}\n", "is inside the folder of 'models'")]
    [InlineData("schema: workspace/1\nprojects:\n  models: {kind: build, path: a}\n  models: {kind: app, path: b}\n", "workspace.yaml:4:")]
    public void A_file_that_does_not_read_names_the_file_and_the_problem(string text, string expected)
    {
        var ex = Assert.Throws<WorkspaceLayoutException>(() => WorkspaceLayout.Parse(text));
        Assert.Contains("workspace.yaml", ex.Message);
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void Adding_a_project_keeps_each_folder_its_own()
    {
        var file = WorkspaceLayout.Parse("schema: workspace/1\nprojects:\n  models: {kind: build, path: models}\n");
        var added = file.With(new WorkspaceProject("portal", "app", "apps/portal/"));
        Assert.Equal("apps/portal", added.Find("portal")!.Path);
        Assert.Throws<WorkspaceLayoutException>(() => added.With(new WorkspaceProject("portal", "app", "other")));
        Assert.Throws<WorkspaceLayoutException>(() => added.With(new WorkspaceProject("inner", "app", "models/inner")));
        Assert.Throws<WorkspaceLayoutException>(() => added.With(new WorkspaceProject("root", "app", ".")));
    }

    [Fact]
    public void Removing_a_project_leaves_the_others_and_a_name_it_does_not_list_is_refused()
    {
        var file = WorkspaceLayout.Parse("schema: workspace/1\nprojects:\n  models: {kind: build, path: models}\n  portal: {kind: app, path: apps/portal}\n");
        var left = file.Without("portal");
        Assert.Equal(["models"], left.Projects.Select(p => p.Name));
        Assert.Equal("schema: workspace/1\nprojects: {}\n", left.Without("models").Text());
        Assert.Contains("'portal'", Assert.Throws<WorkspaceLayoutException>(() => left.Without("portal")).Message);
    }
}
