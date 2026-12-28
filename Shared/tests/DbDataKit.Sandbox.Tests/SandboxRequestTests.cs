using System.Text.Json.Nodes;

namespace DbDataKit.Sandbox.Tests;

/// <summary>The request's form, the container the launcher writes for it, and the setting <c>sandbox.missing</c>; none of them needs a container platform.</summary>
public sealed class SandboxRequestTests
{
    [Fact]
    public void The_launcher_writes_every_option_of_the_container_itself()
    {
        var settings = new SandboxLauncherSettings("/var/lib/dbdatakit-sandbox", new Dictionary<string, string> { ["dotnet"] = "runtime:10.0" })
        {
            ContainerRuntime = "runsc",
        };
        using var nowhere = new DockerApi("/nowhere.sock");
        var launcher = new SandboxLauncher(settings, nowhere);
        var request = new SandboxRequest("orders-42", "dotnet", ["dotnet", "job.dll"], ["packages/orders"], new Dictionary<string, string> { ["ORDER"] = "42" }, 256, 1.5, 64, 30);

        var body = launcher.ContainerBody(request, "runtime:10.0", "/var/lib/dbdatakit-sandbox/runs/5f2a", "5f2a", 990);

        var expected = JsonNode.Parse("""
            {"Image":"runtime:10.0","Cmd":["dotnet","job.dll"],"User":"65534:990","WorkingDir":"/work","Env":["ORDER=42"],"NetworkDisabled":true,
             "Labels":{"dbdatakit.sandbox.run":"5f2a","dbdatakit.sandbox.caller-run":"orders-42","dbdatakit.sandbox.launcher":"/var/lib/dbdatakit-sandbox/runs"},
             "HostConfig":{"NetworkMode":"none","ReadonlyRootfs":true,"Privileged":false,"CapDrop":["ALL"],"SecurityOpt":["no-new-privileges","label=disable"],
               "IpcMode":"private","Init":true,"Memory":268435456,"MemorySwap":268435456,"NanoCpus":1500000000,"PidsLimit":320,
               "Tmpfs":{"/tmp":"rw,nosuid,nodev,size=64m,mode=1777"},
               "Binds":["/var/lib/dbdatakit-sandbox/runs/5f2a:/work:rw","/var/lib/dbdatakit-sandbox/shared/packages/orders:/input/packages/orders:ro"],
               "Runtime":"runsc"}}
            """);
        Assert.True(JsonNode.DeepEquals(expected, body), body.ToJsonString());
    }

    [Fact]
    public void Under_gvisor_the_ceiling_holds_the_run_s_limit_and_the_allowance_together()
    {
        var settings = new SandboxLauncherSettings("/nowhere", new Dictionary<string, string> { ["shell"] = "alpine" }) { ContainerRuntime = "runsc" };
        var request = new SandboxRequest("r", "shell", ["true"], null, null, 64, 1, 257, 10);

        var (_, refusal) = SandboxRequestCheck.Check(request.ToJson(), settings);

        Assert.Equal("The field 'processes' must be between 1 and 256 (the ceiling 512 less the 256 the launcher adds for gVisor's own processes).", refusal);
    }

    [Fact]
    public void A_request_round_trips_through_its_json_with_only_the_fields_it_sets()
    {
        var request = new SandboxRequest("orders-42", "shell", ["sh", "-c", "./job"], ["packages/orders"], null, 256, 1, 64, 30);

        var json = request.ToJson();

        Assert.Equal("""{"run":"orders-42","runtime":"shell","command":["sh","-c","./job"],"readOnly":["packages/orders"],"memoryMb":256,"cpus":1,"processes":64,"timeoutSeconds":30}""", json);
        var settings = new SandboxLauncherSettings(Directory.CreateTempSubdirectory("request-").FullName, new Dictionary<string, string> { ["shell"] = "alpine" });
        Directory.CreateDirectory(Path.Combine(settings.Root, "shared", "packages", "orders"));
        var (read, refusal) = SandboxRequestCheck.Check(json, settings);
        Assert.Null(refusal);
        Assert.Equal(request.Run, read!.Run);
        Assert.Equal(request.Command, read.Command);
        Directory.Delete(settings.Root, recursive: true);
    }

    [Theory]
    [InlineData(null, SandboxMissing.Refuse)]
    [InlineData("refuse", SandboxMissing.Refuse)]
    [InlineData("allow", SandboxMissing.Allow)]
    public void The_setting_takes_refuse_or_allow_and_a_missing_line_is_refuse(string? value, SandboxMissing expected) =>
        Assert.Equal(expected, SandboxMissingSetting.Parse(value, "server.yaml"));

    [Fact]
    public void Any_other_value_of_the_setting_fails_naming_the_file_and_the_values()
    {
        var e = Assert.Throws<SandboxSettingsException>(() => SandboxMissingSetting.Parse("Allow", "/var/lib/dbdatakit/runner/server.yaml"));
        Assert.Equal("/var/lib/dbdatakit/runner/server.yaml: 'sandbox.missing: Allow' is not a value of the setting; it takes 'refuse' or 'allow'.", e.Message);
    }

    [Fact]
    public void A_relay_is_taken_only_by_a_launcher_that_carries_one_and_only_as_a_plain_name()
    {
        var root = Directory.CreateTempSubdirectory("request-").FullName;
        var linux = new SandboxLauncherSettings(root, new Dictionary<string, string> { ["dotnet"] = "runtime" });
        var windows = linux with { RelayProgram = root };
        var request = new SandboxRequest("task-1", "dotnet", ["dotnet", "job.dll"], null, null, 256, 1, 64, 30) { Relay = "runner.sock" };

        Assert.Contains("\"relay\":\"runner.sock\"", request.ToJson(), StringComparison.Ordinal);
        Assert.Equal("The launcher on this machine does not take the field 'relay': a run here reaches a socket in its folder at /work/runner.sock itself.",
            SandboxRequestCheck.Check(request.ToJson(), linux).Refusal);
        var (read, refusal) = SandboxRequestCheck.Check(request.ToJson(), windows);
        Assert.Null(refusal);
        Assert.Equal("runner.sock", read!.Relay);
        foreach (var name in new[] { "../runner.sock", "sub/runner.sock", ".hidden", "Runner.sock", "", new string('a', 65) })
            Assert.Equal("The field 'relay' must name a socket in the run's folder: 1 to 64 lower-case letters, digits, '.', '-' and '_', starting with a letter or a digit.",
                SandboxRequestCheck.Check((request with { Relay = name }).ToJson(), windows).Refusal);
        Assert.Equal("/tmp/dbdatakit-relay/runner.sock", SandboxRelay.InsidePath("runner.sock"));
        Directory.Delete(root, recursive: true);
    }
}
