using System.Security.Cryptography;
using DbDataKit.Apps.Bundling;

namespace DbDataKit.Apps.Bundling.Tests;

/// <summary>Finding the pinned Bun (plan 26, AP23): nothing here runs Bun, so the tests do not depend on it being installed, and every rule is given its inputs instead of reading the machine.</summary>
public sealed class BunLocatorTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "bunloc-" + Guid.NewGuid().ToString("N")[..8]);

    public BunLocatorTests() => Directory.CreateDirectory(root);

    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    private string Fake(string relative, string content)
    {
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static string Sha(string content) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)));

    [Fact]
    public void When_bun_is_missing_the_message_names_the_pin_its_version_and_the_script_that_fetches_it()
    {
        Fake("bun.pin", "VERSION=9.9.9\n");
        var empty = Path.Combine(root, "empty");
        Directory.CreateDirectory(empty);
        var found = BunLocator.Locate(environment: _ => null, startFolders: [Path.Combine(root, "work")], path: empty, rid: "linux-x64");

        Assert.False(found.Found);
        Assert.Contains("bun.pin", found.Problem);
        Assert.Contains("9.9.9", found.Problem);
        Assert.Contains("scripts/fetch-bun.sh", found.Problem);
        Assert.Contains(BunLocator.EnvironmentVariable, found.Problem);
    }

    [Fact]
    public void A_bun_is_identified_by_its_hash_with_the_version_the_pin_records_and_another_program_has_no_known_version()
    {
        var pinned = Fake(".bun/linux-x64/bun", "the program");
        Fake("bun.pin", $"VERSION=1.3.14\nBIN_SHA256_linux_x64={Sha("the program")}\n");
        var elsewhere = Path.Combine(root, "elsewhere");
        Directory.CreateDirectory(elsewhere);

        var known = BunLocator.Identify(pinned, [elsewhere]);
        Assert.Equal(("1.3.14", Sha("the program"), Path.Combine(root, "bun.pin")), (known.Version, known.Sha256, known.Pin));
        Assert.Equal($"Bun 1.3.14 (SHA-256 {Sha("the program")}, the program {Path.Combine(root, "bun.pin")} records) at {pinned}, found by .bun.", known.Describe(".bun"));

        var other = Fake("elsewhere/bin/bun", "another program");
        var unknown = BunLocator.Identify(other, [elsewhere]);
        Assert.Null(unknown.Version);
        Assert.Equal(Sha("another program"), unknown.Sha256);
        Assert.Contains("no bun.pin records this program, so its version is not known", unknown.Describe());
    }

    [Fact]
    public void A_bun_named_by_the_caller_or_the_environment_comes_first_and_a_missing_one_is_said_so()
    {
        var named = Fake("mine/bun", "x");
        Assert.Equal(named, BunLocator.Locate(named, _ => null, [root], "", "linux-x64").Path);
        Assert.Contains("--bun", BunLocator.Locate(Path.Combine(root, "nope"), _ => null, [root], "", "linux-x64").Problem);
        var viaEnvironment = BunLocator.Locate(null, name => name == BunLocator.EnvironmentVariable ? named : null, [root], "", "linux-x64");
        Assert.Equal(named, viaEnvironment.Path);
        Assert.Equal(BunLocator.EnvironmentVariable, viaEnvironment.Source);
        Assert.Contains(BunLocator.EnvironmentVariable, BunLocator.Locate(null, _ => Path.Combine(root, "nope"), [root], "", "linux-x64").Problem);
    }

    [Fact]
    public void The_fetched_bun_is_found_above_the_working_folder_and_checked_against_the_pin_and_a_changed_byte_is_refused()
    {
        Fake(".bun/linux-x64/bun", "the program");
        Fake("bun.pin", $"VERSION=1.0.0\nBIN_SHA256_linux_x64={Sha("the program")}\n");
        var work = Path.Combine(root, "deep", "work");
        Directory.CreateDirectory(work);

        var found = BunLocator.Locate(null, _ => null, [work], "", "linux-x64");
        Assert.True(found.Found);
        Assert.Contains("bun.pin", found.Source);

        Fake(".bun/linux-x64/bun", "the program, changed");
        var refused = BunLocator.Locate(null, _ => null, [work], "", "linux-x64");
        Assert.False(refused.Found);
        Assert.Contains("does not match", refused.Problem);
        Assert.Contains("scripts/fetch-bun.sh", refused.Problem);
    }

    [Fact]
    public void A_bun_on_the_path_is_the_last_resort()
    {
        var onPath = Fake("tools/" + (OperatingSystem.IsWindows() ? "bun.exe" : "bun"), "x");
        var found = BunLocator.Locate(null, _ => null, [Path.Combine(root, "work")], Path.GetDirectoryName(onPath), OperatingSystem.IsWindows() ? "win-x64" : "linux-x64", Path.Combine(root, "program"));
        Assert.Equal(onPath, found.Path);
        Assert.Equal("PATH", found.Source);
    }

    [Fact]
    public void The_bun_a_release_package_carries_beside_the_program_comes_before_a_checkout_and_the_path_but_after_a_named_one()
    {
        var own = Fake("program/bun/bun", "the program");
        Fake(".bun/linux-x64/bun", "the program");
        var onPath = Fake("tools/bun", "x");
        var found = BunLocator.Locate(null, _ => null, [root], Path.GetDirectoryName(onPath), "linux-x64", Path.Combine(root, "program"));
        Assert.Equal((own, BunLocator.ProgramFolderSource), (found.Path, found.Source));

        var named = Fake("mine/bun", "y");
        Assert.Equal(named, BunLocator.Locate(named, _ => null, [root], Path.GetDirectoryName(onPath), "linux-x64", Path.Combine(root, "program")).Path);
    }

    private static BunPin Pin(string program) => BunPin.Parse($"# a comment\nVERSION=1.3.14\nBIN_SHA256_linux_x64={Sha(program)}\n", "test.pin");

    [Fact]
    public void A_bun_on_the_path_with_another_hash_is_refused_naming_its_path_how_it_was_found_and_its_hash()
    {
        var onPath = Fake("tools/bun", "bun 1.2");
        var found = BunLocator.Locate(null, _ => null, [Path.Combine(root, "work")], Path.GetDirectoryName(onPath), "linux-x64", Path.Combine(root, "program"));

        var check = BunLocator.Check(found, [], Pin("the pinned program"), "linux-x64");

        Assert.False(check.Usable);
        Assert.Contains(onPath, check.Problem);
        Assert.Contains("found by PATH", check.Problem);
        Assert.Contains(Sha("bun 1.2"), check.Problem);
        Assert.Contains($"not the Bun 1.3.14 that test.pin records for this platform (SHA-256 {Sha("the pinned program")})", check.Problem);
        Assert.Contains("apps.allowedBunSha256", check.Problem);
    }

    [Fact]
    public void Every_source_is_checked_the_pinned_program_passes_and_an_allowed_hash_passes_labelled_as_allowed()
    {
        var pin = Pin("the pinned program");
        var named = Fake("mine/bun", "the pinned program");
        var pinned = BunLocator.Check(BunLocator.Locate(named, _ => null, [root], "", "linux-x64"), [], pin, "linux-x64");
        Assert.True(pinned.Usable);
        Assert.Equal((true, false, "1.3.14"), (pinned.Pinned, pinned.AllowedBySetting, pinned.Identity!.Version));
        Assert.StartsWith("Bun 1.3.14 (SHA-256 " + Sha("the pinned program"), pinned.Describe());

        // the variable and the program's own folder are checked as the path is
        var other = Fake("other/bun", "another build of bun");
        Assert.False(BunLocator.Check(BunLocator.Locate(null, n => n == BunLocator.EnvironmentVariable ? other : null, [root], "", "linux-x64"), [], pin, "linux-x64").Usable);
        Fake("program/bun/bun", "another build of bun");
        var own = BunLocator.Check(BunLocator.Locate(null, _ => null, [root], "", "linux-x64", Path.Combine(root, "program")), [], pin, "linux-x64");
        Assert.Contains(BunLocator.ProgramFolderSource, own.Problem);

        // an administrator allows that program by its hash (in any letter case): it runs, and its record says it is not the pinned Bun and which setting allowed it
        var allowed = BunLocator.Check(BunLocator.Locate(other, _ => null, [root], "", "linux-x64"), [Sha("another build of bun").ToUpperInvariant()], pin, "linux-x64");
        Assert.True(allowed.Usable);
        Assert.Equal((false, true), (allowed.Pinned, allowed.AllowedBySetting));
        Assert.Contains($"Bun at {other} (SHA-256 {Sha("another build of bun")}), allowed by apps.allowedBunSha256: it is not the pinned Bun", allowed.Describe());
        Assert.EndsWith("found by --bun.", allowed.Describe());
    }

    [Fact]
    public void A_pin_with_no_program_for_this_platform_refuses_every_bun_and_says_so()
    {
        var named = Fake("mine/bun", "x");
        var check = BunLocator.Check(BunLocator.Locate(named, _ => null, [root], "", "linux-x64"), [], Pin("x"), "osx-x64");
        Assert.Contains("test.pin records no Bun for this platform (osx-x64)", check.Problem);
    }

    [Fact]
    public void Nothing_found_keeps_the_locators_own_problem()
    {
        var missing = BunLocator.Locate(Path.Combine(root, "nope"), _ => null, [root], "", "linux-x64");
        Assert.Equal(missing.Problem, BunLocator.Check(missing).Problem);
    }

    [Fact]
    public void The_built_in_pin_is_the_repositorys_bun_pin()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "bun.pin");
        for (var folder = AppContext.BaseDirectory; !File.Exists(file); folder = Path.GetDirectoryName(folder)!) file = Path.Combine(Path.GetDirectoryName(folder)!, "bun.pin");
        var repository = BunPin.Load(file);
        Assert.Equal(repository.Version, BunPin.BuiltIn.Version);
        foreach (var rid in new[] { "linux-x64", "linux-arm64", "win-x64", "osx-arm64", "osx-x64" })
        {
            Assert.Matches("^[0-9a-f]{64}$", BunPin.BuiltIn.ProgramSha256(rid));
            Assert.Equal(repository.ProgramSha256(rid), BunPin.BuiltIn.ProgramSha256(rid));
        }
        Assert.Equal(BunPin.BuiltInSource, BunPin.BuiltIn.Source);
    }

    [Fact]
    public async Task An_offline_build_installs_nothing_and_refuses_a_source_whose_packages_are_not_already_there()
    {
        var source = Path.Combine(root, "app");
        Directory.CreateDirectory(Path.Combine(source, "src"));
        File.WriteAllText(Path.Combine(source, "src", "main.ts"), "export {}");
        File.WriteAllText(Path.Combine(source, "package.json"), "{\"dependencies\":{\"left-pad\":\"1.3.0\"}}");

        // the bundler program does not exist: the refusal comes before anything is started
        var result = await new BunAppBundler(Path.Combine(root, "no-such-bun")).BundleAsync(new AppBundleRequest(source, "src/main.ts", Path.Combine(root, "out"), Offline: true));

        Assert.False(result.Succeeded);
        Assert.Contains("offline", result.Diagnostics[0].Message);
        Assert.Contains("node_modules", result.Diagnostics[0].Message);
    }
}
