using System.Text.Json;
using System.Text.Json.Serialization;

namespace DbDataKit.Runner.Packaging;

/// <summary>One test of a test run: its script, and the compiled image's file in the run's folder, or why it has none.</summary>
public sealed record TestRunScript(
    [property: JsonPropertyName("file")] string File,
    [property: JsonPropertyName("image")] string? Image,
    [property: JsonPropertyName("error")] string? Error);

/// <summary>
/// What a server asks the test host to run (<c>request.json</c> in the run's folder): the package's assemblies, the project's copy for fixtures and the compiled tests, each path relative to the run's folder.
/// <paramref name="Version"/> is <see cref="IntegrationTestRun.Version"/>.
/// </summary>
public sealed record TestRunRequest(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("package")] string Package,
    [property: JsonPropertyName("project")] string Project,
    [property: JsonPropertyName("tests")] IReadOnlyList<TestRunScript> Tests);

/// <summary>One test's outcome as the test host writes it.</summary>
public sealed record TestRunOutcome(
    [property: JsonPropertyName("file")] string File,
    [property: JsonPropertyName("passed")] bool Passed,
    [property: JsonPropertyName("message")] string? Message,
    [property: JsonPropertyName("milliseconds")] long Milliseconds);

/// <summary>What the test host answers (<c>result.json</c> in the run's folder).</summary>
public sealed record TestRunResult(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("tests")] IReadOnlyList<TestRunOutcome> Tests);

/// <summary>
/// The test run of an integration, between a server and the test host (<c>dbdatakit-testhost</c>): the server builds the package and compiles the tests, which runs none of the project's code, and writes them into a run
/// folder with <see cref="RequestFile"/>; the test host, started in the sandbox with the folder as its argument, runs them and writes <see cref="ResultFile"/>. The host's exit code says whether it could: <see cref="Ran"/>, or
/// <see cref="BadRequest"/> for a request it cannot read (its standard error says why). A test that fails is an outcome, not an exit code.
/// Design: docs/integrations.md#running-the-tests-in-the-sandbox
/// </summary>
public static class IntegrationTestRun
{
    /// <summary>The version of <see cref="TestRunRequest"/> and <see cref="TestRunResult"/>: the server and the test host ship together, so a change moves both and this number.</summary>
    public const int Version = 1;

    public const string RequestFile = "request.json";
    public const string ResultFile = "result.json";

    /// <summary>The program's name, and its file (<c>dbdatakit-testhost.dll</c>) in its folder beside the server.</summary>
    public const string Program = "dbdatakit-testhost";

    /// <summary>Every test ran; the outcomes are in <see cref="ResultFile"/>.</summary>
    public const int Ran = 0;

    /// <summary>The request is missing, unreadable or of another version.</summary>
    public const int BadRequest = 64;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static void Write<T>(string path, T value) => File.WriteAllText(path, JsonSerializer.Serialize(value, Json));

    public static T Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? throw new JsonException($"{path} is empty.");

    /// <summary>
    /// What the test host does with the run's folder <paramref name="folder"/>: reads the request, runs each compiled test with the package's assemblies and the project's copy, and writes the result. Returns the exit code.
    /// </summary>
    public static async Task<int> HostAsync(string folder, TextWriter error, CancellationToken cancellationToken = default)
    {
        TestRunRequest request;
        try
        {
            request = Read<TestRunRequest>(Path.Combine(folder, RequestFile));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"The test run's request {Path.Combine(folder, RequestFile)} cannot be read: {ex.Message}").ConfigureAwait(false);
            return BadRequest;
        }

        if (request.Version != Version)
        {
            await error.WriteLineAsync($"The test run's request is version {request.Version}; this test host reads version {Version}.").ConfigureAwait(false);
            return BadRequest;
        }

        string Inside(string relative) => Path.GetFullPath(Path.Combine(folder, relative));
        var tests = request.Tests.Select(t => new CompiledTest(t.File, t.Image is null ? null : File.ReadAllBytes(Inside(t.Image)), t.Error)).ToList();
        var outcomes = await IntegrationTester.RunTestsAsync(tests, IntegrationTester.RuntimeClosure(Inside(request.Package)), Inside(request.Project), cancellationToken).ConfigureAwait(false);
        Write(Path.Combine(folder, ResultFile), new TestRunResult(Version, [.. outcomes.Select(o => new TestRunOutcome(o.File, o.Passed, o.Message, (long)o.Elapsed.TotalMilliseconds))]));
        return Ran;
    }
}
