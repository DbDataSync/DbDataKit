using DbDataGateway.Server.Hosting;
using Microsoft.Extensions.Configuration;

namespace DbDataGateway.Server.Configuration;

/// <summary>
/// Where the gateway's own settings live (plan 13, P01): the <c>config</c> directory inside the data directory (<c>%ProgramData%\DbDataKit\gateway</c> by default), so replacing the
/// program files never touches them, and a git repository can track it. <c>server.yaml</c> holds the server's settings, <c>gateway/</c> the client authentication, <c>connections/</c> one
/// data source per file (see <see cref="GatewayConfigDirectorySource"/>). Environment variables and the command line override the files. Nothing is shipped in the data directory: defaults
/// are in <see cref="GatewayOptions"/>, and <c>config.example/</c> beside the executable shows every option.
/// </summary>
public static class GatewayConfigFile
{
    /// <summary>The prefix of the environment variables that are the gateway's settings (plan 33 section 6c): <c>DBDATAKIT_Gateway__Management__Port</c> is <c>Gateway:Management:Port</c>. The other <c>DBDATAKIT_*</c> variables (<c>DBDATAKIT_DATA</c>, <c>DBDATAKIT_STATE_*</c>, <c>DBDATAKIT_URL</c>) become top-level keys that are not under <c>Gateway</c>, which the strict binder never sees.</summary>
    public const string EnvironmentPrefix = "DBDATAKIT_";

    public const string DirectoryName = "config";
    public const string ServerFileName = "server.yaml";

    /// <summary>What the server writes at its first start on a data directory with no <c>config</c> folder: only the schema version.</summary>
    public const string Starter = "schemaVersion: 2\n";

    public static string DirectoryIn(string dataDirectory) => Path.Combine(dataDirectory, DirectoryName);

