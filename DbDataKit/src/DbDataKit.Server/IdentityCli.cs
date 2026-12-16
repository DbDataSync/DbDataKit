using DbDataKit.Cli;
using DbDataKit.Identity;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;

namespace DbDataKit.Server;

/// <summary>
/// <c>dbdatakit-console identity run|pair|clients|unpair</c> and the shared administration verbs (plan 13a U15, U21): the identity home on its own, the pairing a console administers it through (its screens, through the relay), and what an
/// operator does at the command line when no console answers. <c>--repo</c> names the home's directory
/// (<see cref="IdentityHostSettings.DirectoryVariable"/> by default).
/// </summary>
public static class IdentityCli
{
    public static Noun Noun(Func<string, string?>? environment) => new("identity", "The identity home on its own: who people are and what they may do, for every console and app",
    [
        new Verb("run", "Run the identity home: the OpenID Connect provider and the sign-in, with its own state, behind the firewall if you like", EffectClass.RepoFilesOnly,
            "[--repo <identity directory>] [--listen https://<name>:<port>] [--public-url https://<name>:<port>] [--state-engine sqlserver|postgres --state-connection <connection string>]",
            (args, context) => RunAsync(args, context, environment), DataSchemas.None),
        // a console pairs with the home like any server and administers it through its screens (13a U21): pair, clients, unpair
        .. PairingVerbs.Create(args => new PairingFiles(Path.Combine(DirectoryOf(CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo" }), environment), "server.yaml"))),
        // the rest are the shared administration verbs (the serving layer's home has the same ones, as dbdatakit-gateway identity)
        // the shared state verbs over the home's state, as identity state-show, state-test, state-move ... (plan 29b C07): the home is a server of its own with its own directory and settings
        .. StateVerbs(environment),
        // the shared secret verbs over the home's own store, as identity secret-set, secret-export, secret-key-backup ...: the key that protects its signing keys is there
        .. SecretVerbs(environment),
        .. IdentityVerbs.Admin(new IdentityAdminLocation("[--repo <identity directory>]", parsed => OpenState(parsed, environment), _ => IdentityHostSettings.DefaultListen)),
    ]);

    /// <summary>The shared <c>state</c> verbs over the home's state, named <c>state-&lt;verb&gt;</c> under this noun: the settings come from <c>--engine</c>, the environment and the <c>state:</c> section of <c>server.yaml</c> in the home's directory; the file is <c>state.db</c> there; a signing key a move carries is decrypted with the key in the home's secret store.</summary>
    private static IEnumerable<Verb> StateVerbs(Func<string, string?>? environment)
    {
        var context = new DbDataKit.State.Cli.StateVerbContext(
            ConsoleCli.Program, "the identity home",
            args =>
            {
                var directory = DirectoryOf(args, environment);
                return DbDataKit.State.Cli.StateTarget.From(IdentityHostSettings.ResolveState(directory, environment, args.Get("engine")), Path.Combine(directory, "state.db"), () => IdentityHostState.Secrets(directory, environment), IdentityHostSettings.SettingsFileIn(directory));
            },
            IdentityHomeState.Modules, StateScope.Install, ["engine", "repo"], "[--engine sqlserver|postgres] [--repo <identity directory>]")
        {
            ServerEnginesOnly = true,
            CommandOf = verb => $"dbdatakit-console identity state-{verb}",
            SecretSamplesFor = args => IdentityHostSecrets.Samples(DirectoryOf(args, environment), environment),
        };
        return DbDataKit.State.Cli.StateVerbs.Create(context).Verbs.Select(v => v with { Name = "state-" + v.Name });
    }

    /// <summary>
    /// The shared <c>secret</c> verbs over the home's own store in its directory, named <c>secret-&lt;verb&gt;</c> under this noun, with <c>--repo</c> naming the directory.
    /// The store holds the key that protects the home's signing keys, so its export and its key ring's backup are what bring a restored state back.
    /// Design: docs/configuration.md#the-identity-homes-signing-keys
    /// </summary>
    private static IEnumerable<Verb> SecretVerbs(Func<string, string?>? environment)
    {
        string? directory = null;
        var shared = DbDataKit.Secrets.Cli.SecretNoun.Create(() =>
        {
            var store = ConsoleSecrets.Open(directory ?? IdentityHostSettings.DefaultDirectory(environment), environment);
            return new DbDataKit.Secrets.Cli.SecretCli(new DbDataKit.Secrets.SecretResolverChain([store]), store, store, () => []);
        }, context => DbDataKit.Secrets.Cli.SecretNoun.Captured(context, new DbDataKit.Secrets.Cli.SystemConsole()));
        return shared.Verbs.Select(v => v with
        {
            Name = "secret-" + v.Name,
            Usage = (v.Usage + " [--repo <identity directory>]").Trim(),
            Run = (args, context) =>
            {
                // --repo is this noun's; the rest goes to the shared verb as it is
                var at = Array.IndexOf(args, "--repo");
                directory = at >= 0 && at + 1 < args.Length ? Path.GetFullPath(args[at + 1]) : null;
                return v.Run(at >= 0 && at + 1 < args.Length ? [.. args[..at], .. args[(at + 2)..]] : args, context);
            },
        });
    }

    private static string DirectoryOf(CliArgs parsed, Func<string, string?>? environment) =>
        Path.GetFullPath(parsed.Get("repo") ?? IdentityHostSettings.DefaultDirectory(environment));

    private static StateDatabase OpenState(CliArgs parsed, Func<string, string?>? environment) =>
        IdentityHostState.Open(DirectoryOf(parsed, environment), IdentityHostSettings.StateFrom(environment, directory: DirectoryOf(parsed, environment)), environment);

    private static async Task<int> RunAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo", "listen", "public-url", "web-root", "state-engine", "state-connection" });
        if (parsed.Get("web-root") is not null)
        {
            // a clean break, said so: the home no longer serves the console's screens (13a U21)
            await context.Error.WriteLineAsync("--web-root is gone: the identity home serves no web app of its own any more. Pair a console with it (dbdatakit-console identity pair) and administer it from the console's screens.");
            return CliExit.Usage;
        }
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0)
        {
            await context.Error.WriteLineAsync($"Unexpected: {string.Join(' ', parsed.Unknown.Concat(parsed.Words))}. Usage: identity run [--repo <identity directory>] [--listen https://<name>:<port>] [--public-url https://<name>:<port>] [--state-engine sqlserver|postgres --state-connection <connection string>]");
            return CliExit.Usage;
        }
        if (!Uri.TryCreate(parsed.Get("listen") ?? IdentityHostSettings.DefaultListen, UriKind.Absolute, out var listen) || listen.Scheme != Uri.UriSchemeHttps)
        {
            await context.Error.WriteLineAsync("--listen is an https address, such as https://localhost:7819.");
            return CliExit.Usage;
        }
        Uri? publicUrl = null;
        if (parsed.Get("public-url") is { } given && (!Uri.TryCreate(given, UriKind.Absolute, out publicUrl) || publicUrl.Scheme != Uri.UriSchemeHttps))
        {
            await context.Error.WriteLineAsync("--public-url is the https address every console, app and browser reaches the home at (the token issuer), such as https://identity.example.");
            return CliExit.Usage;
        }
        var directory = DirectoryOf(parsed, environment);
        ResolvedState resolvedState;
        try
        {
            resolvedState = IdentityHostSettings.ResolveState(directory, environment, parsed.Get("state-engine"), parsed.Get("state-connection"));
            ServiceStateEngine.Require(resolvedState.Settings, IdentityHostSettings.ServiceName, "identity home", IdentityHostSettings.SettingsFileIn(directory), resolvedState.Sources.Engine);
        }
        catch (InvalidOperationException ex) { await context.Error.WriteLineAsync(ex.Message); return CliExit.Usage; }
        var settings = new IdentityHostSettings(directory, listen, publicUrl, resolvedState.Sources == StateSources.Defaults ? null : resolvedState.Settings, resolvedState.Sources);
        Directory.CreateDirectory(settings.Directory);
        var app = IdentityHost.Build(settings, ConsoleHost.Certificate(settings.Directory), line => context.Error.WriteLine(line));
        await context.Out.WriteLineAsync($"The identity home is on {listen}; its issuer is {settings.Issuer}. The first administrator redeems the invitation in {Path.Combine(settings.Directory, "FIRST-RUN.txt")}; pair a console to administer it: dbdatakit-console identity pair --max-role admin.");
        await Microsoft.Extensions.Hosting.HostingAbstractionsHostExtensions.RunAsync(app, context.Cancellation);
        return CliExit.Ok;
    }
}
