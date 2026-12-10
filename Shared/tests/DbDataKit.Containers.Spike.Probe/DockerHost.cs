using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace DbDataKit.Containers.Spike.Probe;

/// <summary>
/// <c>spike-probe host-check</c>: the host channel check (S25) under Docker on Linux, run on the machine itself, not in a container. It plays the
/// host with Docker's command line (<see cref="DockerHostContainers"/>) and prints its record as JSON; with <c>--out FILE</c> it also writes it there.
/// It fails (exit 1) when a requirement of the check did not hold.
/// </summary>
internal static class HostCheck
{
    public static async Task<int> RunAsync(Options options)
    {
        var report = new JsonReport();
        var images = new HostChannelImages(
            options.Get("base") ?? "dbdatakit-spike-base:1",
            options.Get("service-a") ?? "dbdatakit-spike-service-a:1",
            options.Get("service-b") ?? "dbdatakit-spike-service-b:1",
            options.Get("run") ?? "dbdatakit-spike-run:1",
            options.Int("run-uid", 65534));
        try
        {
            await new HostChannelCheck(new DockerHostContainers(images.Base), report, images).RunAsync();
        }
        catch (Exception e)
        {
            report.Error(e);
        }
        var text = report.Json.ToJsonString(Output.Indented);
        Console.Out.WriteLine(text);
        if (options.Get("out") is { } file) await File.WriteAllTextAsync(file, text);
        return report.Json["status"]!.GetValue<string>() == "pass" ? 0 : 1;
    }

    private sealed class JsonReport : IHostReport
    {
        private readonly JsonObject measurements = [];
        private readonly JsonArray reasons = [];
        private readonly StringBuilder raw = new();

        public JsonObject Json { get; } = new() { ["id"] = "S25", ["source"] = "linux", ["status"] = "pass" };

        public JsonReport()
        {
            Json["measurements"] = measurements;
            Json["reasons"] = reasons;
        }

        public IHostReport Measure(string name, object? value)
        {
            measurements[name] = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
            return this;
        }

        public void Require(bool holds, string what)
        {
            if (holds) return;
            if (Json["status"]!.GetValue<string>() != "error") Json["status"] = "fail";
            reasons.Add(what);
        }

        public void Raw(string heading, string text)
        {
            raw.Append("== ").Append(heading).Append('\n').Append(text).Append('\n');
            Json["raw"] = raw.ToString();
        }

        public void Progress(string step) => Console.Error.WriteLine($"{DateTimeOffset.UtcNow:HH:mm:ss.fff} S25: {step}");

        public void Error(Exception e)
        {
            Json["status"] = "error";
            reasons.Add("the check could not run: " + Output.Error(e));
        }
    }
}

/// <summary>The host's container calls for the host channel check, through Docker's command line.</summary>
internal sealed class DockerHostContainers(string rootImage) : IHostContainers
{
    public string Platform => "docker " + Docker(["version", "--format", "{{.Server.Version}}"]).GetAwaiter().GetResult().Trim();

    public async Task<long> CreateNetworkAsync(string name)
    {
        var watch = Stopwatch.StartNew();
        await Docker(["network", "create", name]);
        return watch.ElapsedMilliseconds;
    }

    public Task StartServiceAsync(string name, string image, string network, string alias) =>
        Docker(["run", "-d", "--name", name, "--network", network, "--network-alias", alias, "--cap-drop", "ALL", "--security-opt", "no-new-privileges",
            image, "spike-probe", "serve", "--name", alias, "--http", "8080"]);

    public async Task<long> CreateVolumeAsync(string name, int sizeMb, int? uid, int? gid)
    {
        // a local Docker volume has no size; its owner is set by a container of the base image, which runs as root
        var watch = Stopwatch.StartNew();
        await Docker(["volume", "create", name]);
        if (uid is not null) await Docker(["run", "--rm", "--user", "0", "-v", name + ":/v", rootImage, "chown", $"{uid}:{gid ?? uid}", "/v"]);
        return watch.ElapsedMilliseconds;
    }

    public Task<IHostProcess> StartProcessAsync(string container, IReadOnlyList<string> command) =>
        Task.FromResult<IHostProcess>(new DockerProcess(["exec", "-i", container, .. command]));

    public async Task<HostExec> ExecAsync(string container, IReadOnlyList<string> command, byte[]? input, TimeSpan timeout)
    {
        await using var process = new DockerProcess(["exec", "-i", container, .. command]);
        return await HostExec.RunAsync(process, input, timeout);
    }

    public async Task<IHostProcess> StartContainerAsync(string name, string image, IReadOnlyList<HostVolume> volumes, IReadOnlyList<string> init)
    {
        var arguments = new List<string> { "run", "-i", "--name", name, "--network", "none", "--cap-drop", "ALL", "--security-opt", "no-new-privileges", "-w", "/tmp" };
        foreach (var volume in volumes) arguments.AddRange(["-v", $"{volume.Name}:{volume.Path}{(volume.ReadOnly ? ":ro" : "")}"]);
        arguments.Add(image);
        arguments.AddRange(init);
        var process = new DockerProcess(arguments);
        // docker run returns nothing when the container runs: the host waits for it, as wslc's start does
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            try
            {
                if ((await Docker(["inspect", "-f", "{{.State.Running}}", name])).Trim() == "true") return process;
            }
            catch (InvalidOperationException)
            {
                // not made yet
            }
            await Task.Delay(50);
        }
        await process.DisposeAsync();
        throw new InvalidOperationException($"The container {name} did not start within 30 seconds: {process.Errors}");
    }

    public Task RemoveContainerAsync(string name) => Docker(["rm", "-f", name]);

    public Task RemoveVolumeAsync(string name) => Docker(["volume", "rm", "-f", name]);

    public Task RemoveNetworkAsync(string name) => Docker(["network", "rm", name]);

    private static async Task<string> Docker(IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("docker did not start");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException($"docker {string.Join(' ', arguments)} failed ({process.ExitCode}): {(await error).Trim()}");
        return await output;
    }

    /// <summary>A <c>docker exec -i</c> or <c>docker run -i</c>: the process's standard streams are the container process's.</summary>
    private sealed class DockerProcess : IHostProcess
    {
        private readonly Process process;
        private readonly StringBuilder errors = new();

        public DockerProcess(IReadOnlyList<string> arguments)
        {
            var start = new ProcessStartInfo("docker") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            process = Process.Start(start) ?? throw new InvalidOperationException("docker did not start");
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                lock (errors) errors.AppendLine(e.Data);
            };
            process.BeginErrorReadLine();
        }

        public Stream Input => process.StandardInput.BaseStream;

        public Stream Output => process.StandardOutput.BaseStream;

        public string Errors
        {
            get
            {
                lock (errors) return errors.ToString();
            }
        }

        public async Task<int> WaitAsync(TimeSpan timeout)
        {
            using var cancel = new CancellationTokenSource(timeout);
            try
            {
                await process.WaitForExitAsync(cancel.Token);
                return process.ExitCode;
            }
            catch (OperationCanceledException)
            {
                return int.MinValue;
            }
        }

        public void Kill()
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }

        public ValueTask DisposeAsync()
        {
            Kill();
            process.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