    /// <summary>
    /// Files of earlier releases that the Gateway no longer reads, found where those releases kept them: a <c>semantic-models</c> folder in a data
    /// folder (published models are in the state database), a <c>*.pfx.pwd</c> password file beside a certificate in a data folder (the password of the
    /// self-signed certificate is in the secret store), and an <c>appsettings*.json</c> in a data folder, its <c>config</c> folder or beside the executable
    /// (the settings are the YAML files of the <c>config</c> folder). The start logs each one, so a stale file is easy to spot.
    /// </summary>
    public static IReadOnlyList<string> IgnoredFiles(IEnumerable<string> dataFolders, string programDirectory)
    {
        var folders = dataFolders.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal).ToList();
        var found = new List<string>();
        foreach (var data in folders)
        {
            if (Directory.Exists(Path.Combine(data, "semantic-models"))) found.Add(Path.Combine(data, "semantic-models"));
            if (Directory.Exists(data)) found.AddRange(Directory.EnumerateFiles(data, "*.pfx.pwd").Order(StringComparer.Ordinal));
        }
        foreach (var folder in folders.SelectMany(d => new[] { d, DirectoryIn(d) }).Append(Path.GetFullPath(programDirectory)).Distinct(StringComparer.Ordinal))
            if (Directory.Exists(folder))
                found.AddRange(Directory.EnumerateFiles(folder, "appsettings*.json").Order(StringComparer.Ordinal));
        return found;
    }

    /// <summary>The path of <c>server.yaml</c> for this data directory.</summary>
    public static string PathIn(string dataDirectory) => Path.Combine(DirectoryIn(dataDirectory), ServerFileName);

    /// <summary>
    /// The data directory, known before any file is read (the files live in it, so a file cannot say where it is): <c>--repo &lt;folder&gt;</c> on the
    /// command line, else <c>Gateway:DataDirectory</c> from the command line or <c>DBDATAKIT_</c>/plain environment variables, else the default.
    /// </summary>
    public static string ResolveDataDirectory(IEnumerable<string>? args = null)
    {
        if (RepoOption(args) is { } repo) return Path.GetFullPath(repo);
        string? configured = null;
        try
        {
            var early = new ConfigurationBuilder()
                .AddEnvironmentVariables()
                .AddCommandLine((args ?? []).ToArray())
                .AddEnvironmentVariables(EnvironmentPrefix)
                .Build();
            configured = early["Gateway:DataDirectory"];
        }
        catch (FormatException)
        {
            // An unreadable command line is reported, with the rest of the configuration problems, by the real builder.
        }

        return GatewayHost.ResolveHostDirectory(new GatewayOptions { DataDirectory = configured });
    }

    /// <summary>The folder <c>--repo &lt;folder&gt;</c> or <c>--repo=&lt;folder&gt;</c> names (the last one when it is given twice), or null when the command line has none or it has no value.</summary>
    public static string? RepoOption(IEnumerable<string>? args)
    {
        var list = (args ?? []).ToList();
        string? repo = null;
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].StartsWith("--repo=", StringComparison.Ordinal)) repo = list[i]["--repo=".Length..] is { Length: > 0 } v ? v : null;
            else if (list[i] == "--repo") repo = i + 1 < list.Count && !list[i + 1].StartsWith("--", StringComparison.Ordinal) && list[i + 1].Length > 0 ? list[++i] : null;
        }
        return repo;
    }

    /// <summary>
    /// The arguments of <c>server run</c> with <c>--repo &lt;folder&gt;</c> written as the setting <c>--Gateway:DataDirectory=&lt;full path&gt;</c>, so the data folder
    /// is named the same way as for the Gateway's other commands and every server's <c>server run</c>, while the host and the settings read it as the setting.
    /// The setting goes last, so <c>--repo</c> wins over a <c>--Gateway:DataDirectory</c> also given. Null when <c>--repo</c> has no folder after it.
    /// </summary>
    public static string[]? RepoAsDataDirectory(string[] args)
    {
        if (!args.Any(a => a == "--repo" || a.StartsWith("--repo=", StringComparison.Ordinal))) return args;
        if (RepoOption(args) is not { } repo) return null;
        var rest = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--repo") { if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) i++; continue; }
            if (args[i].StartsWith("--repo=", StringComparison.Ordinal)) continue;
            rest.Add(args[i]);
        }
        rest.Add($"--Gateway:DataDirectory={Path.GetFullPath(repo)}");
        return [.. rest];
    }

    /// <summary>
    /// The environment variable that sets <c>startup.skip_folder_permissions_check</c> to true (<c>DBDATAKIT_Gateway__Startup__skip_folder_permissions_check</c>,
    /// or the same without the prefix), or null when none does. The folder step reads it before the settings are loaded, as it reads the data directory.
    /// </summary>
    public static string? SkipFolderPermissionsVariable(System.Collections.IDictionary? variables = null)
    {
        // configuration keys match without case, so the variable does too
        var key = $"Gateway__Startup__{DbDataKit.Hosting.Startup.FolderPermissions.Key}";
        foreach (System.Collections.DictionaryEntry variable in variables ?? Environment.GetEnvironmentVariables())
        {
            if (variable.Key is not string name) continue;
            if (!string.Equals(name, EnvironmentPrefix + key, StringComparison.OrdinalIgnoreCase) && !string.Equals(name, key, StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals((variable.Value as string)?.Trim(), "true", StringComparison.OrdinalIgnoreCase)) return name;
        }
        return null;
    }

    /// <summary>
    /// The message for a configuration folder that an earlier release made a git repository of (its <c>.git</c> folder), or null when it is none. The
    /// console's configuration repository keeps the Gateway's configuration and its history now; the old repository is not read and not converted, so
    /// the server stops until its <c>.git</c> folder is deleted. Design: DbDataKit/README.md#the-servers-configuration
    /// </summary>
    public static string? EarlierRepositoryMessage(string dataDirectory)
    {
        var git = Path.Combine(DirectoryIn(dataDirectory), ".git");
        if (!Directory.Exists(git) && !File.Exists(git)) return null;
        return $"'{git}' is the configuration history of an earlier release, which this release does not read: the console keeps the Gateway's " +
               "configuration and its history now. Delete that .git folder (copy it elsewhere first to keep the old history), then start the Gateway again.";
    }

    /// <summary>
    /// Adds the configuration directory to a builder that already has the host's sources, then the environment variables and the command line again so they still win.
    /// </summary>
    public static void AddDataDirectory(IConfigurationBuilder configuration, string dataDirectory, string[] args)
    {
        configuration.Add(new GatewayConfigDirectorySource(DirectoryIn(dataDirectory)));
        // the state database the install's variables name (DBDATAKIT_STATE_GATEWAY_*, else DBDATAKIT_STATE_*) is above the file and below the Gateway's own spellings
        configuration.Add(new SuiteStateConfigurationSource());
        // lowest first, as the README says: the files, the plain variables, the DBDATAKIT_ ones, the command line (plan 29b C07: the flag wins)
        configuration.AddEnvironmentVariables();
        configuration.AddEnvironmentVariables(EnvironmentPrefix);
        configuration.AddCommandLine(args);
    }

    /// <summary>Writes <see cref="Starter"/> when the data directory has no <c>server.yaml</c> yet. True when it wrote one.</summary>
    public static bool EnsureStarter(string dataDirectory)
    {
        string path = PathIn(dataDirectory);
        if (File.Exists(path)) return false;
        Directory.CreateDirectory(DirectoryIn(dataDirectory));
        File.WriteAllText(path, Starter);
        return true;
    }
}
