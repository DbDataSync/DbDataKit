using DbDataGateway.Server.Management;
using DbDataGateway.Server.Tls;
using DbDataKit.Config.Git;
using DbDataKit.Testing.State;
using DbDataKit.Web.Trust;

namespace DbDataGateway.Tests.Config;

/// <summary>
/// The group's host-name list and signature settings are files of the Gateway's configuration folder (<c>gateway/host-names.yaml</c>,
/// <c>gateway/signatures.yaml</c>): they read back what was written, a file that does not read names itself and its line, and what an earlier release kept of
/// them in the group's state is removed at the start and logged.
/// </summary>
public sealed class GatewaySettingsFilesTests : IDisposable
{
    private readonly DirectoryInfo _config = Directory.CreateTempSubdirectory("gateway-settings-");

    public void Dispose()
    {
        try { _config.Delete(recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void The_host_name_list_is_read_back_from_its_file_and_a_wrong_file_names_its_line()
    {
        var list = new HostNameList([new HostNameEntry("data.example.com", "secret:data-cert"), new HostNameEntry("*.apps.example.com")], SignInHost: "data.example.com", DefaultAppHost: "data.example.com", PublicPort: 443);
        var names = new GatewayHostNames(_config.FullName, new LocalConfigCopy(_config.FullName, [""]));
        names.Save(list, new GitAuthor("Ada", "ada@example.com"));

        var read = HostNames.ReadFile(_config.FullName);
        Assert.Equal(list.Names, read.Names);
        Assert.Equal(("data.example.com", "data.example.com", (int?)443), (read.SignInHost, read.DefaultAppHost, read.PublicPort));
        Assert.Contains(new LocalConfigCopy(_config.FullName, [""]).Recorded(), c => c.AuthorName == "Ada" && c.Paths.Contains(HostNames.FileName));

        // a file edited by hand that does not read leaves the last list in use and says why
        File.WriteAllText(names.FilePath, "schema: host-names/1\nnames:\n  - name: 10.0.0.1\n");
        var fresh = new GatewayHostNames(_config.FullName);
        Assert.Empty(fresh.Current().Names);
        Assert.Contains("IP address", fresh.LastProblem);
        Assert.Contains("schema", HostNames.ParseFile("names: []\n", HostNames.FileName).Problem);
        Assert.Contains("(line 1)", HostNames.ParseFile("schema: host-names/2\n", HostNames.FileName).Problem);
    }

    [Fact]
    public void The_signature_settings_are_read_from_their_file_and_a_kind_under_both_lists_is_refused()
    {
        var copy = new LocalConfigCopy(_config.FullName, [""]);
        var settings = new GatewaySignatures(copy);
        Assert.Null(settings.Of("app"));
        Assert.False(settings.TestGroup);

        settings.Set("app", required: true, caller: null);
        settings.Set("data-source", required: false, caller: null);
        settings.SetTestGroup(true, caller: null);
        Assert.Equal("required", settings.Of("app"));
        Assert.Equal("optional", settings.Of("data-source"));
        Assert.True(settings.TestGroup);
        settings.Set("app", required: false, caller: null);
        Assert.Equal("optional", settings.Of("app"));

        Assert.Contains("both", GatewaySignatures.Check("schema: gateway-signatures/1\nrequired:\n  - app\noptional:\n  - app\n", GatewaySignatures.FileName));
        File.WriteAllText(Path.Combine(_config.FullName, GatewaySignatures.FileName), "schema: gateway-signatures/1\nrequired: yes\n");
        var refused = Assert.Throws<DbDataKit.State.Api.DefinitionsRefusalException>(() => settings.Of("app"));
        Assert.Equal(409, refused.Status);
        Assert.Contains(GatewaySignatures.FileName, refused.Message);
    }

    [Fact]
    public void What_an_earlier_release_kept_in_the_state_is_removed_and_logged()
    {
        using var database = TestStateDatabase.Create();
        var state = database.Open([TrustModule.Module]);
        var settings = new GroupSettings(state);
        settings.Put(HostNames.StateSetting, """{"names":[{"name":"old.example.com"}]}""");
        settings.Put("signatures/app", "optional");
        settings.Put("group/mode", "test");
        var log = new List<string>();

        Assert.NotNull(HostNames.DropFromState(settings, log.Add));
        Assert.NotNull(GatewaySignatures.DropFromState(settings, log.Add));
        Assert.Null(settings.Get(HostNames.StateSetting));
        Assert.Null(settings.Get("signatures/app"));
        Assert.Null(settings.Get("group/mode"));
        Assert.Contains(log, l => l.Contains("old.example.com", StringComparison.Ordinal) && l.Contains(HostNames.FileName, StringComparison.Ordinal));
        Assert.Contains(log, l => l.Contains("signatures/app=optional", StringComparison.Ordinal) && l.Contains(GatewaySignatures.FileName, StringComparison.Ordinal));
        Assert.Null(HostNames.DropFromState(settings, log.Add));
    }
}
