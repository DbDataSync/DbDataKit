using DbDataKit.Identity;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Configuration;
using Microsoft.Extensions.Options;

namespace DbDataGateway.Server.Hosting;

/// <summary>
/// What the development flag (<c>server run --development</c>) makes at the start, before the listeners answer: the development administrator in the
/// identity home, every role on this server and in the console's app for them, and their personal access token in <see cref="TokenFile"/> in the data folder (readable by its
/// owner only on Linux and macOS). A request without credentials is that person already (<see cref="Serving.StoreCallers.Development"/>); the token is
/// for a client that sends one, such as an agent on the <c>mcp</c> module. The token in the file is kept while it still signs the person in, and a new
/// one is written when it does not (it expired, was revoked, or the file is gone).
/// </summary>
public sealed class GatewayDevelopment(IOptionsMonitor<GatewayOptions> options, StateDatabase state, ILogger<GatewayDevelopment> log) : IHostedService
{
    /// <summary>The file in the data folder that holds the token.</summary>
    public const string TokenFile = DbDataKit.Recovery.RecoveryFiles.GatewayDevelopmentToken;

    /// <summary>What the token is called in the person's list of tokens.</summary>
    public const string TokenName = "development instance";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var current = options.CurrentValue;
        var users = new IdentityUserStore(state);
        DevelopmentAdministrator.Ensure(users);
        var directory = new HomeDirectory(state);
        directory.Assign(AssignmentSubject.User(DevelopmentAdministrator.Id), GatewayStoreModule.ServerIdOf(current, state), DevelopmentAdministrator.Roles);
        // the console's app too, so a token the home makes for the person's MCP client at a development console signs them in there
        directory.AssignApp(AssignmentSubject.User(DevelopmentAdministrator.Id), HomeRecord.DefaultApp, DevelopmentAdministrator.Roles);
        var file = Path.Combine(GatewayHost.ResolveDataDirectory(current), TokenFile);
        var tokens = new AccessTokens(state, users);
        if (!File.Exists(file) || tokens.VerifyBearer(File.ReadAllText(file).Trim())?.Id != DevelopmentAdministrator.Id)
        {
            var made = tokens.Create(DevelopmentAdministrator.Id, TokenName, DevelopmentAdministrator.Name);
            Write(file, made.Secret);
        }
        log.LogWarning("Development mode: every request without credentials is the user '{Name}', with every role on this server; their personal access token is in {File}.", DevelopmentAdministrator.Name, file);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Writes the token so that only the owner can read it: the file is made with that mode, never widened after.</summary>
    private static void Write(string file, string token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.Delete(file);
        var create = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) create.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var stream = new FileStream(file, create);
        using var writer = new StreamWriter(stream);
        writer.Write(token);
    }
}
