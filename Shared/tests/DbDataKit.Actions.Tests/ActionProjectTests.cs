using DbDataKit.Authoring;

namespace DbDataKit.Actions.Tests;

/// <summary>The Workspace's <c>action</c> kind of project: its template checks clean, its check names what is wrong with file and line, and its build writes each action as a Gateway definition.</summary>
public sealed class ActionProjectTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("action-project-");
    private readonly DirectoryInfo _out = Directory.CreateTempSubdirectory("action-build-");

    public void Dispose()
    {
        _root.Delete(true);
        _out.Delete(true);
    }

    private void Write(string path, string text)
    {
        var full = Path.Combine(_root.FullName, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    [Fact]
    public async Task The_template_checks_clean_and_builds_into_a_definition_with_its_body()
    {
        var kind = new ActionProject();
        foreach (var file in kind.Template("orders", "Orders")) Write(file.Path, System.Text.Encoding.UTF8.GetString(file.Content));
        Write("actions/submit-claim.yaml", ActionFiles.SubmitClaim);

        Assert.Empty(await kind.CheckAsync(_root.FullName, default));
        var built = await kind.ProduceAsync(_root.FullName, "orders", _out.FullName, default);
        Assert.True(built.Succeeded, built.Message);
        Assert.Equal("lookup-order,submit-claim", built.Info!["actions"]);

        var definitions = Path.Combine(_out.FullName, ProjectDefinitionFolder.Folder);
        Assert.Equal(File.ReadAllText(Path.Combine(_root.FullName, "actions/lookup-order.yaml")), File.ReadAllText(Path.Combine(definitions, "lookup-order", ProjectDefinitionFolder.ManifestFile)));
        Assert.Equal(["lookup-order.sql"], Directory.EnumerateFiles(Path.Combine(definitions, "lookup-order", ProjectDefinitionFolder.FilesFolder)).Select(Path.GetFileName));
        Assert.False(Directory.Exists(Path.Combine(definitions, "submit-claim", ProjectDefinitionFolder.FilesFolder)));

        var route = kind.Publishes.Single();
        Assert.Equal(("gateway", ProjectPublishRoute.DefinitionWhat, "action"), (route.Product, route.What, route.Definition));
        Assert.Equal("actions/*.yaml", kind.FileSchemas.Single().Pattern);
    }

    [Fact]
    public async Task The_check_names_a_missing_body_a_file_named_other_than_its_action_a_stray_body_and_a_bad_key()
    {
        var kind = new ActionProject();
        Assert.Contains(await kind.CheckAsync(_root.FullName, default), d => d.Code == ActionProject.NoAction);

        Write("actions/lookup-order.yaml", ActionFiles.LookupOrder);
        Write("actions/other.yaml", ActionFiles.SubmitClaim);
        Write("actions/old.csx", "return 1;");
        Write("actions/decide-claim.yaml", ActionFiles.DecideClaim.Replace("  key: [claim_id]", "  keys: [claim_id]"));
        var found = await kind.CheckAsync(_root.FullName, default);

        Assert.Contains(found, d => d is { Code: ActionProject.MissingBody, File: "actions/lookup-order.yaml" } && d.Message.Contains("actions/lookup-order.sql"));
        Assert.Contains(found, d => d is { Code: ActionDefinitionLoader.BadAction, File: "actions/other.yaml" } && d.Message.Contains("name the file `submit-claim.yaml`"));
        Assert.Contains(found, d => d is { Severity: "warning", Code: ActionProject.StrayFile, File: "actions/old.csx" });
        Assert.Contains(found, d => d is { File: "actions/decide-claim.yaml", Line: 11 } && d.Message.Contains("`keys`") && d.Message.Contains("Did you mean `key`?"));

        var built = await kind.ProduceAsync(_root.FullName, "p", _out.FullName, default);
        Assert.False(built.Succeeded);
        Assert.False(Directory.Exists(Path.Combine(_out.FullName, ProjectDefinitionFolder.Folder)));
    }
}
