using System.Net;
using DbDataKit.Config.Git;
using DbDataKit.Runner.Api;
using DbDataKit.Testing.State;
using DbDataKit.Web.Trust;
using DbDataRunner.Server;

namespace DbDataRunner.Tests;

/// <summary>The group's settings in runner.yaml of the runner's copy of the console's configuration: read from the copy, never from the state.</summary>
public sealed class RunnerGroupConfigTests
{
    public static TheoryData<string> Engines => [.. TestEngines.ServerIds];

    private static string RunnerYaml(RunnerHarness h) => Path.Combine(h.Settings.Volume, RunnerGroupConfig.FileName);

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task The_settings_are_read_from_runner_yaml_and_a_change_on_the_runner_is_written_there_in_the_administrators_name(string engine)
    {
        await using var h = new RunnerHarness(engine);
        Directory.CreateDirectory(h.Settings.Volume);
        File.WriteAllText(RunnerYaml(h), "schema: runner/1\n# set by the console\nrequire_trial_run: true\n");
        await h.StartAsync();

        var shown = (await h.GetAsync("/api/v1/settings")).Body!;
        Assert.True((bool)shown["require_trial_run"]!);
        Assert.False((bool)shown["require_signatures"]!);

        Assert.Equal(HttpStatusCode.OK, (await h.CallAsync(HttpMethod.Put, "/api/v1/settings/require_signatures", ServerRole.Admin, new { value = true })).Status);

        var text = File.ReadAllText(RunnerYaml(h));
        Assert.Contains("require_signatures: true", text);
        Assert.Contains("# set by the console", text);
        var change = Assert.Single(RunnerConfigCopyApi.Open(h.Settings.Volume).Recorded());
        Assert.Equal("Require signed versions", change.Message);
        Assert.Equal([RunnerGroupConfig.FileName], change.Paths);
        // nothing of it is in the group's state
        Assert.Null(new GroupSettings(h.State).Get(RunnerPublishing.RequireSignaturesSetting));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task An_administrator_sets_the_group_s_channels_in_runner_yaml_and_a_name_that_is_no_channel_is_refused(string engine)
    {
        await using var h = new RunnerHarness(engine);
        await h.StartAsync();
        Assert.Equal(["prod", "dev"], (await h.GetAsync("/api/v1/settings")).Body!["channels"]!.AsArray().Select(c => (string)c!));

        Assert.Equal(HttpStatusCode.OK, (await h.CallAsync(HttpMethod.Put, "/api/v1/settings/channels", ServerRole.Admin, new { value = new[] { "prod", "test", "dev" } })).Status);

        Assert.Equal(["prod", "test", "dev"], (await h.GetAsync("/api/v1/settings")).Body!["channels"]!.AsArray().Select(c => (string)c!));
        Assert.Equal(["prod", "test", "dev"], RunnerSettings.ChannelsOf(h.Settings.Volume));
        Assert.Equal("Serve the channels prod, test, dev", RunnerConfigCopyApi.Open(h.Settings.Volume).Recorded().Last().Message);

        var (bad, refusal) = await h.CallAsync(HttpMethod.Put, "/api/v1/settings/channels", ServerRole.Admin, new { value = new[] { "prod", "Test" } });
        Assert.Equal(HttpStatusCode.BadRequest, bad);
        Assert.Contains("'Test' is not a channel name", (string?)refusal!["error"]);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.CallAsync(HttpMethod.Put, "/api/v1/settings/channels", ServerRole.Admin, new { value = Array.Empty<string>() })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.CallAsync(HttpMethod.Put, "/api/v1/settings/channels", ServerRole.Operator, new { value = new[] { "prod" } })).Status);
        Assert.Equal(["prod", "test", "dev"], RunnerSettings.ChannelsOf(h.Settings.Volume));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task A_setting_an_earlier_release_kept_in_the_state_is_removed_at_start_and_logged_with_its_value_and_not_applied(string engine)
    {
        await using var h = new RunnerHarness(engine);
        var settings = new GroupSettings(h.State);
        settings.Put(RunnerPublishing.RequireSignaturesSetting, "true");
        settings.Put(GroupOutboundList.Setting, """{"entries":["https://api.nuget.org"]}""");

        await h.StartAsync();

        Assert.Null(settings.Get(RunnerPublishing.RequireSignaturesSetting));
        Assert.Null(settings.Get(GroupOutboundList.Setting));
        Assert.Contains(h.Log, l => l.Contains("'require_signatures' (true)", StringComparison.Ordinal) && l.Contains("runner.yaml", StringComparison.Ordinal));
        Assert.Contains(h.Log, l => l.Contains("'outbound-list'", StringComparison.Ordinal));
        Assert.False((bool)(await h.GetAsync("/api/v1/settings")).Body!["require_signatures"]!);
    }

