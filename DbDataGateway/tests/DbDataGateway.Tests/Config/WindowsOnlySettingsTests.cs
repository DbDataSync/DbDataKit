namespace DbDataGateway.Tests.Config;

/// <summary>What is Windows-only stays so and says so (plan 33 SC02): on Linux a configuration that asks for it is refused at start, with the setting named.</summary>
public sealed class WindowsOnlySettingsTests
{
    private static string Refusal(string json)
    {
        var load = ConfigTestSupport.LoadJson(json);
        Assert.False(load.Ok, "expected the configuration to be refused");
        return ConfigTestSupport.Format(load);
    }

    [Fact]
    public void An_analysis_services_source_is_refused_on_linux_and_names_the_setting()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Analysis Services is refused off Windows; the Windows run accepts it");
        string text = Refusal("""{ "Gateway": { "Semantic": { "Models": [ { "Catalog": "semantic/sales.yaml", "Ssas": { "ssas_finance": "Data Source=ssas01;Catalog=Finance" } } ] } } }""");
        Assert.Contains("Gateway:Semantic:Models:0:Ssas:ssas_finance", text);
        Assert.Contains("only on Windows", text);
    }

    [Fact]
    public void An_analysis_services_source_read_through_a_joined_proxy_is_accepted_anywhere_and_the_earlier_form_is_refused_naming_the_setting()
    {
        var load = ConfigTestSupport.LoadJson("""{ "Gateway": { "Semantic": { "Models": [ { "Catalog": "semantic/sales.yaml", "Ssas": { "ssas_finance": "proxy=winsrv01;source=finance" } } ] } } }""");
        Assert.True(load.Ok, ConfigTestSupport.Format(load));
        string text = Refusal("""{ "Gateway": { "Semantic": { "Models": [ { "Catalog": "semantic/sales.yaml", "Ssas": { "ssas_finance": "proxy=https://winsrv01:7881;group=windows;source=finance" } } ] } } }""");
        Assert.Contains("Gateway:Semantic:Models:0:Ssas:ssas_finance", text);
        Assert.Contains("`group` is no longer read", text);
    }

    [Fact]
    public void Windows_password_sign_in_is_refused_on_linux_and_names_the_setting()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Windows sign-in is refused off Windows; the Windows run accepts it");
        string text = Refusal("""{ "Gateway": { "Auth": { "Windows": true } } }""");
        Assert.Contains("Gateway:Auth:Windows", text);
        Assert.Contains("only on Windows", text);
    }
}
