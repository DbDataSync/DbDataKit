using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Host.Tests;

/// <summary>The host's master key, the key it derives for each service, and the host API's answers to one container.</summary>
public sealed class HostKeyTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("host-key-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void The_master_key_is_made_once_closed_to_other_accounts_and_gives_each_service_a_key_of_its_own()
    {
        var folder = Path.Combine(root, "host-keys");
        var master = new HostMasterKey(folder);
        master.Ensure();

        var runner = master.ServiceKey("runner");
        var gateway = master.ServiceKey("gateway");
        Assert.Equal(32, runner.Length);
        Assert.NotEqual(runner, gateway);

        // the same at the next start: the services' key rings open again
        var again = new HostMasterKey(folder);
        again.Ensure();
        Assert.Equal(runner, again.ServiceKey("runner"));
        Assert.Single(Directory.GetFiles(folder, "*.key"));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
            // a folder others may open is refused before any service gets a key
            File.SetUnixFileMode(folder, (UnixFileMode)0x1ED);
            Assert.Throws<KeyPermissionException>(() => new HostMasterKey(folder).Ensure());
        }
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task An_exported_master_key_imported_on_another_host_gives_the_services_the_same_keys()
    {
        var first = new HostMasterKey(Path.Combine(root, "first"));
        first.Ensure();
        using var passphrase = SecretValue.From("correct horse battery staple");
        var file = Path.Combine(root, "master.key.yaml");
        Assert.Equal(1, first.Export(file, passphrase));
        Assert.StartsWith("# DbDataKit secret key backup", File.ReadAllText(file));

        // the second host made a master key of its own at its first start; the import replaces it as the one the keys come from
        var second = new HostMasterKey(Path.Combine(root, "second"));
        second.Ensure();
        Assert.NotEqual(first.ServiceKey("runner"), second.ServiceKey("runner"));
        await second.ImportAsync(file, passphrase, TestContext.Current.CancellationToken);
        Assert.Equal(first.ServiceKey("runner"), second.ServiceKey("runner"));

        using var wrong = SecretValue.From("not the passphrase it was made with");
        await Assert.ThrowsAsync<SecretStoreException>(() => new HostMasterKey(Path.Combine(root, "third")).ImportAsync(file, wrong, TestContext.Current.CancellationToken));
    }

    // a stand-in for systemd-creds: `has-tpm2` answers as the file `tpm` beside it says, `encrypt --with-key=tpm2` writes the key as a credential that
    // names this machine's TPM (the file `tpm`) and the credential's name, and `decrypt` opens only a credential of the same TPM and name. Each call
    // is written to `calls`.
    internal static string FakeCreds(string folder, bool tpm)
    {
        Directory.CreateDirectory(folder);
        if (tpm) File.WriteAllText(Path.Combine(folder, "tpm"), Guid.NewGuid().ToString("N"));
        var program = Path.Combine(folder, "systemd-creds");
        File.WriteAllText(program, """
            #!/bin/sh
            here=$(dirname "$0")
            echo "$*" >> "$here/calls"
            case "$1" in
              has-tpm2)
                if [ -f "$here/tpm" ]; then echo yes; echo "+firmware"; echo "+driver"; exit 0; fi
                echo no; echo "-firmware"; echo "-driver"; echo "+system"; echo "+subsystem"; exit 3 ;;
              encrypt)
                [ "$2" = --with-key=tpm2 ] || { echo "not sealed to the TPM: $2" >&2; exit 2; }
                [ -f "$here/tpm" ] || { echo "No TPM2 device found." >&2; exit 1; }
                printf 'SEALED %s %s ' "$(cat "$here/tpm")" "${3#--name=}"; base64 -w0; exit 0 ;;
              decrypt)
                [ -f "$here/tpm" ] || { echo "No TPM2 device found." >&2; exit 1; }
                read -r word tpm name blob
                [ "$word" = SEALED ] && [ "$tpm" = "$(cat "$here/tpm")" ] || { echo "Failed to unseal secret using TPM2." >&2; exit 1; }
                [ "$name" = "${2#--name=}" ] || { echo "Embedded credential name '$name' does not match." >&2; exit 1; }
                printf '%s' "$blob" | base64 -d; exit 0 ;;
            esac
            exit 2
            """.Replace("\r\n", "\n"));
        File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return program;
    }

    [Fact]
    public void In_a_container_the_TPM_device_stands_for_the_driver_and_subsystem_systemd_creds_does_not_look_for()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("systemd-creds is on Linux");
        // what systemd-creds 255 answers in a container: it skips the kernel's sysfs there, so the driver and the subsystem read as missing (2 | 8),
        // and the firmware's measurement is missing too (1)
        var folder = Path.Combine(root, "in-container");
        Directory.CreateDirectory(folder);
        var program = Path.Combine(folder, "systemd-creds");
        File.WriteAllText(program, "#!/bin/sh\necho partial; echo -firmware; echo -driver; echo +system; echo -subsystem; echo +libraries; exit 11\n");
        File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var device = Path.Combine(folder, "tpmrm0");

        Assert.False(new SystemdCredsKeyProtector("k", program, device).HasTpm().Has);
        File.WriteAllText(device, "");
        Assert.True(new SystemdCredsKeyProtector("k", program, device).HasTpm().Has);

        // the TPM libraries missing (16) is still refused with the device there
        File.WriteAllText(program, "#!/bin/sh\necho partial; exit 27\n");
        Assert.False(new SystemdCredsKeyProtector("k", program, device).HasTpm().Has);
    }

    [Fact]
    public void With_master_key_tpm_the_key_is_sealed_and_opened_through_systemd_creds_and_a_machine_without_a_TPM_is_refused()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("systemd-creds is on Linux");
        var folder = Path.Combine(root, "host-keys");
        var creds = FakeCreds(Path.Combine(root, "creds"), tpm: true);

        // a host that kept its key in a file before: the key is sealed at the next start, and the services keep their keys
        var plain = new HostMasterKey(folder);
        plain.Ensure();
        var runner = plain.ServiceKey("runner");
        var sealedKey = new HostMasterKey(folder, HostKeyProtection.Tpm, "host.yaml", creds);
        sealedKey.Ensure();
        Assert.Equal(runner, sealedKey.ServiceKey("runner"));
        var file = Assert.Single(Directory.GetFiles(folder, "*.key"));
        var content = File.ReadAllBytes(file);
        Assert.Equal(SystemdCredsKeyProtector.KindValue, content[6]);
        Assert.StartsWith($"SEALED {File.ReadAllText(Path.Combine(root, "creds", "tpm"))} {HostMasterKey.CredentialName} ", Encoding.ASCII.GetString(content, 7, content.Length - 7));
        Assert.Contains("encrypt --with-key=tpm2 --name=dbdatakit-host-master-key - -", File.ReadAllText(Path.Combine(root, "creds", "calls")));
        // the file alone does not open it: a host that reads it as a plain file is refused
        Assert.Contains("key protection kind 5", Assert.Throws<InvalidDataException>(() => new HostMasterKey(folder).ServiceKey("runner")).Message);
        // nor does another machine's TPM
        var elsewhere = FakeCreds(Path.Combine(root, "elsewhere"), tpm: true);
        Assert.Contains("Failed to unseal secret using TPM2", Assert.Throws<InvalidDataException>(() => new HostMasterKey(folder, HostKeyProtection.Tpm, "host.yaml", elsewhere).ServiceKey("runner")).Message);
        // the key is opened once, then kept in memory for each container's request
        File.Delete(Path.Combine(root, "creds", "calls"));
        sealedKey.ServiceKey("gateway");
        sealedKey.ServiceKey("console");
        Assert.False(File.Exists(Path.Combine(root, "creds", "calls")), "the key was opened again for each service");

        // the setting removed: the key is written back to a file only root reads
        var again = new HostMasterKey(folder, HostKeyProtection.File, "host.yaml", creds);
        again.Ensure();
        Assert.Equal(runner, again.ServiceKey("runner"));
        Assert.Equal(RestrictedFileKeyProtector.KindValue, File.ReadAllBytes(file)[6]);

        // a machine with no TPM: the setting is refused, naming it, and the key stays as it was
        var none = FakeCreds(Path.Combine(root, "none"), tpm: false);
        var refused = Assert.Throws<HostSettingsException>(() => new HostMasterKey(folder, HostKeyProtection.Tpm, "/etc/dbdatakit/host.yaml", none).Ensure());
        Assert.StartsWith("/etc/dbdatakit/host.yaml: `master_key` is tpm, and this machine has no TPM 2.0 that systemd-creds can seal to (`systemd-creds has-tpm2`: no, -firmware, -driver, +system, +subsystem).", refused.Message);
        Assert.Equal(RestrictedFileKeyProtector.KindValue, File.ReadAllBytes(file)[6]);
        // and so is a machine without systemd-creds
        Assert.Contains("cannot be run", Assert.Throws<HostSettingsException>(() => new HostMasterKey(folder, HostKeyProtection.Tpm, "host.yaml", Path.Combine(root, "missing", "systemd-creds")).Ensure()).Message);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_sealed_master_key_exported_imports_on_another_machine_and_gives_the_services_the_same_keys()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("systemd-creds is on Linux");
        var sealedKey = new HostMasterKey(Path.Combine(root, "first"), HostKeyProtection.Tpm, "host.yaml", FakeCreds(Path.Combine(root, "creds"), tpm: true));
        sealedKey.Ensure();
        using var passphrase = SecretValue.From("correct horse battery staple");
        var file = Path.Combine(root, "master.key.yaml");

        // the export opens the sealed key, then seals it under the passphrase
        Assert.Equal(1, sealedKey.Export(file, passphrase));
        Assert.DoesNotContain("SEALED", File.ReadAllText(file));

        // a machine that keeps its key in a file, and one with a TPM of its own
        var plain = new HostMasterKey(Path.Combine(root, "second"));
        plain.Ensure();
        await plain.ImportAsync(file, passphrase, TestContext.Current.CancellationToken);
        Assert.Equal(sealedKey.ServiceKey("runner"), plain.ServiceKey("runner"));
        var other = new HostMasterKey(Path.Combine(root, "third"), HostKeyProtection.Tpm, "host.yaml", FakeCreds(Path.Combine(root, "other"), tpm: true));
        other.Ensure();
        var before = other.ServiceKey("runner");
        await other.ImportAsync(file, passphrase, TestContext.Current.CancellationToken);
        Assert.NotEqual(before, other.ServiceKey("runner"));
        Assert.Equal(sealedKey.ServiceKey("runner"), other.ServiceKey("runner"));
        Assert.All(Directory.GetFiles(Path.Combine(root, "third"), "*.key"), f => Assert.Equal(SystemdCredsKeyProtector.KindValue, File.ReadAllBytes(f)[6]));
    }

    [Fact]
    public void A_container_is_given_its_own_key_and_refused_another_service_s_whatever_it_claims()
    {
        var keys = new Dictionary<string, byte[]> { ["runner"] = RandomNumberGenerator.GetBytes(32), ["gateway"] = RandomNumberGenerator.GetBytes(32) };
        var api = new HostApi(s => (byte[])keys[s].Clone());

        var own = api.Answer("gateway", """{"api":1,"call":"key"}""");
        Assert.Equal(Convert.ToBase64String(keys["gateway"]), own["key"]!.GetValue<string>());
        var named = api.Answer("gateway", """{"api":1,"call":"key","service":"gateway"}""");
        Assert.Equal(Convert.ToBase64String(keys["gateway"]), named["key"]!.GetValue<string>());

        var other = api.Answer("gateway", """{"api":1,"call":"key","service":"runner"}""");
        Assert.Null(other["key"]);
        Assert.Equal("the endpoint of the gateway's container gives the gateway's key only, never the runner's", other["error"]!.GetValue<string>());

        Assert.Equal("this host speaks versions 1 and 2 of the host API, and the request names 3", api.Answer("gateway", """{"api":3,"call":"key"}""")["error"]!.GetValue<string>());
        Assert.Equal("the host API has no call 'nothing'", api.Answer("gateway", """{"api":2,"call":"nothing"}""")["error"]!.GetValue<string>());
        Assert.Equal("a request is one JSON object on a line", api.Answer("gateway", "key please")["error"]!.GetValue<string>());
    }

    [Fact]
    public void A_container_is_given_the_state_database_of_the_host_s_settings_with_no_login_and_null_when_they_name_none()
    {
        var api = new HostApi(_ => new byte[32]) { State = new HostStateDatabase(EngineNames.Postgres, "Host=db;Database=dbdatakit") };
        var state = api.Answer("runner", """{"api":1,"call":"state"}""")["state"]!;
        Assert.Equal(EngineNames.Postgres, state["engine"]!.GetValue<string>());
        Assert.Equal("Host=db;Database=dbdatakit", state["connection"]!.GetValue<string>());

        var none = new HostApi(_ => new byte[32]).Answer("runner", """{"api":1,"call":"state"}""");
        Assert.True(none.ContainsKey("state"));
        Assert.Null(none["state"]);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_service_asks_the_host_for_its_state_database_over_its_endpoint()
    {
        if (OperatingSystem.IsWindows()) return;
        var api = new HostApi(_ => new byte[32]) { State = new HostStateDatabase(EngineNames.SqlServer, "Server=db,1433;Database=dbdatakit;TrustServerCertificate=true") };
        var path = Path.Combine(root, "host.sock");
        using var listener = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
        listener.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(path));
        listener.Listen();
        // the relay's part: each connection to the socket is carried to the host, which answers it as the runner's
        var serve = Task.Run(async () =>
        {
            using var accepted = await listener.AcceptAsync(TestContext.Current.CancellationToken);
            await using var socket = new System.Net.Sockets.NetworkStream(accepted, ownsSocket: false);
            await using var host = api.Accept("runner");
            var up = socket.CopyToAsync(host, TestContext.Current.CancellationToken);
            var down = host.CopyToAsync(socket, TestContext.Current.CancellationToken);
            await Task.WhenAny(up, down);
        }, TestContext.Current.CancellationToken);

        var given = HostApiProtocol.GetState("unix:" + path, TimeSpan.FromSeconds(10));

        Assert.Equal(new HostGivenState(EngineNames.SqlServer, "Server=db,1433;Database=dbdatakit;TrustServerCertificate=true"), given);
        listener.Close();
        await Task.WhenAny(serve, Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_connection_is_answered_line_by_line_and_a_line_too_long_ends_it()
    {
        var api = new HostApi(_ => new byte[32]);
        await using var connection = api.Accept("runner");
        await connection.WriteAsync(Encoding.UTF8.GetBytes("{\"api\":1,\"call\":\"key\"}\n{\"api\":1,\"call\":\"nothing\"}\n"), TestContext.Current.CancellationToken);
        var reader = new StreamReader(connection);
        Assert.NotNull(JsonNode.Parse((await reader.ReadLineAsync(TestContext.Current.CancellationToken))!)!["key"]);
        Assert.NotNull(JsonNode.Parse((await reader.ReadLineAsync(TestContext.Current.CancellationToken))!)!["error"]);

        await using var flood = api.Accept("runner");
        try
        {
            await flood.WriteAsync(new byte[HostApiProtocol.MaxLine + 10], TestContext.Current.CancellationToken);
        }
        catch (IOException)
        {
            // the host closed the connection while the line was still being written
        }
        Assert.Equal(0, await flood.ReadAsync(new byte[16], TestContext.Current.CancellationToken));
    }
}