    [Fact]
    public void A_runner_yaml_the_runner_cannot_read_is_refused_naming_the_file_and_the_line()
    {
        Assert.Null(RunnerConfigCopyApi.Check(new Dictionary<string, string> { [RunnerGroupConfig.FileName] = "schema: runner/1\nchannels: [prod, test]\noutbound: [\"https://api.nuget.org\"]\n" }));

        Assert.Contains("runner.yaml: line 2 names 'require_sandbox_run'",
            RunnerConfigCopyApi.Check(new Dictionary<string, string> { [RunnerGroupConfig.FileName] = "schema: runner/1\nrequire_sandbox_run: true\n" }));
        Assert.Contains("'Prod' in `channels` is not a channel name",
            RunnerConfigCopyApi.Check(new Dictionary<string, string> { [RunnerGroupConfig.FileName] = "schema: runner/1\nchannels: [Prod]\n" }));
        Assert.Contains("ftp://files.example.com",
            RunnerConfigCopyApi.Check(new Dictionary<string, string> { [RunnerGroupConfig.FileName] = "schema: runner/1\noutbound: [\"ftp://files.example.com\"]\n" }));
    }

    [Fact]
    public void The_channels_are_the_list_in_runner_yaml_else_prod_and_dev_and_the_old_flag_stops_the_start()
    {
        var volume = Directory.CreateTempSubdirectory("dbdr-channels").FullName;
        try
        {
            Assert.Equal(["prod", "dev"], RunnerSettings.ChannelsOf(volume));
            File.WriteAllText(Path.Combine(volume, RunnerGroupConfig.FileName), "schema: runner/1\nchannels: [prod, test]\n");
            Assert.Equal(["prod", "test"], RunnerSettings.ChannelsOf(volume));

            var ex = Assert.Throws<ArgumentException>(() => RunnerSettings.ChannelsOf(volume, "prod,dev"));
            Assert.Contains("--channels is no longer read", ex.Message);
            Assert.Contains("runner.yaml", ex.Message);
        }
        finally { Directory.Delete(volume, recursive: true); }
    }

    [Fact]
    public void The_group_is_the_group_line_of_server_yaml_else_main_and_the_old_flag_and_a_wrong_name_stop_the_start()
    {
        var directory = Directory.CreateTempSubdirectory("dbdr-group").FullName;
        try
        {
            Assert.Equal("main", RunnerSettings.GroupOf(directory));
            File.WriteAllText(RunnerState.SettingsFile(directory), "listen: https://127.0.0.1:7840\ngroup: eu   # written by the host service\n");
            Assert.Equal("eu", RunnerSettings.GroupOf(directory));

            var flag = Assert.Throws<ArgumentException>(() => RunnerSettings.GroupOf(directory, "eu"));
            Assert.Contains("--group is no longer read", flag.Message);
            Assert.Contains("`group:` of " + RunnerState.SettingsFile(directory), flag.Message);

            File.WriteAllText(RunnerState.SettingsFile(directory), "group: Night Shift\n");
            Assert.Contains("`group` (line 1): 'Night Shift' is not a group name", Assert.Throws<ArgumentException>(() => RunnerSettings.GroupOf(directory)).Message);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void A_change_made_at_the_runners_command_line_is_recorded_as_the_person_at_the_machine_and_one_made_through_the_console_as_its_person()
    {
        var local = RunnerGroupConfig.AuthorOf(DbDataKit.Runner.RunnerActor.Local());
        Assert.EndsWith(".invalid", local.Email);

        var person = RunnerGroupConfig.AuthorOf(new DbDataKit.Runner.RunnerActor("user-7", "Ana", "console", "console-1"));
        Assert.Equal(new GitAuthor("Ana (via console-1)", "user-7@console-1.console.invalid"), person);
    }
}
