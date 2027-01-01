using DbDataKit.Dialect;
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
    private static string RunnerYaml(RunnerHarness h) => Path.Combine(h.Settings.Volume, RunnerGroupConfig.FileName);

    [Fact]
    public async Task The_settings_are_read_from_runner_yaml_and_a_change_on_the_runner_is_written_there_in_the_administrators_name()
    {
        await using var h = new RunnerHarness();
        Directory.CreateDirectory(h.Settings.Volume);
        File.WriteAllText(RunnerYaml(h), "schema: runner/2\n# set by the console\nrequire_trial_run: true\n");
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

    [Fact]
    public async Task An_administrator_sets_the_group_s_channels_in_runner_yaml_and_a_name_that_is_no_channel_is_refused()
    {
        await using var h = new RunnerHarness();
        await h.StartAsync();
        Assert.Equal(ReleaseChannelList.Default.Names, (await h.GetAsync("/api/v1/settings")).Body!["channels"]!.AsArray().Select(c => (string)c!));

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

    [Fact]
    public void A_runner_yaml_the_runner_cannot_read_is_refused_naming_the_file_and_the_line()
    {
        Assert.Null(RunnerConfigCopyApi.Check(new Dictionary<string, string> { [RunnerGroupConfig.FileName] = "schema: runner/2\nchannels: [prod, test]\noutbound: [\"https://api.nuget.org\"]\n" }));

        Assert.Contains("runner.yaml: line 2 names 'require_sandbox_run'",
            RunnerConfigCopyApi.Check(new Dictionary<string, string> { [RunnerGroupConfig.FileName] = "schema: runner/2\nrequire_sandbox_run: true\n" }));
        Assert.Contains("'Prod' in `channels` is not a channel name",
            RunnerConfigCopyApi.Check(new Dictionary<string, string> { [RunnerGroupConfig.FileName] = "schema: runner/2\nchannels: [Prod]\n" }));
        Assert.Contains("ftp://files.example.com",
            RunnerConfigCopyApi.Check(new Dictionary<string, string> { [RunnerGroupConfig.FileName] = "schema: runner/2\noutbound: [\"ftp://files.example.com\"]\n" }));
    }

    [Fact]
    public void A_runner_yaml_of_the_format_before_is_refused_naming_the_file_and_what_the_format_adds()
    {
        var problem = RunnerConfigCopyApi.Check(new Dictionary<string, string> { [RunnerGroupConfig.FileName] = "# the group\nschema: runner/1\nchannels: [prod]\n" });
        Assert.Contains("runner.yaml is a file of runner/1", problem);
        Assert.Contains("`schema: runner/2`", problem);
        Assert.Contains("longer_limits", problem);
    }

    [Fact]
    public void The_limits_in_runner_yaml_are_checked_and_a_default_over_its_ceiling_is_refused_naming_both()
    {
        string? Check(string limits) => RunnerGroupConfig.Check("schema: runner/2\nlimits:\n" + limits, "runner.yaml");

        Assert.Null(Check("  default: { timeout: 30m, memory_mb: 1024 }\n  ceiling: { timeout: 4h, memory_mb: 4096, cpu: 2 }\n  packages:\n    nightly-load: { memory_mb: 8192 }\n"));
        var read = RunnerGroupConfig.Limits(new Dictionary<string, string> { ["ceiling.timeout"] = "4h", ["packages.nightly-load.memory_mb"] = "8192" }, "runner.yaml");
        Assert.Equal(TimeSpan.FromHours(4), read.Ceiling.Timeout);
        Assert.Equal(8192, read.Packages["nightly-load"].MemoryMb);

        Assert.Contains("`limits.ceiling.timeout` is 'forever'", Check("  ceiling: { timeout: forever }\n"));
        Assert.Contains("`limits.default.memory_mb` is '1.5'", Check("  default: { memory_mb: 1.5 }\n"));
        Assert.Contains("`limits.ceiling.cpu` is '0'", Check("  ceiling: { cpu: 0 }\n"));
        Assert.Contains("`limits.ceiling.disk_mb` is not a limit", Check("  ceiling: { disk_mb: 10 }\n"));
        Assert.Contains("`limits.most.cpu` is not a limit", Check("  most: { cpu: 1 }\n"));
        Assert.Contains("'Nightly', which is not a package name", Check("  packages:\n    Nightly: { cpu: 1 }\n"));
        Assert.Contains("`limits.default.memory_mb` (8192) is over `limits.ceiling.memory_mb` (4096)", Check("  default: { memory_mb: 8192 }\n  ceiling: { memory_mb: 4096 }\n"));
        Assert.Contains("'limits' (line 2) is a mapping", RunnerGroupConfig.Check("schema: runner/2\nlimits: [1h]\n", "runner.yaml"));
    }

    [Fact]
    public async Task An_administrator_sets_the_limits_in_runner_yaml_keeping_its_comments_and_a_package_entry_taken_out_leaves_no_trace()
    {
        await using var h = new RunnerHarness();
        Directory.CreateDirectory(h.Settings.Volume);
        File.WriteAllText(RunnerYaml(h), "schema: runner/2\nlimits:\n  # agreed with the database team\n  ceiling:\n    memory_mb: 4096\n");
        await h.StartAsync();

        var shown = (await h.GetAsync("/api/v1/settings")).Body!;
        Assert.Equal(4096, (int)shown["limits"]!["ceiling"]!["memory_mb"]!);
        Assert.Equal("1h", (string)shown["limits_built_in"]!["timeout"]!);

        var value = new { ceiling = new { memory_mb = 4096, timeout = "4h" }, packages = new Dictionary<string, object> { ["nightly-load"] = new { memory_mb = 8192 } } };
        Assert.Equal(HttpStatusCode.OK, (await h.CallAsync(HttpMethod.Put, "/api/v1/settings/limits", ServerRole.Admin, new { value })).Status);
        var text = File.ReadAllText(RunnerYaml(h));
        Assert.Contains("# agreed with the database team", text);
        Assert.Contains("timeout: 4h", text);
        Assert.Contains("nightly-load:", text);
        Assert.Equal(8192, RunnerGroupConfig.Limits(RunnerGroupConfig.Open(RunnerConfigCopyApi.Open(h.Settings.Volume))).Packages["nightly-load"].MemoryMb);
        Assert.Equal("Change the tasks' limits", RunnerConfigCopyApi.Open(h.Settings.Volume).Recorded().Last().Message);

        Assert.Equal(HttpStatusCode.OK, (await h.CallAsync(HttpMethod.Put, "/api/v1/settings/limits", ServerRole.Admin, new { value = new { ceiling = new { memory_mb = 4096, timeout = "4h" } } })).Status);
        text = File.ReadAllText(RunnerYaml(h));
        Assert.DoesNotContain("packages", text);
        Assert.Contains("# agreed with the database team", text);

        var (bad, refusal) = await h.CallAsync(HttpMethod.Put, "/api/v1/settings/limits", ServerRole.Admin, new { value = new { @default = new { memory_mb = 8192 }, ceiling = new { memory_mb = 4096 } } });
        Assert.Equal(HttpStatusCode.BadRequest, bad);
        Assert.Contains("is over `limits.ceiling.memory_mb`", (string?)refusal!["error"]);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.CallAsync(HttpMethod.Put, "/api/v1/settings/limits", ServerRole.Operator, new { value = new { } })).Status);

        Assert.Equal(HttpStatusCode.OK, (await h.CallAsync(HttpMethod.Put, "/api/v1/settings/limits", ServerRole.Admin, new { value = new { } })).Status);
        Assert.DoesNotContain("limits", File.ReadAllText(RunnerYaml(h)));
    }

    [Fact]
    public void The_labels_of_each_machine_in_runner_yaml_are_checked_naming_the_machine_and_the_label()
    {
        string? Check(string labels) => RunnerGroupConfig.Check("schema: runner/2\nlabels:\n" + labels, "runner.yaml");

        Assert.Null(Check("  build-01: [gpu, \"site : oslo\"]\n  BUILD_02:\n    - eu\n"));
        var read = RunnerGroupConfig.AdminLabels(new Dictionary<string, string> { ["build-01"] = "[\"gpu\", \"site : oslo\"]" }, "runner.yaml");
        Assert.Equal(["gpu", "site:oslo"], read["BUILD-01"]);                                                  // a machine's name is compared ignoring case

        Assert.Contains("`labels.build-01` is a list of labels", Check("  build-01: gpu\n"));
        Assert.Contains("'has space' is not a label", Check("  build-01: [has space]\n"));
        Assert.Contains("'os:linux' is a label the runner reports about itself", Check("  build-01: [os:linux]\n"));
        Assert.Contains("'odbc:sqlserver18' is a label the runner reports about itself", Check("  build-01: [odbc:sqlserver18]\n"));
        Assert.Contains("does not name a machine", Check("  build-01:\n    eu: [gpu]\n"));                       // a dotted path: not a machine's name
        Assert.Contains("names a machine twice", Check("  build-01: [gpu]\n  BUILD-01: [eu]\n"));
        Assert.Contains($"a machine takes at most {RunnerGroupApi.MaxAdminLabels}", Check("  build-01: [" + string.Join(", ", Enumerable.Range(0, RunnerGroupApi.MaxAdminLabels + 1).Select(i => "l" + i)) + "]\n"));
    }

    [Fact]
    public async Task The_labels_of_this_machine_are_set_in_runner_yaml_and_a_hand_edit_reaches_the_runner_at_its_next_heartbeat()
    {
        await using var h = new RunnerHarness();
        Directory.CreateDirectory(h.Settings.Volume);
        File.WriteAllText(RunnerYaml(h), "schema: runner/2\n# the console's file\nlabels:\n  other-machine: [eu]\n");
        await h.StartAsync();
        var id = h.Engine.InstanceId!.Value;
        var path = $"/api/v1/instances/{id}/labels";

        Assert.Equal(HttpStatusCode.OK, (await h.CallAsync(HttpMethod.Put, path, ServerRole.Admin, new { labels = new[] { "gpu" } })).Status);
        var file = RunnerGroupConfig.Open(RunnerConfigCopyApi.Open(h.Settings.Volume));
        Assert.Equal(["gpu"], RunnerGroupConfig.AdminLabels(file)[Environment.MachineName]);
        Assert.Equal(["eu"], RunnerGroupConfig.AdminLabels(file)["other-machine"]);
        Assert.Contains("# the console's file", File.ReadAllText(RunnerYaml(h)));
        Assert.Equal($"Set the labels of the runners on {Environment.MachineName}", RunnerConfigCopyApi.Open(h.Settings.Volume).Recorded().Last().Message);

        // a change of the file (the console sending it, or a hand edit) is copied at the next heartbeat; a list leaf is replaced whole
        RunnerGroupConfig.SetAdminLabels(file, Environment.MachineName, ["gpu", "night"], DbDataKit.Runner.RunnerActor.Local());
        var instances = new DbDataKit.State.RunnerInstances(h.State);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!instances.Labels(id).Any(l => l.Label == "night") && DateTime.UtcNow < deadline) await Task.Delay(100);
        Assert.Equal(["gpu", "night"], instances.Labels(id).Where(l => l.Source == DbDataKit.State.InstanceLabel.Admin).Select(l => l.Label));

        Assert.Equal(HttpStatusCode.OK, (await h.CallAsync(HttpMethod.Put, path, ServerRole.Admin, new { labels = Array.Empty<string>() })).Status);
        Assert.DoesNotContain("\n  " + Environment.MachineName + ":", File.ReadAllText(RunnerYaml(h)));
        Assert.DoesNotContain(instances.Labels(id), l => l.Source == DbDataKit.State.InstanceLabel.Admin);
    }

    [Fact]
    public void The_channels_are_the_list_in_runner_yaml_else_every_channel_of_the_installs_list()
    {
        var volume = Directory.CreateTempSubdirectory("dbdr-channels").FullName;
        try
        {
            Assert.Equal(ReleaseChannelList.Default.Names, RunnerSettings.ChannelsOf(volume));
            File.WriteAllText(Path.Combine(volume, RunnerGroupConfig.FileName), "schema: runner/2\nchannels: [prod, test]\n");
            Assert.Equal(["prod", "test"], RunnerSettings.ChannelsOf(volume));
        }
        finally { Directory.Delete(volume, recursive: true); }
    }

    private const string LiveChannels = "schema: lifecycle/1\nname: default\nchannels:\n  live-eu: {kind: production}\n  live-us: {kind: production}\n  test-us: {kind: test, may_read: [live-us]}\n";

    [Fact]
    public void In_an_install_whose_production_channels_are_live_eu_and_live_us_the_group_serves_them_and_a_channel_off_the_list_is_refused_when_sent_and_named_when_found()
    {
        var volume = Directory.CreateTempSubdirectory("dbdr-channels").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(volume, DbDataKit.Connections.Bindings.LifecycleFile.Folder));
            File.WriteAllText(DbDataKit.Connections.Bindings.LifecycleFile.PathIn(volume), LiveChannels);
            Assert.Equal(["live-eu", "live-us", "test-us"], RunnerSettings.ChannelsOf(volume));
            // a runner.yaml the console sends that serves a channel off the list is refused when the folder arrives, naming the channel
            var problem = RunnerConfigCopyApi.Check(new Dictionary<string, string>
            {
                [DbDataKit.Connections.Bindings.LifecycleFile.FileName] = LiveChannels,
                [RunnerGroupConfig.FileName] = "schema: runner/2\nchannels: [live-us, prod]\n",
            });
            Assert.NotNull(problem);
            Assert.Contains("prod", problem, StringComparison.Ordinal);

            // a runner.yaml in the copy that names a channel off the list (written by hand, or the list changed while the runner was down) does not stop the runner: it serves
            // the channels that are on the list and names the stray one, so it stays up to take the corrected copy
            File.WriteAllText(Path.Combine(volume, RunnerGroupConfig.FileName), "schema: runner/2\nchannels: [live-us, prod]\n");
            Assert.Equal(["live-us"], RunnerSettings.ChannelsOf(volume));
            var stray = Assert.Single(RunnerSettings.StrayChannelsOf(volume));
            Assert.Contains("runner.yaml: `channels`: the channel 'prod' is not on the install's channels list (live-eu, live-us, test-us)", stray, StringComparison.Ordinal);
            Assert.Contains("does not serve it", stray, StringComparison.Ordinal);

            // every channel it names off the list: the runner serves none and names each
            File.WriteAllText(Path.Combine(volume, RunnerGroupConfig.FileName), "schema: runner/2\nchannels: [prod]\n");
            Assert.Empty(RunnerSettings.ChannelsOf(volume));
            Assert.Single(RunnerSettings.StrayChannelsOf(volume));
        }
        finally { Directory.Delete(volume, recursive: true); }
    }

    [Fact]
    public async Task A_runner_whose_runner_yaml_names_only_a_channel_off_the_list_starts_serves_nothing_and_shows_the_stray_name_in_its_status()
    {
        const string stray = "runner.yaml: `channels`: the channel 'test' is not on the install's channels list (prod, qa, dev). The Runner does not serve it.";
        await using var h = new RunnerHarness(channels: [], strayChannels: [stray]);
        await h.StartAsync();
        var (status, body) = await h.GetAsync("/api/v1/status");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Empty(body!["channels"]!.AsArray());
        Assert.Contains(body["problems"]!.AsArray(), p => (string?)p!["subject"] == RunnerGroupConfig.FileName && (string?)p["message"] == stray);
    }

    [Fact]
    public async Task A_runner_whose_install_has_live_eu_and_live_us_as_production_shows_them_and_refuses_prod_as_a_channel_to_serve()
    {
        await using var h = new RunnerHarness();
        Directory.CreateDirectory(h.Settings.Volume);
        Directory.CreateDirectory(Path.Combine(h.Settings.Volume, DbDataKit.Connections.Bindings.LifecycleFile.Folder));
        File.WriteAllText(DbDataKit.Connections.Bindings.LifecycleFile.PathIn(h.Settings.Volume), LiveChannels);
        await h.StartAsync();
        Assert.True(h.Settings.ReleaseChannelsNow().IsProduction("live-us"));
        Assert.False(h.Settings.ReleaseChannelsNow().IsProduction(ReleaseChannelNames.Production));

        Assert.Equal(HttpStatusCode.OK, (await h.CallAsync(HttpMethod.Put, "/api/v1/settings/channels", ServerRole.Admin, new { value = new[] { "live-eu", "test-us" } })).Status);
        Assert.Equal(["live-eu", "test-us"], RunnerSettings.ChannelsOf(h.Settings.Volume));
        var (status, refusal) = await h.CallAsync(HttpMethod.Put, "/api/v1/settings/channels", ServerRole.Admin, new { value = new[] { "live-eu", "prod" } });
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("prod", (string?)refusal!["error"]);
    }

    [Fact]
    public void The_group_is_the_group_line_of_server_yaml_else_main_and_a_wrong_name_stops_the_start()
    {
        var directory = Directory.CreateTempSubdirectory("dbdr-group").FullName;
        try
        {
            Assert.Equal("main", RunnerSettings.GroupOf(directory));
            File.WriteAllText(RunnerState.SettingsFile(directory), "listen: https://127.0.0.1:7840\ngroup: eu   # written by the host service\n");
            Assert.Equal("eu", RunnerSettings.GroupOf(directory));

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
