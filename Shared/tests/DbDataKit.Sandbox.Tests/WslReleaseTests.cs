namespace DbDataKit.Sandbox.Tests;

/// <summary>The WSL release the suite is tested on, and the comparison of the installed WSL with it.</summary>
public sealed class WslReleaseTests
{
    private static readonly WslRelease Release = new("3.1.0", "wsl.3.1.0.0.x64.msi", "https://example.test/wsl.3.1.0.0.x64.msi", new string('a', 64));

    [Fact]
    public void The_tested_release_is_the_one_dist_wsl_json_names_and_its_msi_file_carries_its_version()
    {
        var tested = WslRelease.Tested;
        Assert.Equal(tested.Version + ".0", tested.AsVersion().ToString(), ignoreCase: false);
        Assert.Contains(tested.Version, tested.Msi, StringComparison.Ordinal);
        Assert.EndsWith(tested.Msi, tested.Url, StringComparison.Ordinal);
        Assert.Matches("^[0-9a-f]{64}$", tested.Sha256);
    }

    [Theory]
    [InlineData("WSL version: 3.1.0.0\r\nKernel version: 6.18.64.2-1\r\n", WslRelease.Match.Tested)]
    [InlineData("WSL version: 3.1.0\n", WslRelease.Match.Tested)]
    [InlineData("WSL version: 3.0.5.0\r\n", WslRelease.Match.Older)]
    [InlineData("WSL version: 3.1.1.0\r\n", WslRelease.Match.Newer)]
    [InlineData("W\0S\0L\0 \0v\0e\0r\0s\0i\0o\0n\0:\0 \03\0.\01\0.\00\0.\00\0\r\0\n\0", WslRelease.Match.Tested)]
    [InlineData("The Windows Subsystem for Linux is not installed.", WslRelease.Match.Unknown)]
    [InlineData("", WslRelease.Match.Unknown)]
    [InlineData(null, WslRelease.Match.Unknown)]
    public void The_installed_version_is_read_from_the_first_line_of_wsl_version(string? output, WslRelease.Match expected) =>
        Assert.Equal(expected, WslRelease.Compare(output, Release));
}
