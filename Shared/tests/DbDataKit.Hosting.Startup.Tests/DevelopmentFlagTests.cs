namespace DbDataKit.Hosting.Startup.Tests;

/// <summary>
/// The development flag (<c>server run --development</c>) is refused at the folder step, naming the flag, when a listener is not on a loopback address or
/// the process runs under a service manager; a server with only loopback listeners, started from a shell, keeps it.
/// </summary>
public sealed class DevelopmentFlagTests
{
    [Theory]
    [InlineData("https://127.0.0.1:7800")]
    [InlineData("https://127.0.0.2:7800")]
    [InlineData("https://[::1]:7800")]
    [InlineData("https://localhost:7800")]
    public void A_loopback_listener_from_a_shell_keeps_the_flag(string listen)
    {
        Assert.True(DevelopmentFlag.IsLoopback(new Uri(listen)));
        Assert.Null(DevelopmentFlag.Refusal([new Uri("https://127.0.0.1:7801"), new Uri(listen)], service: null));
    }

    [Theory]
    [InlineData("https://0.0.0.0:7820")]
    [InlineData("https://[::]:7820")]
    [InlineData("https://192.168.1.5:7820")]
    [InlineData("https://console.example:7820")]
    [InlineData("http://0.0.0.0:7801")]
    public void A_listener_that_is_not_loopback_refuses_the_flag_at_the_folder_step_naming_it_and_the_listener(string listen)
    {
        var refusal = DevelopmentFlag.Refusal([new Uri("https://127.0.0.1:7800"), new Uri(listen)], service: null);

        Assert.NotNull(refusal);
        Assert.Equal(StartupStep.Folder, refusal.Step);
        Assert.Contains($"{new Uri(listen).GetLeftPart(UriPartial.Authority)}, which is not a loopback address", refusal.Message);
        Assert.Contains("--development", refusal.Message);
        Assert.Contains(refusal.Facts, f => f is { Label: "Flag", Value: "--development" });
        Assert.Contains(refusal.Facts, f => f.Label == "Listener");
        Assert.Throws<StartupStepException>(() => DevelopmentFlag.Check([new Uri(listen)], service: null));
    }

    [Fact]
    public void A_server_under_a_service_manager_refuses_the_flag_even_on_loopback()
    {
        var refusal = DevelopmentFlag.Refusal([new Uri("https://127.0.0.1:7800")], service: "a systemd unit");

        Assert.NotNull(refusal);
        Assert.Contains("The server runs as a systemd unit.", refusal.Message);
        Assert.Contains(refusal.Facts, f => f is { Label: "Runs as", Value: "a systemd unit" });
    }
}
