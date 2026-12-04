using DbDataKit.Sync.Drivers.Descriptor;
using DbDataKit.Sync.Libraries;
using DbDataSync.Libraries;

namespace DbDataSync.Cli;

/// <summary>
/// <c>dbdatasync driver install|sync|list|uninstall</c>: the drivers of the repository, a <c>driver.yaml</c> descriptor for a new SQL engine (its library
/// installed along the way) or a compiled driver (a <c>driver.csx</c> and its package). The work is <see cref="RepositoryDrivers"/>, which the Workspace's
/// sync projects call too; this class reads the words and prints the outcome.
/// </summary>
public static class DriverCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 1;
        }

        var repoRoot = DbDataSyncRoot.Resolve(args);
        var rest = args[1..];
        try
        {
            return args[0].ToLowerInvariant() switch
            {
                "install" => await InstallAsync(repoRoot, rest),
                "list" => List(repoRoot),
                "uninstall" => Uninstall(repoRoot, rest),
                "sync" => await SyncAsync(repoRoot, rest),
                var other => Unknown(other),
            };
        }
        catch (RepositoryRequestException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    /// <summary>
    /// <c>driver install &lt;id&gt; [--library &lt;name&gt;] --version &lt;v&gt; [--factory-type type] [--from &lt;knownDriverId&gt;] [--display-name name]</c> for a
    /// descriptor, or <c>driver install &lt;id&gt; --kind compiled --package &lt;packageId&gt; --version &lt;v&gt; --driver-type &lt;FQTypeName&gt; [--source feed]</c>
    /// for a compiled driver, whose package is restored into the driver's own <c>lib/</c>: it is private to the driver, not a library another driver or
    /// the state store might also resolve.
    /// </summary>
    private static async Task<int> InstallAsync(string repoRoot, string[] args) =>
        string.Equals(CliOptions.Read(args, "--kind"), RepositoryDrivers.CompiledKind, StringComparison.OrdinalIgnoreCase)
            ? await InstallCompiledAsync(repoRoot, args)
            : await InstallDescriptorAsync(repoRoot, args);

    private static async Task<int> InstallCompiledAsync(string repoRoot, string[] args)
    {
        var ids = Words(args, "--kind", "--package", "--version", "--driver-type", "--source", "--repo");
        var packageId = CliOptions.Read(args, "--package");
        var version = CliOptions.Read(args, "--version");
        var driverType = CliOptions.Read(args, "--driver-type");
        if (ids.Count != 1 || packageId is null || version is null || driverType is null)
        {
            Console.Error.WriteLine(
                "Usage: dbdatasync driver install <id> --kind compiled --package <packageId> --version <v> " +
                "--driver-type <FQTypeName> [--source feed]");
            return 1;
        }

        var result = await RepositoryDrivers.InstallCompiledAsync(repoRoot, ids[0], new PackageRef(packageId, version), driverType, CliOptions.Read(args, "--source"));
        Console.WriteLine($"Installed compiled driver '{result.Id}' ({packageId} {version}) and wrote '{Path.Combine(repoRoot, result.File)}'.");
        return 0;
    }

    /// <summary><c>driver sync &lt;id&gt; [--source feed]</c>: restores what a <c>driver.csx</c> names, for a fresh checkout of the repository (<c>lib/</c> is not tracked) or after a hand edit of a version.</summary>
    private static async Task<int> SyncAsync(string repoRoot, string[] args)
    {
        var ids = Words(args, "--source", "--repo");
        if (ids.Count != 1)
        {
            Console.Error.WriteLine("Usage: dbdatasync driver sync <id> [--source feed]");
            return 1;
        }
        await RepositoryDrivers.SyncAsync(repoRoot, ids[0], CliOptions.Read(args, "--source"));
        Console.WriteLine($"Restored driver '{ids[0]}'.");
        return 0;
    }

    private static async Task<int> InstallDescriptorAsync(string repoRoot, string[] args)
    {
        var ids = Words(args, "--library", "--version", "--factory-type", "--from", "--display-name", "--source", "--repo");
        if (ids.Count != 1)
        {
            Console.Error.WriteLine(
                "Usage: dbdatasync driver install <id> [--library <name>] --version <v> " +
                "[--factory-type type] [--from <knownDriverId>] [--display-name name]");
            return 1;
        }

        var result = await RepositoryDrivers.InstallDescriptorAsync(
            repoRoot, ids[0], CliOptions.Read(args, "--library"), CliOptions.Read(args, "--version"), CliOptions.Read(args, "--from"),
            CliOptions.Read(args, "--display-name"), CliOptions.Read(args, "--factory-type"), CliOptions.Read(args, "--source"));
        if (result.LibraryReused) Console.WriteLine($"Reusing already-installed library '{result.Library}'.");
        Console.WriteLine($"Installed library '{result.Library}' and wrote '{Path.Combine(repoRoot, result.File)}'.");
        Console.WriteLine(CliOptions.Read(args, "--from") is { } template
            ? $"Seeded from the '{template}' template — review before relying on it."
            : "Fill in dialect and typeMap before this driver will do anything useful.");
        return 0;
    }

    private static int List(string repoRoot)
    {
        var drivers = RepositoryDrivers.List(repoRoot);
        if (drivers.Count == 0)
        {
            Console.WriteLine("No drivers installed.");
            return 0;
        }
        foreach (var driver in drivers)
        {
            Console.WriteLine(driver switch
            {
                { Problem: { } problem } => $"{driver.Id}  [FAILED TO PARSE: {problem}]",
                { Kind: RepositoryDrivers.DescriptorKind } => $"{driver.Id}  \"{driver.DisplayName}\"  [descriptor]  library: {driver.Library}",
                _ => $"{driver.Id}  [compiled]  packages: {string.Join(", ", driver.Packages.Select(p => $"{p.Id} {p.Version}"))}",
            });
        }
        return 0;
    }

    private static int Uninstall(string repoRoot, string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: dbdatasync driver uninstall <id>");
            return 1;
        }
        RepositoryDrivers.Uninstall(repoRoot, args[0]);
        Console.WriteLine(
            $"Uninstalled driver '{args[0]}'. Its library is untouched — " +
            "`dbdatasync library uninstall` separately if nothing else needs it.");
        return 0;
    }

    /// <summary>The bare words of <paramref name="args"/>: every <c>--flag value</c> pair of <paramref name="flags"/> taken out, and any other option.</summary>
    private static List<string> Words(string[] args, params string[] flags)
    {
        var result = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (flags.Contains(args[i], StringComparer.OrdinalIgnoreCase))
            {
                i++;
                continue;
            }
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) result.Add(args[i]);
        }
        return result;
    }

    private static int Unknown(string sub)
    {
        Console.Error.WriteLine($"Unknown driver subcommand '{sub}'.");
        PrintUsage();
        return 1;
    }

    private static void PrintUsage()
    {
        Console.Error.WriteLine("""
            Usage:
              dbdatasync driver install <id> [--library <name>] --version <v> [--factory-type type] [--from <knownDriverId>] [--display-name name]
              dbdatasync driver install <id> --kind compiled --package <packageId> --version <v> --driver-type <FQTypeName> [--source feed]
              dbdatasync driver sync <id> [--source feed]
              dbdatasync driver list
              dbdatasync driver uninstall <id>
            """);
    }
}
