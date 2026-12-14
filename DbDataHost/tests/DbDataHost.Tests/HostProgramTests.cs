namespace DbDataHost.Tests;

/// <summary>
/// <c>dbdatakit</c>'s commands and their refusals. The tests that ask the Docker engine skip where none answers, and fail there with
/// <c>DBDATAKIT_TEST_REQUIRE_DOCKER=true</c>; the service containers themselves are tested in DbDataKit.Host.Tests.
/// </summary>
public sealed class HostProgramTests : IDisposable
{
    private const string Digest = "sha256:0a0e20d12b84b081fb737fddb92d8d205edce9ac2dc62796d2aab30f03804498";
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly string root = Directory.CreateTempSubdirectory("host-program-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private async Task<(int Code, string Output, string Error)> Run(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await HostProgram.RunAsync(args, output, error, Cancel);
        return (code, output.ToString(), error.ToString());
    }

    private string Settings(string text)
    {
        var path = Path.Combine(root, "host.yaml");
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public async Task A_command_or_option_the_program_does_not_take_is_refused_with_its_usage()
    {
        var (code, _, error) = await Run("install");
        Assert.Equal(2, code);
        Assert.StartsWith("dbdatakit: 'install' is not a command. Usage: dbdatakit serve|check|status", error);

        (code, _, error) = await Run("serve", "--platform", "/x");
        Assert.Equal(2, code);
        Assert.Contains("'--platform' is not an option of serve", error);

        (code, var output, _) = await Run("--help");
        Assert.Equal(0, code);
        Assert.Contains("(default /etc/dbdatakit/host.yaml)", output);
    }

    [Fact]
    public async Task State_grants_prints_each_service_s_login_on_an_external_server_and_state_password_reads_standard_input_only()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var path = Settings($"schema: host/1\nservices:\n  console:\n    image: {Digest}\n  runner:\n    image: {Digest}\nstate:\n  engine: postgres\n  connection: \"Host=db.example.com;Database=suite\"\n");

        var (code, output, _) = await Run("state", "grants", "--settings", path);
        Assert.Equal(0, code);
        Assert.Contains("CREATE ROLE dbdatakit_console LOGIN;", output);
        Assert.Contains("GRANT CREATE ON DATABASE suite TO dbdatakit_runner_main;", output);

        (code, output, _) = await Run("state", "grants", "runner", "--settings", path);
        Assert.DoesNotContain("dbdatakit_console", output);
        (code, _, var error) = await Run("state", "grants", "gateway", "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains("does not run a service named 'gateway'; it runs console, runner", error);

        // the password is never an argument: a second word is refused, and with no line on standard input nothing is stored
        (code, _, error) = await Run("state", "password", "runner", "hunter2", "--settings", path);
        Assert.Equal(2, code);
        Assert.Contains("'hunter2' is not an option of state password", error);
        var none = new StringWriter();
        code = await HostProgram.RunAsync(["state", "password", "runner", "--settings", path], new StringWriter(), none, Cancel, input: new StringReader(""));
        Assert.Equal(2, code);
        Assert.Contains("the password is the first line of standard input, and none came", none.ToString());

        // a state container the host starts needs neither command
        var container = Settings($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\nstate:\n  engine: postgres\n  image: postgres@{Digest}\n");
        (code, _, error) = await Run("state", "grants", "--settings", container);
        Assert.Equal(1, code);
        Assert.Contains("the host makes each service's login and stores its password itself", error);
    }

    [Fact]
    public async Task Settings_the_host_does_not_take_stop_it_naming_the_file()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var missing = Path.Combine(root, "none.yaml");
        var (code, _, error) = await Run("check", "--settings", missing);
        Assert.Equal(1, code);
        Assert.Equal($"{missing}: the host service's settings file is not there.", error.Trim());

        var path = Settings("schema: host/1\nservices:\n  runner:\n    image: dbdatakit-runner:dev\n");
        (code, _, error) = await Run("serve", "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains($"{path}: `services.runner.image` (line 4) is 'dbdatakit-runner:dev', which is not pinned", error);
    }

    [Fact]
    public async Task Check_fails_when_no_container_platform_answers_on_the_socket_the_settings_name()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var socket = Path.Combine(root, "docker.sock");
        var path = Settings($"schema: host/1\nplatform: {socket}\nservices:\n  runner:\n    image: {Digest}\n");

        var (code, _, error) = await Run("check", "--settings", path);

        Assert.Equal(1, code);
        Assert.StartsWith($"No container platform answers on {socket}: start Docker", error);
    }

    [Fact]
    public async Task Check_and_status_answer_on_the_machine_s_Docker_engine()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/var/run/docker.sock"))
        {
            Assert.False(string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_REQUIRE_DOCKER"), "true", StringComparison.OrdinalIgnoreCase),
                "Docker is required but no engine socket is at /var/run/docker.sock");
            Assert.Skip("no Docker engine socket at /var/run/docker.sock");
        }
        var path = Settings($"schema: host/1\nfolders: {root}\nservices:\n  workspace:\n    image: {Digest}\n");

        var (code, output, error) = await Run("check", "--settings", path);
        Assert.True(code == 0, error);
        Assert.Equal($"The settings in {path} are right, and the container platform answers on /var/run/docker.sock.", output.Trim());

        // no container of this machine's host is named dbdatakit-workspace here, or one is: either way status reads it and changes nothing
        (code, output, error) = await Run("status", "--settings", path);
        Assert.True(code == 0, error);
        Assert.StartsWith("workspace ", output);
    }

    [Fact]
    public async Task The_master_key_exported_with_a_passphrase_is_imported_by_another_host_and_a_missing_passphrase_is_refused()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var first = Directory.CreateDirectory(Path.Combine(root, "first")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
        var one = Settings($"schema: host/1\nfolders: {first}\nservices:\n  runner:\n    image: {Digest}\n");
        var two = Path.Combine(second, "host.yaml");
        File.WriteAllText(two, $"schema: host/1\nfolders: {second}\nservices:\n  runner:\n    image: {Digest}\n");
        var file = Path.Combine(root, "master.yaml");

        var (code, output, error) = await RunWith("correct horse battery staple\n", "key", "export", file, "--settings", one);
        Assert.True(code == 0, error);
        Assert.StartsWith($"The host's master key is in {file}, sealed under the passphrase.", output);

        (code, output, error) = await RunWith("correct horse battery staple\n", "key", "import", file, "--settings", two);
        Assert.True(code == 0, error);
        Assert.EndsWith("Restart the host service.", output.Trim());
        Assert.Equal(new DbDataKit.Host.HostMasterKey(Path.Combine(first, "host-keys")).ServiceKey("runner"),
            new DbDataKit.Host.HostMasterKey(Path.Combine(second, "host-keys")).ServiceKey("runner"));

        (code, _, error) = await RunWith("", "key", "export", file, "--settings", one);
        Assert.Equal(2, code);
        Assert.Equal("dbdatakit: the passphrase is the first line of standard input, and none came.", error.Trim());

        (code, _, error) = await RunWith("", "key", "backup", file);
        Assert.Equal(2, code);
        Assert.StartsWith("dbdatakit: key takes export or import and a file.", error);
    }

    private async Task<(int Code, string Output, string Error)> RunWith(string input, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await HostProgram.RunAsync(args, output, error, Cancel, input: new StringReader(input));
        return (code, output.ToString(), error.ToString());
    }
}
