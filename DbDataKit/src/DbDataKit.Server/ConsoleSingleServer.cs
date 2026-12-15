using System.Text.RegularExpressions;
using DbDataKit.Hosting.Cli;
using DbDataKit.Hosting.Startup;
using DbDataKit.State;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>
/// The console's part in <c>setup single-server</c>, read from and written to the console's own folder as <c>setup invite</c> does: a join token per
/// server of the machine (with the admin ceiling, made by the account that runs the command and audited as <c>server.invite</c>), the join request that
/// carries it, the servers <c>instances.yaml</c> lists, and the first administrator's link from <c>FIRST-RUN.txt</c>.
/// Design: docs/install.md#setting-up-one-machine-or-inviting-another
/// </summary>
public sealed partial class ConsoleSingleServer(string directory, Func<string, string?>? environment = null, ConsoleCommandAccount? account = null) : ISingleServerConsole
{
    public string Directory { get; } = Path.GetFullPath(directory);

    /// <summary>The console's volume folder, where its certificate and <c>instances.yaml</c> are.</summary>
    public string Volume => ConsoleSettings.VolumeOf(Directory, environment);

    public bool CanMakeTokens => File.Exists(Path.Combine(Volume, DbDataKit.Hosting.Certificates.DirectoryCertificate.PfxFileName));

    public string WriteJoinRequest(SetupMember member)
    {
        var product = ConsoleJoins.Products.FirstOrDefault(p => p.Value == member.Service.Program).Key
            ?? throw new InvalidOperationException($"{member.Service.Program} does not join the console.");
        if (!CanMakeTokens) throw new InvalidOperationException($"The console in {Directory} has no certificate yet: it makes one at its first start.");
        var listen = ListenPorts.ReadPinned(ConsoleState.SettingsFileIn(Directory))
                     ?? throw new InvalidOperationException($"The console in {Directory} has not written its address to {ConsoleState.SettingsFileIn(Directory)} yet.");
        // the server is on this machine: it reaches the console at the address the console listens on
        var address = ServerJoin.AddressFor(listen);
        var path = ServerJoin.RequestPath(member.DataFolder);
        // the console's own command reads its certificate, whose password is in the console's store: this process never loads it
        if (account is not null)
        {
            JoinRequestFile.WriteText(path, InviteAs(account, product, address));
            return path;
        }
        string fingerprint;
        try { fingerprint = PairingProof.CertificateFingerprint(ConsoleHost.Certificate(Directory)); }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException)
        {
            throw new InvalidOperationException($"The console's certificate in {Directory} cannot be read: {ex.Message}", ex);
        }
        var state = ConsoleState.Open(Directory, ConsoleState.Resolve(Directory, environment).Settings, environment);
        var user = Environment.UserName;
        var minted = new ConsoleJoins(state).Mint(new JoinScope(product, ServerRole.Admin), user, $"{user} (setup single-server)", actorKind: "command");
        JoinRequestFile.From(address.GetLeftPart(UriPartial.Authority), Thumbprints.Format(fingerprint), minted.Token).Write(path);
        return path;
    }

    /// <summary>
    /// The join request <c>setup invite --format json</c> gives when the console's own account runs it: the token is made in the console's state
    /// through the console's own secret store, which only that account opens. The caller writes the text into the server's folder.
    /// </summary>
    private string InviteAs(ConsoleCommandAccount runAs, string product, Uri address)
    {
        string[] arguments = ["setup", "invite", product, "--url", address.GetLeftPart(UriPartial.Authority), "--repo", Directory, "--format", "json"];
        var result = runAs.Run(arguments);
        string? request = null, errors = null;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(result.Output);
            var root = document.RootElement;
            if (root.TryGetProperty("data", out var data) && data.ValueKind == System.Text.Json.JsonValueKind.Object && data.TryGetProperty("request", out var text))
                request = text.GetString();
            if (root.TryGetProperty("errors", out var lines) && lines.ValueKind == System.Text.Json.JsonValueKind.Array)
                errors = string.Join(" ", lines.EnumerateArray().Select(l => l.GetString()));
        }
        catch (System.Text.Json.JsonException) { }
        if (result.ExitCode == 0 && request is { Length: > 0 }) return request;
        var reason = errors is { Length: > 0 } ? errors : result.Error.Trim() is { Length: > 0 } error ? error : $"it wrote no join request (exit code {result.ExitCode})";
        throw new InvalidOperationException($"The console's join token for the {product} was made as {runAs.User}, who owns {Directory}, and that failed: {reason}");
    }

    public bool IsJoined(string certificateFingerprint) =>
        new InstanceRegistry(Path.Combine(Volume, "instances.yaml")).All()
            .Any(i => string.Equals(Thumbprints.Parse(i.CertificateFingerprint) ?? i.CertificateFingerprint, certificateFingerprint, StringComparison.OrdinalIgnoreCase));

    public string FirstAdministrator()
    {
        var file = Path.Combine(Directory, BootstrapInvite.FileName);
        // the console deletes FIRST-RUN.txt when the first administrator signs up, so the file alone answers when the users are another account's to read
        if (account is not null) return LinkIn(file);
        try
        {
            var state = ConsoleState.Open(Directory, ConsoleState.Resolve(Directory, environment).Settings, environment);
            if (new IdentityUserStore(state).Any())
                return "The console has a user already, so it made no setup link. To let someone in: dbdatakit-console user invite --email <address>.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return $"The console's users could not be read ({ex.Message}); the first administrator's link, if there is one, is in {file}.";
        }
        return LinkIn(file);
    }

    private static string LinkIn(string file)
    {
        var link = File.Exists(file) ? SetupLinkIn().Match(File.ReadAllText(file)) : Match.Empty;
        return link.Success
            ? $"Open this link once to create the first administrator. It works once and ends after its lifetime (it is also in {file}): {link.Value}{Environment.NewLine}" +
              "If it ended or was lost, make a new one on this machine with: dbdatakit-console setup link"
            : $"The console wrote no setup link to {file}. Make one on this machine with: dbdatakit-console setup link";
    }

    [GeneratedRegex(@"https://\S+/invite#\S+")]
    private static partial Regex SetupLinkIn();
}

