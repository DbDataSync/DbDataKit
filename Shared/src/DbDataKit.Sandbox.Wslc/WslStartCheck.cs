using System.Runtime.Versioning;

namespace DbDataKit.Sandbox.Wslc;

/// <summary>
/// The check at the host's start that the installed WSL is the release the suite is tested on (<see cref="WslRelease.Tested"/>): it runs
/// <c>wsl.exe --version</c> as a process with a time limit and compares the answer.
/// Design: docs/host-service.md#installing-wsl
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public static class WslStartCheck
{
    /// <summary>The path of <c>wsl.exe</c> that WSL's MSI installs.</summary>
    public static string WslPath { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WSL", "wsl.exe");

    /// <summary>What the installed WSL is, and the sentence the host writes about it.</summary>
    public sealed record Result(WslRelease.Match Match, string Message);

    /// <summary>Reads the installed version and compares it with the tested release.</summary>
    public static async Task<Result> RunAsync(CancellationToken cancel = default)
    {
        var tested = WslRelease.Tested;
        if (!File.Exists(WslPath))
            return new Result(WslRelease.Match.Unknown, $"WSL is not installed. The install puts {tested} on this machine (dist/wsl-install.ps1).");
        var output = await WslcCommand.RunAsync(WslPath, ["--version"], TimeSpan.FromSeconds(30), cancel);
        // wsl.exe writes UTF-16: read as UTF-8 each letter has a zero byte after it
        var match = output.TimedOut ? WslRelease.Match.Unknown : WslRelease.Compare(output.Output);
        return new Result(match, match switch
        {
            WslRelease.Match.Tested => $"{tested} is installed.",
            WslRelease.Match.Newer => $"A later WSL than the tested {tested} is installed; the suite has not been run on it.",
            WslRelease.Match.Older => $"An older WSL than the tested {tested} is installed; the install replaces it with the tested release (dist/wsl-install.ps1).",
            _ => output.TimedOut ? "wsl.exe --version did not end within 30 seconds." : $"WSL's version could not be read from: {output.Output.Trim()}",
        });
    }
}
