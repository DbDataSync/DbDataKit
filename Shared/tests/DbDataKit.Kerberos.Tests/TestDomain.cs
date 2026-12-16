using System.Diagnostics;

namespace DbDataKit.Kerberos.Tests;

/// <summary>
/// testenv's test domain (the profile <c>samba-ad</c>, docs/testing-environment.md, "The test domain (Samba AD)") and MIT's Kerberos tools. Without
/// them a test is skipped, naming what to start or install; with <see cref="RequireVariable"/> set to <c>true</c>, as the CI job that starts the
/// domain sets it, a missing one fails the test.
/// </summary>
internal static class TestDomain
{
    public const string RequireVariable = "DBDATAKIT_TEST_REQUIRE_SAMBA_AD";

    public static bool Required => Environment.GetEnvironmentVariable(RequireVariable) is "true";

    /// <summary>The variable <c>DBDATAKIT_TEST_SAMBA_AD_&lt;suffix&gt;</c> (from <c>eval "$(testenv/testenv.sh env)"</c>).</summary>
    public static string Variable(string suffix)
    {
        var name = "DBDATAKIT_TEST_SAMBA_AD_" + suffix;
        var value = Environment.GetEnvironmentVariable(name);
        if (!string.IsNullOrEmpty(value)) return value;
        var start = $"start the test domain (testenv/testenv.sh up samba-ad) and set its variables (eval \"$(testenv/testenv.sh env)\"): {name} is not set";
        if (Required) throw new InvalidOperationException($"{RequireVariable}=true, so the test domain is required: {start}.");
        Assert.Skip(start);
        return "";
    }

    public static string Realm => Variable("REALM");
    public static string Domain => Variable("DOMAIN");
    public static string Kdc => Variable("KDC");
    public static string ServiceAccount => Variable("SERVICE_ACCOUNT");
    public static string SpnHost => Variable("SPN_HOST");
    public static string User => Variable("USER");
    public static string Password => Variable("PASSWORD");
}

/// <summary>MIT's kinit, klist and ktutil (Debian and Ubuntu: krb5-user), the reference a keytab is checked against.</summary>
internal static class MitTools
{
    public static void Require(params string[] programs)
    {
        var missing = programs.Where(p => Which(p) is null).ToList();
        if (OperatingSystem.IsLinux() && missing.Count == 0) return;
        var why = OperatingSystem.IsLinux() ? $"MIT Kerberos ({string.Join(", ", missing)}) is not installed: apt-get install krb5-user" : "MIT Kerberos's tools are checked on Linux";
        if (TestDomain.Required && OperatingSystem.IsLinux()) throw new InvalidOperationException($"{TestDomain.RequireVariable}=true, so MIT's tools are required: {why}.");
        Assert.Skip(why);
    }

    private static string? Which(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(d => Path.Combine(d, program)).FirstOrDefault(File.Exists);

    public static string Run(string program, string arguments, string? input, IReadOnlyDictionary<string, string>? environment = null, bool check = true) =>
        RunWithExit(program, arguments, input, environment, check).Output;

    public static (int Exit, string Output) RunWithExit(string program, string arguments, string? input, IReadOnlyDictionary<string, string>? environment = null, bool check = true)
    {
        var start = new ProcessStartInfo(program, arguments) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var (key, value) in environment ?? new Dictionary<string, string>()) start.Environment[key] = value;
        using var process = Process.Start(start)!;
        if (input is not null) process.StandardInput.Write(input);
        process.StandardInput.Close();
        var stderr = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd() + stderr.Result;
        process.WaitForExit();
        if (check) Assert.True(process.ExitCode == 0, $"{program} {arguments} exited {process.ExitCode}: {output}");
        return (process.ExitCode, output);
    }
}
