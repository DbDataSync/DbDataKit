using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.WSL.Containers;
using Windows.Storage.Streams;
using Process = Microsoft.WSL.Containers.Process;

namespace DbDataKit.Containers.Spike;

/// <summary>
/// The host's container calls for the host channel check (S25) on wslc: a wslc session of its own, started with host loopback off (the spike's
/// main session has it on, for S13), with the spike's images loaded from the package's file. Processes the host starts in a container have their
/// standard input and output as streams (<see cref="ProcessOutputMode.Stream"/>), which carry a relay's frames.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class WslcHostContainers : IHostContainers, IAsyncDisposable
{
    private readonly Session session;
    private readonly ILogger log;
    private readonly Dictionary<string, Container> containers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StringBuilder> serviceOutput = new(StringComparer.Ordinal);

    private WslcHostContainers(Session session, ILogger log)
    {
        this.session = session;
        this.log = log;
    }

    public string Platform => "wslc, a session with no host loopback";

    /// <summary>Starts the session (no host loopback) and loads the spike's images into it; returns it with the time each step took.</summary>
    public static async Task<(WslcHostContainers Host, long StartMs, long LoadMs)> StartAsync(SpikeSettings settings, string name, string storage, ILogger log)
    {
        Directory.CreateDirectory(storage);
        var watch = Stopwatch.StartNew();
        // HostLoopback is left unset: a container of this session has no way to the Windows host's loopback
        var session = new Session(new SessionSettings(name, storage) { MemorySizeInMB = 2048, CpuCount = 2 });
        try
        {
            session.Start();
            var started = watch.ElapsedMilliseconds;
            watch.Restart();
            var file = Path.Combine(settings.Data, "images", settings.Images.File);
            await session.LoadImageAsync(file).AsTask();
            return (new WslcHostContainers(session, log), started, watch.ElapsedMilliseconds);
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    public Task<long> CreateNetworkAsync(string name)
    {
        var watch = Stopwatch.StartNew();
        session.CreateNetwork(new NetworkSettings(name));
        return Task.FromResult(watch.ElapsedMilliseconds);
    }

    public Task StartServiceAsync(string name, string image, string network, string alias)
    {
        var output = serviceOutput[name] = new StringBuilder();
        var container = session.CreateContainer(new ContainerSettings(image)
        {
            Name = name,
            CapabilityDrops = new List<string> { "ALL" },
            Networks = new List<ContainerNetwork> { new(network) { Aliases = new List<string> { alias } } },
            InitProcess = new ProcessSettings { CommandLine = ["spike-probe", "serve", "--name", alias, "--http", "8080"], OutputMode = ProcessOutputMode.Event },
        });
        void Add(byte[] data)
        {
            lock (output)
            {
                if (output.Length < 16_000) output.Append(Encoding.UTF8.GetString(data));
            }
        }
        container.InitProcess.OutputReceived += Add;
        container.InitProcess.ErrorReceived += Add;
        container.Start();
        containers[name] = container;
        return Task.CompletedTask;
    }

    /// <summary>What a service container's server wrote, for the record when it did not answer.</summary>
    public string ServiceOutput(string name)
    {
        if (!serviceOutput.TryGetValue(name, out var output)) return "";
        lock (output) return output.ToString();
    }

    public Task<long> CreateVolumeAsync(string name, int sizeMb, int? uid, int? gid)
    {
        var watch = Stopwatch.StartNew();
        var options = new VhdOptions(name, (ulong)sizeMb << 20, VhdType.Dynamic);
        if (uid is not null) options.Owner = new VhdOwner { Uid = (uint)uid.Value, Gid = (uint)(gid ?? uid.Value) };
        session.CreateVhdVolume(options);
        return Task.FromResult(watch.ElapsedMilliseconds);
    }

    public Task<IHostProcess> StartProcessAsync(string container, IReadOnlyList<string> command)
    {
        var process = containers[container].CreateProcess(new ProcessSettings
        {
            CommandLine = command.ToList(),
            OutputMode = ProcessOutputMode.Stream,
            EnableStandardInput = true,
        });
        process.Start();
        return Task.FromResult<IHostProcess>(new WslcProcess(process, owns: true));
    }

    /// <summary>
    /// Runs a command to its end with its output as events, the way the spike's other checks run the probe (<see cref="SpikeSession.ExecAsync"/>):
    /// standard input only when there is input, written and closed at once; the end is the process's <c>Exited</c> event, which comes after its
    /// output.
    /// </summary>
    public async Task<HostExec> ExecAsync(string container, IReadOnlyList<string> command, byte[]? input, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        var output = new MemoryStream();
        var errors = new StringBuilder();
        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var process = containers[container].CreateProcess(new ProcessSettings
        {
            CommandLine = command.ToList(),
            OutputMode = ProcessOutputMode.Event,
            EnableStandardInput = input is not null,
        });
        process.OutputReceived += data => { lock (output) output.Write(data); };
        process.ErrorReceived += data => { lock (errors) errors.Append(Encoding.UTF8.GetString(data)); };
        process.Exited += code => exited.TrySetResult(code);
        process.Start();
        if (input is not null)
        {
            using var stdin = process.GetInputStream().AsStreamForWrite(0);
            await stdin.WriteAsync(input);
            await stdin.FlushAsync();
        }
        if (await Task.WhenAny(exited.Task, Task.Delay(timeout)) != exited.Task)
        {
            try
            {
                process.Signal(Signal.SIGKILL);
            }
            catch (Exception e) when (SpikeSession.IsWslc(e))
            {
                log.LogInformation(e, "The command had ended before it was stopped.");
            }
            await Task.WhenAny(exited.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        }
        var code = exited.Task.IsCompleted ? exited.Task.Result : int.MinValue;
        lock (output) lock (errors) return new HostExec(code, output.ToArray(), errors.ToString(), watch.ElapsedMilliseconds);
    }

    public Task<IHostProcess> StartContainerAsync(string name, string image, IReadOnlyList<HostVolume> volumes, IReadOnlyList<string> init)
    {
        var container = session.CreateContainer(new ContainerSettings(image)
        {
            Name = name,
            NetworkingMode = ContainerNetworkingMode.None,
            CapabilityDrops = new List<string> { "ALL" },
            NamedVolumes = volumes.Select(v => new ContainerNamedVolume(v.Name, v.Path, v.ReadOnly)).ToList(),
            InitProcess = new ProcessSettings { CommandLine = init.ToList(), WorkingDirectory = "/tmp", OutputMode = ProcessOutputMode.Stream, EnableStandardInput = true },
        });
        containers[name] = container;
        container.Start();
        return Task.FromResult<IHostProcess>(new WslcProcess(container.InitProcess, owns: false));
    }

    public Task RemoveContainerAsync(string name)
    {
        if (containers.Remove(name, out var container))
        {
            using (container) container.Delete(DeleteContainerOption.Force);
        }
        return Task.CompletedTask;
    }

    public Task RemoveVolumeAsync(string name)
    {
        session.DeleteVhdVolume(name);
        return Task.CompletedTask;
    }

    public Task RemoveNetworkAsync(string name)
    {
        session.DeleteNetwork(name);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Removes what is left and ends the session, on a thread of its own: a session whose end does not come back within <paramref name="limit"/>
    /// is left, and <see cref="EndStuckIn"/> names the call that had not returned (<c>Terminate</c> or <c>Dispose</c>). A session left this way
    /// keeps its disk in its storage folder attached after the service stops. Returns how long the end took, or null when it did not end in time.
    /// </summary>
    public async Task<long?> EndAsync(TimeSpan limit)
    {
        foreach (var (name, container) in containers)
        {
            try
            {
                container.Delete(DeleteContainerOption.Force);
            }
            catch (Exception e) when (SpikeSession.IsWslc(e))
            {
                log.LogWarning(e, "The container {Name} of the host channel session was not removed.", name);
            }
            container.Dispose();
        }
        containers.Clear();
        var watch = Stopwatch.StartNew();
        endingIn = "Terminate";
        var ending = Task.Run(() =>
        {
            try
            {
                session.Terminate();
            }
            catch (Exception e) when (SpikeSession.IsWslc(e))
            {
                log.LogWarning(e, "The host channel session did not end cleanly.");
            }
            log.LogInformation("The host channel session's Terminate returned after {Ms} ms.", watch.ElapsedMilliseconds);
            endingIn = "Dispose";
            session.Dispose();
            endingIn = null;
        });
        if (await Task.WhenAny(ending, Task.Delay(limit)) != ending)
        {
            EndStuckIn = endingIn;
            log.LogWarning("The host channel session did not end within {Seconds} seconds: its {Call} had not returned. It is left.", limit.TotalSeconds, EndStuckIn);
            return null;
        }
        return watch.ElapsedMilliseconds;
    }

    private volatile string? endingIn;

    /// <summary>The call of the session's end that had not returned when <see cref="EndAsync"/> gave up, or null.</summary>
    public string? EndStuckIn { get; private set; }

    public async ValueTask DisposeAsync()
    {
        if (!ended) await EndAsync(TimeSpan.FromSeconds(60));
        ended = true;
    }

    private bool ended;

    /// <summary>A wslc process's standard streams; its end is read from its state, since a process with streams raises no events.</summary>
    private sealed class WslcProcess : IHostProcess
    {
        private readonly Process process;
        private readonly bool owns;
        private readonly StringBuilder errors = new();
        private readonly Stream errorStream;

        public WslcProcess(Process process, bool owns)
        {
            this.process = process;
            this.owns = owns;
            Input = process.GetInputStream().AsStreamForWrite(0);
            // a relay's frames are read at their exact sizes, at most a frame's payload at a time; the error text a byte at a time
            Output = new WslcReadStream(process.GetOutputStream(ProcessOutputHandle.StandardOutput), 64 * 1024);
            errorStream = new WslcReadStream(process.GetOutputStream(ProcessOutputHandle.StandardError), 1);
            _ = CopyErrorsAsync(errorStream);
        }

        public Stream Input { get; }

        public Stream Output { get; }

        public string Errors
        {
            get
            {
                lock (errors) return errors.ToString();
            }
        }

        private async Task CopyErrorsAsync(Stream stream)
        {
            var buffer = new byte[1];
            try
            {
                while (await stream.ReadAsync(buffer) > 0)
                {
                    lock (errors)
                    {
                        if (errors.Length < 16_000) errors.Append((char)buffer[0]);
                    }
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
            {
                // the process ended with its stream
            }
        }

        public async Task<int> WaitAsync(TimeSpan timeout)
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < timeout)
            {
                try
                {
                    if (process.State is ProcessState.Exited or ProcessState.Signalled) return process.ExitCode;
                }
                catch (Exception e) when (SpikeSession.IsWslc(e))
                {
                    // the process is gone with its container: its end is all that is known
                    return -1;
                }
                await Task.Delay(20);
            }
            return int.MinValue;
        }

        public void Kill()
        {
            try
            {
                if (process.State == ProcessState.Running) process.Signal(Signal.SIGKILL);
            }
            catch (Exception e) when (SpikeSession.IsWslc(e))
            {
                // it had ended
            }
        }

        public async ValueTask DisposeAsync()
        {
            // every stream of the process is closed, its standard error too, so no read of it stays open in the session
            foreach (var stream in new[] { Input, Output, errorStream })
            {
                try
                {
                    await stream.DisposeAsync();
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
                {
                    // the process ended with its streams
                }
            }
            if (owns) process.Dispose();
        }
    }

    /// <summary>
    /// A process's output from wslc as a .NET stream. wslc's output streams take only <see cref="InputStreamOptions.None"/>, so a read waits for
    /// all the bytes it asks for or the end of the stream; each read here asks for at most <c>chunk</c> bytes. The sandbox launcher has the same
    /// adapter (internal to <c>DbDataKit.Sandbox.Wslc</c>).
    /// </summary>
    private sealed class WslcReadStream(IInputStream input, int chunk) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = Math.Min(buffer.Length, chunk);
            if (count == 0) return 0;
            var read = await input.ReadAsync(WindowsRuntimeBuffer.Create(count), (uint)count, InputStreamOptions.None).AsTask(cancellationToken).ConfigureAwait(false);
            var n = (int)read.Length;
            if (n > 0) read.ToArray(0, n).CopyTo(buffer);
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) input.Dispose();
            base.Dispose(disposing);
        }
    }
}
