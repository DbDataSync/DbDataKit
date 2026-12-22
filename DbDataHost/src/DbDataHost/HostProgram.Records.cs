using System.Diagnostics;
using System.Text;
using DbDataKit.Host;
using DbDataKit.VmKeeper;
using Microsoft.Extensions.Hosting.Systemd;
using Microsoft.Extensions.Logging;

namespace DbDataHost;

public static partial class HostProgram
{
    /// <summary>
    /// The logging of a command that is given none: under systemd, lines with the syslog priority of each entry's level, so the journal keeps the
    /// levels (<c>journalctl -u dbdatakit -p warning</c> lists the containers that stopped); in the host's own container, one line of JSON per entry
    /// with its level (<see cref="HostContainerJournal"/>); elsewhere, one plain line per entry.
    /// Design: docs/host-service.md#the-hosts-record
    /// </summary>
    private static ILoggerFactory OwnLogging(LogLevel minimum) => LoggerFactory.Create(b =>
    {
        // in its own container, one line of JSON an entry with its level, which the platform keeps as the container's log and `journal` reads back
        if (HostContainerSelf.Name is not null) b.AddJsonConsole(o => o.JsonWriterOptions = new System.Text.Json.JsonWriterOptions { Indented = false });
        else if (SystemdHelpers.IsSystemdService()) b.AddSystemdConsole();
        else b.AddSimpleConsole(o => o.SingleLine = true);
        b.SetMinimumLevel(minimum);
    });

