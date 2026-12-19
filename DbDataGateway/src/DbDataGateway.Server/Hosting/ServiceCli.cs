using DbDataKit.Jobs.Api;
using DbDataKit.State;
using DbDataKit.Hosting.Cli;
using DbDataKit.Hosting.Startup;
using DbDataKit.Hosting.Systemd;
using DbDataKit.Hosting.WindowsService;
using DbDataKit.Security.Acl;
using DbDataGateway.Server.Configuration;

namespace DbDataGateway.Server.Hosting;

/// <summary>What the service verbs act on. Tests substitute fakes; <see cref="Real"/> is the machine.</summary>
public sealed class ServiceCliEnvironment
{
    public required IServiceControlManager Scm { get; init; }

    public required IAclService Acl { get; init; }

    public required IElevationChecker Elevation { get; init; }

    public required IConsole Console { get; init; }

    public required string BinaryPath { get; init; }

    /// <summary>Data directory when <c>--data-dir</c> is not given (from the settings files and DBDATAKIT_ variables).</summary>
    public required Func<string> DefaultDataDirectory { get; init; }

    public bool IsWindows { get; init; } = OperatingSystem.IsWindows();

    /// <summary>Maps the service account to the SIDs the directory ACLs are written for.</summary>
    public Func<ServiceAccount, IPrincipalResolver> PrincipalResolver { get; init; } = account => new WindowsPrincipalResolver(account);

    public static ServiceCliEnvironment Real(IConsole? console = null) => new()
    {
        Scm = OperatingSystem.IsWindows() ? new WindowsServiceControlManager() : new InMemoryServiceControlManager(),
        Acl = new FileSystemAclService(),
        Elevation = new ElevationDetector(),
        Console = console ?? new SystemConsole(),
        BinaryPath = Environment.ProcessPath ?? "",
        DefaultDataDirectory = () => GatewayHost.ResolveHostDirectory(GatewayConfiguration.LoadOptions()),
    };
}

/// <summary>
/// <c>dbdatakit-gateway service install|uninstall|start|stop|restart|status|check|unit</c> on top of the shared service
/// command (SCM API, no sc.exe). <c>install</c> and <c>uninstall</c> keep working as top-level verbs.
/// <para>
/// The service runs as the virtual account <c>NT SERVICE\DbDataGateway</c> unless <c>--account</c> says otherwise
/// (LocalSystem needs <c>--allow-localsystem</c>). The shared command asks for the password of an account that needs one, or reads it when it is
/// piped; a password is never an argument.
/// </para>
/// </summary>
public static class ServiceCli
{
    /// <summary>The display name and description of the Windows service and the systemd unit, as the suite's table spells them (<see cref="SuiteServices.Gateway"/>).</summary>
    public static readonly string DisplayName = SuiteServices.Gateway.DisplayName;
    public static readonly string Description = SuiteServices.Gateway.Description;

    public const string Usage = """
        Usage: dbdatakit-gateway service <install|uninstall|start|stop|restart|status|check|unit> [options]
          install   [--name N] [--account virtual|DOMAIN\user|DOMAIN\gmsa$] [--allow-localsystem]
                    [--data-dir PATH] [--skip-folder-permissions-check] [--dry-run]
                    Register the Windows service (run elevated). Default account: NT SERVICE\<name>.
                    A DOMAIN\user account's password is asked for without echo, or read from standard input when piped.
          uninstall [--name N]            Stop and remove the service
          start|stop|restart|status|check [--name N]
          unit      (or --systemd) [--name N] [--exec /path/to/dbdatakit-gateway]
                                          Print a hardened systemd unit
        """;

    public static int Run(string[] args, ServiceCliEnvironment env) => RunAsync(args, env).GetAwaiter().GetResult();

