using DbDataKit.Testing;
using System.Text;
using DbDataKit.Secrets;

namespace DbDataKit.Connectors.Tests;

/// <summary>What the connector tests share: a connection from text, a test's secrets, the variables of the test servers, and reading a file whole.</summary>
internal static class Support
{
    public static ConnectionDefinition Load(string yaml)
    {
        var result = ConnectionDefinitionLoader.LoadConnectionOfAnyKind(yaml, "connections/test.yml");
        Assert.True(result.Ok, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        return result.Definition!;
    }

    public static ISecretResolver Secrets(IReadOnlyDictionary<string, string> values) =>
        new SecretResolverChain([new EnvSecretProvider(name => values.GetValueOrDefault(name))]);

    /// <summary>The variable that makes every missing engine or test server of these tests a failure, as the weekly conformance job sets it.</summary>
    public const string RequireConnectors = "DBDATAKIT_TEST_REQUIRE_CONNECTORS";

    /// <summary>
    /// The variable, or the test is skipped naming what to start. It fails instead when <paramref name="require"/> is set to true, or when
    /// <see cref="RequireConnectors"/> is.
    /// </summary>
    public static string Var(string name, string start, string? require = null)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrEmpty(value))
        {
            Assert.False((require is not null && Environment.GetEnvironmentVariable(require) is "true") || Environment.GetEnvironmentVariable(RequireConnectors) is "true",
                $"{name} is required but not set: testenv/testenv.sh up {start}");
            Assert.Skip($"Start the test servers (testenv/testenv.sh up {start}) and set {name}");
        }

        return value!;
    }

    /// <summary>A file server's variable: skipped without it, failed when the run requires the file servers (<see cref="TestFileServers"/>).</summary>
    public static string FileVar(string name, string start)
    {
        var value = TestFileServers.Variable(name, start);
        Assert.SkipWhen(value is null, TestFileServers.SkipReason(name, start));
        return value!;
    }

    /// <summary>Removes a test's temporary folder. A file the engine still holds open (Windows refuses to delete one) is left for the system's temporary-file cleanup rather than failing a test that passed.</summary>
    public static void DeleteFolder(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static MemoryStream Bytes(string text) => new(Encoding.UTF8.GetBytes(text));

    public static async Task<string> TextAsync(Stream stream)
    {
        await using (stream)
        using (var reader = new StreamReader(stream, Encoding.UTF8))
            return await reader.ReadToEndAsync();
    }
}
