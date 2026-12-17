using DbDataKit.Config.Git;
using DbDataKit.Web.Trust;

namespace DbDataGateway.Server.Management;

/// <summary>
/// Who is making a management call (plan 13, T05 and T06): a person a console vouched for, through a token, or the operating-system user on this machine, through the local channel. What they hold decides
/// what they may do; who they are goes into the audit and, for a change to the configuration, onto the commit.
/// </summary>
public sealed class ManagementCaller
{
    private readonly ValidatedToken? _token;
    private readonly string _localUser = "";

    public ManagementCaller(ValidatedToken token) => _token = token;

    private ManagementCaller(string localUser) => _localUser = localUser;

    /// <summary>The operating system decided who could connect to the local channel, so this caller holds every role.</summary>
    public static ManagementCaller Local(string operatingSystemUser) => new(operatingSystemUser);

    /// <summary>The token the call came with; null for the local channel.</summary>
    public ValidatedToken? Token => _token;

    public bool Holds(ServerRole role) => _token is null || ManagementAuthorization.Authorize(_token, role).Allowed;

    public GitAuthor Author
    {
        get
        {
            var (name, email) = _token is null ? ManagementIdentity.LocalAuthor(_localUser) : ManagementIdentity.CommitAuthor(_token);
            return new GitAuthor(name, email);
        }
    }

    /// <summary>The same caller for the shared state endpoints (<c>DbDataKit.State.Api</c>): its token, or the local channel's operating-system user.</summary>
    public DbDataKit.State.Api.StateCaller ToStateCaller() => _token is not null ? DbDataKit.State.Api.StateCaller.FromToken(_token) : DbDataKit.State.Api.StateCaller.Local(_localUser);

    /// <summary>
    /// The same caller for an operation: the person the token names with their roles here; the console itself, by its client id, with the roles its own token holds (a console registers itself
    /// as a client of the identity home this way); or the local channel's operating-system user holding every role, as at the command line.
    /// </summary>
    public DbDataKit.Operations.OperationCaller? OperationCaller() => _token switch
    {
        null => new DbDataKit.Operations.OperationCaller("local:" + Author.Name, DbDataKit.Web.Trust.OperationEndpoints.RoleNames(ServerRole.Admin), DbDataKit.Operations.OperationConnection.CommandLine),
        { IsConsole: true } console => new DbDataKit.Operations.OperationCaller("console:" + console.Client.Id, DbDataKit.Web.Trust.OperationEndpoints.RoleNames(ManagementAuthorization.Effective(console)), DbDataKit.Operations.OperationConnection.Web),
        _ => ServerOperations.CallerOf(_token),
    };

    public AuditEntry Audit(string command, string? target, string outcome, DateTimeOffset at) =>
        _token is not null
            ? ManagementIdentity.Entry(_token, command, target, outcome, at)
            : new AuditEntry(at, "local", "local channel", _localUser, _localUser, false, command, target, outcome, "");
}
