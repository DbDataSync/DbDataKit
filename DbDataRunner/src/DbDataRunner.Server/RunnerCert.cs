using DbDataKit.Jobs.Api;
using DbDataKit.Runner;
using DbDataKit.State;
using DbDataKit.Runner.Api;
using DbDataKit.Cli;
using DbDataKit.Hosting.Certificates;
using DbDataKit.Hosting.Cli;
using DbDataKit.Hosting.Startup;
using DbDataKit.Hosting.Systemd;
using DbDataKit.Hosting.WindowsService;
using DbDataKit.Security.Acl;

namespace DbDataRunner.Server;

/// <summary>
/// <c>dbdatakit-runner cert show|ensure|check|renew</c>: the server's TLS certificate, in its data directory.
/// </summary>
public static class RunnerCert
{
    /// <summary><c>cert show|ensure|check|renew</c> on the certificate in the server's directory (<c>tls.pfx</c>, self-signed), the shared verbs with <c>--repo</c> to name the directory.</summary>
    public static Noun CertNoun(Func<string, string?>? environment = null) => new("cert", "The server's TLS certificate",
    [
        Cert("show", "The certificate in use; never creates or changes anything", EffectClass.OfflineOnly, environment),
        Cert("ensure", "Create or rotate the managed certificate if needed", EffectClass.RepoFilesOnly, environment),
        Cert("check", "Exit 1 when the certificate is missing or due for rotation", EffectClass.OfflineOnly, environment),
        Cert("renew", "Replace the managed self-signed certificate now", EffectClass.RepoFilesOnly, environment),
    ]);

    private static Verb Cert(string name, string summary, EffectClass effect, Func<string, string?>? environment) =>
        new(name, summary, effect, "[--repo <server directory>]", async (args, context) =>
        {
            var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo" });
            if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0)
            {
                await context.Error.WriteLineAsync($"Usage: cert {name} [--repo <server directory>]");
                return CliExit.Usage;
            }

            var directory = Path.GetFullPath(parsed.Get("repo") ?? RunnerSettings.DefaultDirectory(environment));
            var verb = HostingNouns.Cert(Command(directory, environment)).Verbs.Single(v => v.Name == name);
            return await verb.Run([], context);
        }, DataSchemas.None);

    /// <summary>The shared certificate command over the server's own certificate: the same file, secret and options <see cref="DirectoryCertificate.Load"/> uses.</summary>
    public static CertCommand Command(string serverDirectory, Func<string, string?>? environment = null)
    {
        var (options, secrets, provider) = DirectoryCertificate.Setup(RunnerSettings.VolumeOf(serverDirectory, environment), new RunnerSecretStore(serverDirectory, environment).Open);
        return new CertCommand(options, secrets, provider);
    }
}
