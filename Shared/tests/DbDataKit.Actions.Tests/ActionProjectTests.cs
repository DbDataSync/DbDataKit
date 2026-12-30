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
        var kind = new ActionProject(new FakePackages());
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

    private const string CSharpAction = "action: 1\nname: ship\ncode:\n  language: csharp\n  effect: target-read-only\n";

    // a package list stands in for the compiler: a body names packages when it says so
    private sealed class FakePackages : IActionPackages
    {
        public (bool NamesPackages, string? Problem) Read(string code) => (code.Contains("#r"), code.Contains("range") ? "A range is not a version." : null);

        public (string? Lock, string? Problem) Pin(string code, string lockFile, string lockName) =>
            !code.Contains("#r") ? (null, null) : code.Contains("missing") ? (null, $"{lockName} could not be resolved.") : (File.Exists(lockFile) ? File.ReadAllText(lockFile) : "{\"packages\":{}}\n", null);
    }

    [Theory]
    [InlineData("return 1;\n", null, new[] { "ship.csx" })]
    [InlineData("#r \"nuget: A, 1.0.0\"\nreturn 1;\n", null, new[] { "ship.csx", "ship.lock" })]
    [InlineData("#r \"nuget: A, 1.0.0\"\nreturn 1;\n", "{\"packages\":{\"a/1.0.0\":\"x\"}}", new[] { "ship.csx", "ship.lock" })]
    public async Task A_csharp_action_holds_a_lock_file_only_when_it_names_packages(string body, string? lockText, string[] expected)
    {
        var kind = new ActionProject(new FakePackages());
        Write("actions/ship.yaml", CSharpAction);
        Write("actions/ship.csx", body);
        if (lockText is not null) Write("actions/ship.lock", lockText);

        Assert.Empty(await kind.CheckAsync(_root.FullName, default));
        Assert.True((await kind.ProduceAsync(_root.FullName, "p", _out.FullName, default)).Succeeded);

        var files = Path.Combine(_out.FullName, ProjectDefinitionFolder.Folder, "ship", ProjectDefinitionFolder.FilesFolder);
        Assert.Equal(expected, Directory.EnumerateFiles(files).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        if (lockText is not null) Assert.Equal(lockText, File.ReadAllText(Path.Combine(files, "ship.lock")));
    }

    [Fact]
    public async Task A_packages_problem_fails_the_build_and_a_lock_of_a_script_without_packages_is_a_stray()
    {
        var kind = new ActionProject(new FakePackages());
        Write("actions/ship.yaml", CSharpAction);
        Write("actions/ship.csx", "return 1;\n");
        Write("actions/ship.lock", "{}");
        Assert.Contains(await kind.CheckAsync(_root.FullName, default), d => d is { Code: ActionProject.StrayFile, File: "actions/ship.lock" });

        Write("actions/ship.csx", "#r \"nuget: A, range\"\nreturn 1;\n");
        Assert.Contains(await kind.CheckAsync(_root.FullName, default), d => d is { Code: ActionProject.PackagesProblem, File: "actions/ship.csx" });

        Write("actions/ship.csx", "#r \"nuget: missing, 1.0.0\"\nreturn 1;\n");
        var built = await kind.ProduceAsync(_root.FullName, "p", _out.FullName, default);
        Assert.False(built.Succeeded);
        Assert.Contains("actions/ship.lock could not be resolved", built.Message);
        Assert.False(Directory.Exists(Path.Combine(_out.FullName, ProjectDefinitionFolder.Folder)));
    }

    [Fact]
    public async Task The_check_names_a_missing_body_a_file_named_other_than_its_action_a_stray_body_and_a_bad_key()
    {
        var kind = new ActionProject(new FakePackages());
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