    public static async Task<int> RunAsync(string[] args, ServiceCliEnvironment env)
    {
        var console = env.Console;
        ExtractedArgs extracted;
        try
        {
            extracted = Extract(args);
        }
        catch (ArgumentException ex)
        {
            console.Error.WriteLine(ex.Message);
            return ExitCodes.Usage;
        }

        string verb = extracted.Verb ?? "";
        if (verb == "unit" || extracted.Systemd) return Unit(env, extracted);
        if (verb is not ("install" or "uninstall" or "start" or "stop" or "restart" or "status" or "check"))
        {
            console.Error.WriteLine(Usage);
            return ExitCodes.Usage;
        }

        if (!env.IsWindows)
        {
            console.Error.WriteLine("Service management is only available on Windows. On Linux use 'service unit' (systemd) or Docker.");
            return ExitCodes.Failure;
        }

        if (verb == "install" && Path.GetFileNameWithoutExtension(env.BinaryPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            console.Error.WriteLine("Run the service command from dbdatakit-gateway.exe (not 'dotnet dbdatakit-gateway.dll'): the service registers the executable it is started from.");
            return ExitCodes.Failure;
        }

        if (verb == "install" && RenamedFrom.OldService(env.Scm) is { } renamed)
        {
            console.Error.WriteLine(renamed);
            return ExitCodes.Failure;
        }

        if (extracted.Retired is { } retired)
        {
            console.Error.WriteLine($"service {verb} does not take {retired}: a password is never an argument, a variable or a file. The account's password is asked for without echo, or read from standard input when it is piped in.");
            return ExitCodes.Usage;
        }

        var forwarded = extracted.Rest.ToList();
        string name = extracted.Name ?? GatewayHost.RegistrationName;
        string dataDirectory = ReadOption(forwarded, "--data-dir") is { } d ? Path.GetFullPath(d) : env.DefaultDataDirectory();
        if (ReadOption(forwarded, "--data-dir") is not null) ReplaceOption(forwarded, "--data-dir", dataDirectory);

        var context = Context(name, env.BinaryPath, dataDirectory, env.PrincipalResolver);
        var command = new ServiceCommand(context, env.Scm, env.Acl, env.Elevation, null, true);
        int rc = await command.ExecuteAsync([verb, .. forwarded], console);

        if (rc == 0 && verb == "install" && !forwarded.Contains("--dry-run"))
        {
            // the install makes only the data folder; the service writes its settings file there at its first start, as its own account
            console.Out.WriteLine($"Settings: {GatewayConfigFile.PathIn(dataDirectory)}, written by the service at its first start (config.example/ beside {env.BinaryPath} shows every option). Then run: dbdatakit-gateway service start --name {name}");
            console.Out.WriteLine("Open the listening port in the Windows firewall if clients connect from other machines.");
        }

        return rc;
    }

    /// <summary>The shared command's inputs for this product, as the suite's registrations are made (<see cref="SuiteServiceRegistration"/>).</summary>
    public static ServiceCommandContext Context(string name, string binaryPath, string dataDirectory, Func<ServiceAccount, IPrincipalResolver> principals) =>
        SuiteServiceRegistration.Context(SuiteServices.Gateway, binaryPath, dataDirectory, principals, GatewayHost.Version, name);

    private static int Unit(ServiceCliEnvironment env, ExtractedArgs args)
    {
        string name = (args.Name ?? DbDataKit.Hosting.Startup.SuiteServices.Gateway.Program).ToLowerInvariant();
        // On Linux the unit runs the executable it is generated from; elsewhere (a unit written on a Windows
        // machine) --exec gives the path on the target, defaulting to the conventional /opt location.
        string exe = args.Exec ?? (env.BinaryPath.StartsWith('/') ? env.BinaryPath : $"/opt/{DbDataKit.Hosting.Startup.SuiteServices.Gateway.Program}/{DbDataKit.Hosting.Startup.SuiteServices.Gateway.Program}");
        try
        {
            env.Console.Out.Write(SystemdUnitGenerator.Generate(UnitOptions(name, exe)));
            return ExitCodes.Ok;
        }
        catch (ArgumentException ex)
        {
            env.Console.Error.WriteLine(ex.Message);
            return ExitCodes.Usage;
        }
    }

    public static SystemdUnitOptions UnitOptions(string name, string executable) => SuiteServiceRegistration.UnitOptions(SuiteServices.Gateway, executable, name);

    private sealed record ExtractedArgs(string? Verb, string? Name, bool Systemd, string? Exec, string? Retired, List<string> Rest);

    private static ExtractedArgs Extract(string[] args)
    {
        string? verb = null, name = null, retired = null, exec = null;
        bool systemd = false;
        var rest = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            switch (a)
            {
                case "--systemd": systemd = true; break;
                case "--name": name = Next(args, ref i, a); break;
                case "--exec": exec = Next(args, ref i, a); break;
                // a password from an argument, a variable or a file is refused; its value is skipped so it is not taken for the verb
                case "--password" or "--password-secret":
                    retired ??= a;
                    if (i + 1 < args.Length) i++;
                    break;
                case "--password-stdin": retired ??= a; break;
                default:
                    if (a.StartsWith("--name=", StringComparison.Ordinal)) name = a["--name=".Length..];
                    else if (a.StartsWith("--password=", StringComparison.Ordinal) || a.StartsWith("--password-secret=", StringComparison.Ordinal)) retired ??= a[..a.IndexOf('=')];
                    else if (!a.StartsWith("--", StringComparison.Ordinal) && verb is null) verb = a.ToLowerInvariant();
                    else rest.Add(a);
                    break;
            }
        }

        return new ExtractedArgs(verb, name, systemd, exec, retired, rest);
    }

