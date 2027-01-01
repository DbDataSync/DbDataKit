using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Logs;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataWorkspace.Tests;

/// <summary>
/// The level and the days of the Workspace's log are the logs: section of workspace.yaml in its copy of its configuration folder: read again when the
/// console sends the folder, so a level kept on the Logs page applies without a restart. A section left in server.yaml stops the start, naming the file it
/// moved to.
/// </summary>
public sealed class WorkspaceLogSettingsTests
{
    [Fact]
    public async Task The_logs_section_of_workspace_yaml_sets_the_level_when_the_console_sends_the_folder()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var book = server.Services.GetRequiredService<LogBook>();
        Assert.Equal(LogLevel.Information, book.Levels.Start);
        Assert.Equal(LogSettings.DefaultKeepDays, book.Settings.KeepDays);

        async Task<(HttpResponseMessage Response, JsonNode? Body)> Send(string text, char commit)
        {
            var (_, status) = await server.AsAdmin(HttpMethod.Get, DbDataKit.Config.Git.ConfigCopyApi.Route);
            var files = new Dictionary<string, string> { [WorkspaceConfig.FileName] = text };
            return await server.AsAdmin(HttpMethod.Put, DbDataKit.Config.Git.ConfigCopyApi.Route, new JsonObject
            {
                ["commit"] = new string(commit, 40), ["digest"] = DbDataKit.Config.Git.LocalConfigCopy.Digest(files), ["basis"] = (string)status!["local_digest"]!, ["from"] = "console-1",
                ["files"] = new JsonObject([.. files.Select(f => KeyValuePair.Create(f.Key, (JsonNode?)f.Value))]),
            }.ToJsonString());
        }

        var (sent, _) = await Send("schema: workspace-settings/1\nlogs:\n  level: warning\n  keep_days: 30\n", 'a');
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Equal(LogLevel.Warning, book.Levels.Start);
        Assert.Equal(30, book.Settings.KeepDays);

        var (refused, body) = await Send("schema: workspace-settings/1\nlogs:\n  keep_days: 0\n", 'b');
        Assert.False(refused.IsSuccessStatusCode);
        Assert.Contains("workspace.yaml: logs.keep_days", (string?)body!["error"], StringComparison.Ordinal);
        Assert.Equal(30, book.Settings.KeepDays);
    }

    [Fact]
    public async Task A_logs_section_left_in_server_yaml_stops_the_start_naming_workspace_yaml()
    {
        var refused = await Assert.ThrowsAsync<LogSettingsException>(() => WorkspaceHarness.StartAsync(serverYamlLines: "logs:\n  level: warning\n"));
        Assert.StartsWith("server.yaml: the `logs:` section", refused.Message, StringComparison.Ordinal);
        Assert.Contains(WorkspaceConfig.LogsKept, refused.Message, StringComparison.Ordinal);
    }
}
