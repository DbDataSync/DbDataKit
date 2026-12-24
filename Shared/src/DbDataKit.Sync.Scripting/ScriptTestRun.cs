using System.Text.Json;
using System.Text.Json.Serialization;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;

namespace DbDataKit.Sync.Scripting;

/// <summary>
/// What a server asks the test host to run for a Sync script (<see cref="ScriptTestRun.RequestFile"/> in the run's folder): the configuration folder's copy, the script's name, how many rows of generated input, and
/// the script cache whose package store holds the script's packages; each path relative to the run's folder. <paramref name="Version"/> is <see cref="ScriptTestRun.Version"/>.
/// </summary>
public sealed record ScriptTestRunRequest(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("config")] string Config,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("rows")] int Rows,
    [property: JsonPropertyName("cache")] string Cache);

/// <summary>What the test host answers for a Sync script (<see cref="ScriptTestRun.ResultFile"/>): the test's outcome.</summary>
public sealed record ScriptTestRunResult(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("outcome")] ScriptSampleOutcome Outcome);

/// <summary>
/// The test of a Sync script between a server and the test host (<c>dbdatakit-testhost</c>): the server fetches the script's packages through its outbound list and writes a copy of the configuration folder, the
/// package store and <see cref="RequestFile"/> into a run folder; the test host, started in the sandbox with the folder as its argument, compiles the script and runs it against generated input with no network,
/// and writes <see cref="ResultFile"/>. The exit code is <see cref="Ran"/>, or <see cref="BadRequest"/> for a request it cannot read; a script that does not compile or throws is an outcome.
/// Design: docs/authoring-metadata.md#a-scripts-test-runs-in-the-workspaces-sandbox
/// </summary>
public static class ScriptTestRun
{
    /// <summary>The version of the request and the result: the server and the test host ship together, so a change moves both and this number.</summary>
    public const int Version = 1;

    /// <summary>The request's file; the test host takes a run folder that holds it as a Sync script's test.</summary>
    public const string RequestFile = "script-test.json";

    public const string ResultFile = "script-test-result.json";

    public const int Ran = 0;

    public const int BadRequest = 64;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static void Write<T>(string path, T value) => File.WriteAllText(path, JsonSerializer.Serialize(value, Json));

    public static T Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? throw new JsonException($"{path} is empty.");

    /// <summary>What the test host does with a run folder that holds <see cref="RequestFile"/>: compiles and runs the script offline, and writes the outcome. Returns the exit code.</summary>
    public static async Task<int> HostAsync(string folder, TextWriter error, CancellationToken cancellationToken = default)
    {
        ScriptTestRunRequest request;
        try
        {
            request = Read<ScriptTestRunRequest>(Path.Combine(folder, RequestFile));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"The script test's request {Path.Combine(folder, RequestFile)} cannot be read: {ex.Message}").ConfigureAwait(false);
            return BadRequest;
        }

        if (request.Version != Version)
        {
            await error.WriteLineAsync($"The script test's request is version {request.Version}; this test host reads version {Version}.").ConfigureAwait(false);
            return BadRequest;
        }

        if (!ScriptSampleTest.IsScriptName(request.Name) || request.Rows is < 1 or > ScriptSampleTest.MaxRows)
        {
            await error.WriteLineAsync($"The script test's request names the script '{request.Name}' with {request.Rows} rows; a name is letters, digits, `.`, `_` and `-`, and rows are 1 to {ScriptSampleTest.MaxRows}.").ConfigureAwait(false);
            return BadRequest;
        }

        string Inside(string relative) => Path.GetFullPath(Path.Combine(folder, relative));
        // no secret provider: the test opens no connection
        var config = ConfigRepository.ReadOnly(Inside(request.Config), SecretStore.ForProviders());
        var outcome = await ScriptSampleTest.RunAsync(config, request.Name, request.Rows, new ScriptCacheDirectory(Inside(request.Cache)), cancellationToken, offline: true).ConfigureAwait(false);
        // the run folder is no business of the screen: the error names the configuration folder as the draft has it
        var configFolder = Inside(request.Config);
        var message = outcome.Error?.Replace(configFolder + Path.DirectorySeparatorChar, "config/", StringComparison.Ordinal).Replace(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, "", StringComparison.Ordinal);
        Write(Path.Combine(folder, ResultFile), new ScriptTestRunResult(Version, outcome with { Error = message }));
        return Ran;
    }
}