    private static string Next(string[] args, ref int i, string option) =>
        i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Option {option} needs a value.");

    private static string? ReadOption(List<string> args, string name)
    {
        int i = args.IndexOf(name);
        return i >= 0 && i + 1 < args.Count ? args[i + 1] : null;
    }

    private static void ReplaceOption(List<string> args, string name, string value) => args[args.IndexOf(name) + 1] = value;
}

/// <summary>Reads the gateway's own settings the way the host does, for commands that run without starting it.</summary>
public static class GatewayConfiguration
{
    private static IConfigurationRoot Build(string? dataDirectory) =>
        // The same layers as the host: the data directory's config folder, the suite's state variables, then the environment.
        new ConfigurationBuilder()
            .Add(new GatewayConfigDirectorySource(GatewayConfigFile.DirectoryIn(dataDirectory ?? GatewayConfigFile.ResolveDataDirectory())))
            .Add(new SuiteStateConfigurationSource())
            .AddEnvironmentVariables(GatewayConfigFile.EnvironmentPrefix)
            .Build();

    /// <summary>The options. A state section with a key of the earlier release, or a setting that is not one, stops with a message naming the file (<see cref="GatewayConfigException"/>).</summary>
    public static GatewayOptions LoadOptions(string? dataDirectory = null)
    {
        var configuration = Build(dataDirectory);
        // read once and let go: the directory provider watches the folder (an inotify instance on Linux, 128 per user), and a command that read its settings has no use for later changes
        using (configuration as IDisposable)
        {
            _ = GatewayStateConfig.Resolve(configuration);
            var section = configuration.GetSection(GatewayOptions.SectionName);
            var options = section.Get<GatewayOptions>() ?? new GatewayOptions();
            // the stock binder leaves a list empty when its setting is one address written without brackets (`listen: https://0.0.0.0:7821`)
            void Single(string key, List<string> list)
            {
                if (list.Count == 0 && section.GetSection(key) is { Value: { Length: > 0 } one }) list.Add(one);
            }
            Single("FlightSql:Listen", options.FlightSql.Listen);
            Single("Public:Listen", options.Public.Listen);
            Single("Management:Listen", options.Management.Listen);
            Single("Identity:Listen", options.Identity.Listen);
            Single("Apps:Listen", options.Apps.Listen);
            Single("Store:Listen", options.Store.Listen);
            Single("Views:Listen", options.Views.Listen);
            Single("Mcp:Listen", options.Mcp.Listen);
            Single("Rest:Listen", options.Rest.Listen);
            Single("Pgwire:Listen", options.Pgwire.Listen);
            return options;
        }
    }

    /// <summary>The state settings and where each came from (the file, an environment variable, the default), read through the shared reader.</summary>
    public static ResolvedState LoadState(string? dataDirectory = null)
    {
        var configuration = Build(dataDirectory);
        using (configuration as IDisposable) return GatewayStateConfig.Resolve(configuration);
    }
}
