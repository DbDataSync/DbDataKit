using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;

namespace DbDataKit.Sandbox.Wslc;

/// <summary>The result of a program run with a time limit.</summary>
/// <param name="ExitCode">Its exit code, or null when it was ended at the limit.</param>
/// <param name="TimedOut">True when it did not end within its limit and was ended with its child processes.</param>
/// <param name="Output">What it wrote to standard output and standard error, up to 16 KB.</param>
public sealed record WslcCommandResult(int? ExitCode, bool TimedOut, string Output)
{
    public bool Succeeded => ExitCode == 0;

    public override string ToString() => TimedOut ? "did not end within its limit" : $"exit {ExitCode}: {Output.Trim()}";
}

/// <summary>
/// Runs a program of WSL (<c>wslc.exe</c>, <c>sc.exe</c>) as a process of its own with a time limit, so the host never waits on it: at the limit the
/// process and its children are ended. wslc's command line opens its own COM connection to WSL, so a call that hangs there hangs only that process.
/// Design: docs/host-service.md#after-a-crash
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public static class WslcCommand
{
    private const int MaxOutput = 16 * 1024;

    /// <summary>The place wslc's command line is installed by WSL's MSI.</summary>
    public static string WslcPath { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WSL", "wslc.exe");

    /// <summary>Runs <paramref name="file"/> with <paramref name="arguments"/> and waits at most <paramref name="limit"/>.</summary>
    public static async Task<WslcCommandResult> RunAsync(string file, IReadOnlyList<string> arguments, TimeSpan limit, CancellationToken cancel = default)
    {
        var start = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{file} did not start.");
        process.StandardInput.Close();
        var output = new StringBuilder();
        void Add(string? line)
        {
            if (line is null) return;
            lock (output)
            {
                if (output.Length < MaxOutput) output.AppendLine(line);
            }
        }
        process.OutputDataReceived += (_, e) => Add(e.Data);
        process.ErrorDataReceived += (_, e) => Add(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(limit);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            // the output handlers finish once the streams close; this waits for the last lines
            process.WaitForExit(2000);
            lock (output) return new WslcCommandResult(process.ExitCode, false, output.ToString());
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // it ended between the limit and the kill
            }
            lock (output) return new WslcCommandResult(null, true, output.ToString());
        }
    }
}