/// <summary>What a console command run as another account wrote and how it ended.</summary>
public sealed record ConsoleCommandResult(int ExitCode, string Output, string Error);

/// <summary>
/// The account that runs the console's own commands for <c>setup single-server</c> when the console's folder is another account's: on Linux, root
/// runs the setup, and the console's key ring is opened only by the console's account, so the steps that reach the console's state run as that
/// account (<c>runuser</c>), as the host service runs a service's own command as the service.
/// Design: docs/install.md#the-state-database-of-a-service-installed-on-its-own
/// </summary>
public sealed class ConsoleCommandAccount(string user, Func<IReadOnlyList<string>, ConsoleCommandResult> run)
{
    /// <summary>How long one command may take; making a join token is a few database statements.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

    public string User { get; } = user;

    public ConsoleCommandResult Run(IReadOnlyList<string> arguments) => run(arguments);

    /// <summary>
    /// The console's account when this process is root on Linux and another account owns <paramref name="directory"/>; null otherwise (the commands
    /// then run in this process, as they do on Windows, where Administrators open a service's store).
    /// </summary>
    public static ConsoleCommandAccount? For(string directory, string program)
    {
        if (!OperatingSystem.IsLinux() || !System.IO.Directory.Exists(directory) || !DbDataKit.Secrets.Store.UnixOwnership.IsRoot()) return null;
        var owner = DbDataKit.Secrets.Store.UnixOwnership.OwnerName(directory);
        return owner is null || owner == "root" ? null : new ConsoleCommandAccount(owner, arguments => RunAs(owner, program, arguments));
    }

    private static ConsoleCommandResult RunAs(string user, string program, IReadOnlyList<string> arguments)
    {
        var start = new System.Diagnostics.ProcessStartInfo("runuser") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in (string[])["-u", user, "--", program, .. arguments]) start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException($"runuser could not be started to run {program} as {user}.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(Limit))
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw new TimeoutException($"{program} {string.Join(' ', arguments.Take(2))}, run as {user}, did not finish within {Limit.TotalMinutes:0} minutes.");
        }
        return new ConsoleCommandResult(process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
    }
}
