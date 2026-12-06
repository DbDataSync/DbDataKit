using DbDataKit.Testing.State;
using DbDataKit.Sandbox;
using DbDataWorkspace.Server;

namespace DbDataWorkspace.Tests;

/// <summary>The <c>sandbox:</c> section of the Workspace's <c>server.yaml</c>: read at start, refuse without it, and a value it does not take stops the start naming the file.</summary>
public sealed class WorkspaceSandboxSettingsTests
{
    [Fact]
    public async Task Without_the_section_author_code_is_refused_when_no_sandbox_answers_and_a_wrong_value_fails_the_start()
    {
        using var state = TestStateDatabase.Create();
        var directory = Directory.CreateTempSubdirectory("ddw-sandbox-").FullName;
        try
        {
            // a server.yaml with no sandbox: section
            File.WriteAllText(Path.Combine(directory, "server.yaml"), "apps:\n  isolation: auto\n");
            await using (var open = WorkspaceServer.Build(new WorkspaceSettings(directory, new Uri("https://127.0.0.1:0")) { State = state.ResolvedSettings }, WorkspaceServer.Certificate(directory), _ => { }))
                Assert.Equal(SandboxMissing.Refuse, open.Services.GetService(typeof(SandboxServiceSettings)) is SandboxServiceSettings s ? s.Missing : (SandboxMissing?)null);

            File.WriteAllText(Path.Combine(directory, "server.yaml"), "sandbox:\n  missing: sometimes\n");
            var failure = Assert.Throws<SandboxSettingsException>(() => WorkspaceServer.Build(new WorkspaceSettings(directory, new Uri("https://127.0.0.1:0")) { State = state.ResolvedSettings }, WorkspaceServer.Certificate(directory), _ => { }));
            Assert.Equal($"{Path.Combine(directory, "server.yaml")}: 'sandbox.missing: sometimes' is not a value of the setting; it takes 'refuse' or 'allow'.", failure.Message);
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
    }
}
