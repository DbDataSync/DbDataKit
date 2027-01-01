using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using DbDataKit.Host.Tests;
using DbDataKit.VmKeeper;

namespace DbDataHost.Tests;

/// <summary>
/// <c>service install ... -- join ...</c> as Windows runs it, up to the Windows service: the options and the command after <c>--</c> make the VM and reach its host through the keeper's
/// channel, over a stand-in virtual machine platform. The parts of the install that need Windows (the folder's permissions, the service manager) are not run here.
/// </summary>
public sealed class ServiceInstallJoinTests : IDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;
    private readonly string root = Directory.CreateTempSubdirectory("service-install-").FullName;
    private readonly TestSigstore sigstore = new();

    public void Dispose()
    {
        sigstore.Dispose();
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task The_command_after_the_two_dashes_is_run_in_the_new_VM_s_host_with_the_token_it_reads()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the stand-in keeper writes Unix file modes");
        var (platform, result) = await InstallAsync(joinExit: 0);

        Assert.Equal((null, 0), result.Outcome);
        // the host's health, then the join, with the words as they were written
        Assert.Equal(["container", "health"], platform.Commands[0].Args);
        Assert.Equal(["join", "--console", "https://console.example.com:7800", "--token", "-", "--machine", "m1.example.com"], platform.Commands[1].Args);
        Assert.Equal("the-token\n", platform.Commands[1].Input);
        Assert.Contains("Made the VM dbdatakit", result.Output);
        Assert.True(platform.Running, "a VM that joined keeps running");
    }

    [Fact]
    public async Task A_join_that_fails_is_the_install_s_answer_and_the_VM_is_shut_down()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the stand-in keeper writes Unix file modes");
        var (platform, result) = await InstallAsync(joinExit: 3);

        Assert.Equal((null, 3), result.Outcome);
        Assert.False(platform.Running);
    }

    private async Task<(FakePlatform Platform, ((int?, int) Outcome, string Output) Result)> InstallAsync(int joinExit)
    {
        var image = Path.Combine(root, "image.download");
        File.WriteAllText(image, "the system's image");
        var pin = new OsImage(OsSystems.FedoraCoreOs, "1", "qemu", "https://example.invalid/image", Sha256(image), null, null);
        var platform = new FakePlatform(joinExit);
        var keeper = new VmKeeper(Path.Combine(root, "vm"), platform, [pin]);
        var (zip, files) = Release();
        string[] words =
        [
            "service", "install", "--os", OsSystems.FedoraCoreOs, "--os-version", "1", "--image", image, "--release", zip,
            .. files.SelectMany(f => new[] { "--release-file", f }),
            "--", "join", "--console", "https://console.example.com:7800", "--token", "-", "--machine", "m1.example.com",
        ];
        var settings = new DbDataKit.Host.HostSettings("docker", Path.Combine(root, "host"), []);
        var output = new StringWriter();
        var error = new StringWriter();
        var prepared = false;
        var outcome = await HostProgram.ServiceVmAsync(words, settings, keeper, () => prepared = true, new StringReader("the-token\n"), output, error, Cancel, sigstore.Trust);
        Assert.True(prepared);
        Assert.Equal("", error.ToString());
        return (platform, (outcome, output.ToString()));
    }

    // a release the test's trust attests: its zip, its image list and the hashes of both
    private (string Zip, string[] Files) Release()
    {
        var zip = Path.Combine(root, "dbdatakit-v7-linux-x64.zip");
        File.WriteAllText(zip, "program");
        var images = Path.Combine(root, "images.json");
        var digest = "@sha256:" + new string('4', 64);
        var names = string.Join(",", new[] { "console", "gateway", "runner", "workspace", "runtime", "egress", "state", "host" }
            .Select(n => $"\"{n}\":\"ghcr.io/example/dbdatakit-{n}{digest}\""));
        File.WriteAllText(images, $"{{\"schema\":\"dbdatakit-release-images/3\",\"version\":\"2026.12.20.900\",\"commit\":\"{TestSigstore.Commit}\",\"images\":{{{names}}}}}");
        var sums = Path.Combine(root, "SHA256SUMS");
        File.WriteAllText(sums, $"{Sha256(zip)}  {Path.GetFileName(zip)}\n{Sha256(images)}  images.json\n");
        var bundle = sigstore.SignInto(root, TestSigstore.Files(zip, images, sums));
        return (zip, [images, sums, bundle]);
    }

    private static string Sha256(string file) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));

    // a platform whose guest answers each command of the channel: the host's health with 0, any other with the exit code given
    private sealed class FakePlatform(int joinExit) : IVirtualMachines
    {
        private readonly List<GuestStream> connections = [];

        public bool Running { get; private set; }
        public IReadOnlyList<(string[] Args, string Input)> Commands => [.. connections.Select(c => c.Command)];
        public string Platform => "fake";
        public string ImagePlatform => OsImagePlatforms.Qemu;
        public string DiskExtension => "qcow2";
        public string SeedDiskOf(string archive) => archive;
        public void MakeSeedDisk(string archive) { }
        public GuestPlatform Guest(VirtualMachine machine) => GuestPlatform.Virtio;
        public string? Address(VirtualMachine machine) => null;
        public string Console(VirtualMachine machine) => Path.Combine(machine.Folder, "console.log");

        public Task CreateDiskAsync(string path, int sizeGib, CancellationToken ct) => File.WriteAllTextAsync(path, "data", ct);
        public Task CreateOverlayAsync(string baseImage, string path, CancellationToken ct) => File.WriteAllTextAsync(path, "overlay", ct);

        public Task StartAsync(VirtualMachine machine, CancellationToken ct)
        {
            Running = true;
            return Task.CompletedTask;
        }

        public Task RequestShutdownAsync(VirtualMachine machine, CancellationToken ct)
        {
            Running = false;
            return Task.CompletedTask;
        }

        public Task<bool> GuestDownAsync(VirtualMachine machine, CancellationToken ct) => Task.FromResult(!Running);
        public Task TurnOffAsync(VirtualMachine machine, CancellationToken ct) => RequestShutdownAsync(machine, ct);
        public Task<bool> IsRunningAsync(VirtualMachine machine, CancellationToken ct) => Task.FromResult(Running);
        public IGuestConnector Channel(VirtualMachine machine, uint port) => new Connector(this, joinExit);

        private sealed class Connector(FakePlatform platform, int joinExit) : IGuestConnector
        {
            public Task<GuestConnection> ConnectAsync(CancellationToken ct)
            {
                var stream = new GuestStream(platform.connections.Count == 0 ? 0 : joinExit);
                platform.connections.Add(stream);
                return Task.FromResult(new GuestConnection(stream, () => { }));
            }
        }
    }

    // one connection of the channel: what the keeper sends is kept, and the answer is the exit code
    private sealed class GuestStream : MemoryStream
    {
        private readonly MemoryStream sent = new();

        public GuestStream(int exit)
        {
            var frame = new byte[9];
            frame[0] = GuestChannel.Exit;
            BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1), 4);
            BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(5), exit);
            base.Write(frame, 0, frame.Length);
            Position = 0;
        }

        public (string[] Args, string Input) Command
        {
            get
            {
                var bytes = sent.ToArray();
                var length = BinaryPrimitives.ReadInt32BigEndian(bytes);
                var request = System.Text.Json.Nodes.JsonNode.Parse(Encoding.UTF8.GetString(bytes, 4, length))!;
                return ([.. request["args"]!.AsArray().Select(a => (string)a!)], Encoding.UTF8.GetString(bytes, 4 + length, bytes.Length - 4 - length));
            }
        }

        public override void Write(byte[] buffer, int offset, int count) => sent.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => sent.Write(buffer);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            sent.Write(buffer, offset, count);
            return Task.CompletedTask;
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            sent.Write(buffer.Span);
            return ValueTask.CompletedTask;
        }
    }
}