    /// <summary>
    /// <c>config show [&lt;service&gt;] [--json]</c>: the host's report of the machine and of its services (<see cref="HostConfigReport"/>), the one the
    /// console's Bootstrap tab shows, read from the settings file on the machine so it answers while the console is down.
    /// Design: docs/host-service.md#the-configuration-report
    /// </summary>
    private static async Task<int> ConfigAsync(string[] args, TextWriter output, TextWriter error)
    {
        const string usage = "Usage: dbdatakit config show [<service>] [--json] [--settings <file>]";
        if (args.Length < 2 || args[1] != "show")
        {
            await error.WriteLineAsync("dbdatakit: config takes show.\n" + usage);
            return 2;
        }
        var path = HostSettingsFile.MachineDefaultPath;
        string? service = null;
        var json = false;
        for (var i = 2; i < args.Length; i++)
        {
            if (args[i] == "--settings" && i + 1 < args.Length) path = args[++i];
            else if (args[i] == "--json") json = true;
            else if (service is null && !args[i].StartsWith('-')) service = args[i];
            else
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of config show.\n" + usage);
                return 2;
            }
        }
        HostSettings settings;
        try
        {
            settings = HostSettingsFile.Load(path);
        }
        catch (HostSettingsException e)
        {
            await error.WriteLineAsync(e.Message);
            return 1;
        }
        if (service is not null && settings.Services.All(s => s.Name != service))
        {
            await error.WriteLineAsync($"dbdatakit: {path} names no service '{service}': it names {string.Join(", ", settings.Services.Select(s => s.Name))}.");
            return 1;
        }
        DateTimeOffset? rotated = null;
        try
        {
            rotated = HostMasterKey.For(settings, path).ReadRotation().LastRotated;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or HostSettingsException)
        {
            // the report names the master key's folder and protection either way; the date of its last rotation is left out when it cannot be read
            await error.WriteLineAsync($"dbdatakit: when the master key was last rotated cannot be read: {e.Message}");
        }
        var report = ConfigReport(path, service is null ? null : [service], rotated);
        await output.WriteAsync(json ? report.ToJsonString() + "\n" : HostConfigReport.Text(report));
        return 0;
    }

    /// <summary>
    /// <c>journal [--boot] [--since &lt;time&gt;] [--after &lt;cursor&gt;] [--no-follow]</c>, in the keeper's VM: follows the host service's journal and
    /// prints each entry as a line of JSON (<see cref="HostJournal"/>) until it is stopped; in the host's own container, the container's log read through
    /// the platform's API (<see cref="ContainerJournalAsync"/>). The host's Windows service reads it through the keeper's channel.
    /// Design: docs/host-service.md#the-hosts-record
    /// </summary>
    private static async Task<int> JournalAsync(string[] args, TextWriter output, TextWriter error, CancellationToken stop)
    {
        var boot = false;
        var follow = true;
        string? after = null;
        DateTimeOffset? since = null;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--boot") boot = true;
            else if (args[i] == "--no-follow") follow = false;
            else if (args[i] == "--after" && i + 1 < args.Length) after = args[++i];
            else if (args[i] == "--since" && i + 1 < args.Length
                && DateTimeOffset.TryParse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var from))
            {
                since = from;
                i++;
            }
            else
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of journal, which takes --boot, --since <time> (such as 2026-12-21T09:00:00Z), --after <cursor> and --no-follow.");
                return 2;
            }
        }
        if (!OperatingSystem.IsLinux())
        {
            await error.WriteLineAsync("dbdatakit: journal follows the host's systemd journal on Linux; on Windows the service writes the Application event log.");
            return 2;
        }
        if (HostContainerSelf.Name is { } self) return await ContainerJournalAsync(self, boot, after, since, follow, output, error, stop);
        var start = new ProcessStartInfo("journalctl") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var word in HostJournal.Arguments(boot, after, since, follow)) start.ArgumentList.Add(word);
        using var journal = Process.Start(start) ?? throw new InvalidOperationException("journalctl did not start.");
        try
        {
            var problems = journal.StandardError.ReadToEndAsync(stop);
            while (await journal.StandardOutput.ReadLineAsync(stop) is { } line)
            {
                await output.WriteLineAsync(line);
                await output.FlushAsync(stop);
            }
            await journal.WaitForExitAsync(stop);
            if (journal.ExitCode != 0) await error.WriteLineAsync($"dbdatakit: journalctl exited with {journal.ExitCode}: {(await problems).Trim()}");
            return journal.ExitCode == 0 ? 0 : 1;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return 0;
        }
        finally
        {
            if (!journal.HasExited) journal.Kill(entireProcessTree: true);
        }
    }

    /// <summary>
    /// Writes the host in the VM's journal into this host's log, which the Windows service keeps in the Application event log, each entry at its own
    /// level. It follows the journal through the keeper's channel until <paramref name="stop"/>, and follows it again from the last entry it wrote when
    /// the channel ends. With <paramref name="boot"/>, it starts at the VM's boot, since the service started the VM.
    /// </summary>
    private static async Task RelayJournalAsync(VmKeeper keeper, ILogger log, bool boot, CancellationToken stop)
    {
        string? cursor = null;
        while (!stop.IsCancellationRequested)
        {
            var lines = new LineStream(line =>
            {
                if (HostJournal.Parse(line) is not { } entry) return;
                log.Log(entry.Level, "{Message}", entry.Message);
                cursor = entry.Cursor ?? cursor;
            });
            using var problem = new MemoryStream();
            try
            {
                string[] words = cursor is not null ? ["journal", "--after", cursor] : boot ? ["journal", "--boot"] : ["journal"];
                var code = await keeper.RunAsync(words, null, lines, problem, TimeSpan.Zero, stop);
                if (!stop.IsCancellationRequested)
                    log.LogWarning("The host in the VM stopped its journal (exit code {Code}): {Problem}", code, Encoding.UTF8.GetString(problem.ToArray()).Trim());
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is VmKeeperException or IOException)
            {
                log.LogWarning(e, "The host could not follow the journal of the host in the VM; it tries again in 30 seconds.");
            }
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>A stream that hands each line written to it, as UTF-8 text, to <paramref name="each"/>.</summary>
    private sealed class LineStream(Action<string> each) : Stream
    {
        private readonly Decoder decoder = Encoding.UTF8.GetDecoder();
        private readonly StringBuilder line = new();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            var chars = new char[decoder.GetCharCount(buffer, offset, count)];
            decoder.GetChars(buffer, offset, count, chars, 0);
            foreach (var c in chars)
            {
                if (c != '\n') { line.Append(c); continue; }
                each(line.ToString());
                line.Clear();
            }
        }
    }
}
