using DbDataKit.Operations;

namespace DbDataKit.Web.Trust;

/// <summary>
/// What a user may do on a server (plan 13, W12). A role is a set, not a ladder: <see cref="Author"/> and <see cref="Approver"/> are about a project's files and its merges and neither
/// contains the other; <see cref="Admin"/> holds every role but <see cref="Publisher"/>, which is for another server publishing into this one and stands alone. What a role implies is in
/// <see cref="ServerRoles.Close"/>.
/// </summary>
[Flags]
public enum ServerRole
{
    None = 0,
    /// <summary>Reads: status, configuration, runs, the catalog.</summary>
    Viewer = 1,
    /// <summary>Operations: run now, pause a schedule, cancel a query, restart.</summary>
    Operator = 2,
    /// <summary>Project file writes and commits (Build).</summary>
    Author = 4,
    /// <summary>Approving and applying a Build plan.</summary>
    Approver = 8,
    /// <summary>Configuration changes: connections, data sources, replications, schedules, certificates.</summary>
    Admin = 16,
    /// <summary>Creating objects on a server, such as data sources, and changing or deleting only the ones this client created (server clients, <see cref="OwnerScope"/>). It reads nothing else, and implies no other role.</summary>
    Publisher = 32,
}

public static class ServerRoles
{
    /// <summary>
    /// The role with everything it implies added: Operator and Author and Approver can read; Admin holds every other role on its scope (operator, author, approver and viewer), never
    /// <see cref="ServerRole.Publisher"/>, which is a server client's and stands alone.
    /// Design: docs/agent-tools.md#who-may-run-an-operation
    /// </summary>
    public static ServerRole Close(ServerRole role)
    {
        if (role.HasFlag(ServerRole.Admin)) role |= ServerRole.Operator | ServerRole.Author | ServerRole.Approver;
        if (role.HasFlag(ServerRole.Operator) || role.HasFlag(ServerRole.Author) || role.HasFlag(ServerRole.Approver)) role |= ServerRole.Viewer;
        return role;
    }

    /// <summary>The roles in <paramref name="claimed"/> that <paramref name="ceiling"/> does not allow (empty when it allows them all).</summary>
    public static ServerRole Above(ServerRole claimed, ServerRole ceiling) => Close(claimed) & ~Close(ceiling);

    /// <summary>What both allow: the lower of a user's role and a console's ceiling.</summary>
    public static ServerRole Lower(ServerRole role, ServerRole ceiling) => Close(role) & Close(ceiling);

    public static bool Allows(ServerRole held, ServerRole needed) => needed != ServerRole.None && (Close(held) & needed) == needed;

    /// <summary>Every role, each on its own.</summary>
    public static ServerRole All => Enum.GetValues<ServerRole>().Aggregate(ServerRole.None, (all, one) => all | one);

    // the name of each role, as a token, a grant, a ceiling and an operation's decision say it: the operations' names, so a role is spelt once
    private static readonly (ServerRole Role, string Name)[] RoleNames =
    [
        (ServerRole.Viewer, OperationRoles.Viewer), (ServerRole.Operator, OperationRoles.Operator), (ServerRole.Author, OperationRoles.Author),
        (ServerRole.Approver, OperationRoles.Approver), (ServerRole.Admin, OperationRoles.Admin), (ServerRole.Publisher, OperationRoles.Publisher),
    ];

    /// <summary>The names of the roles in <paramref name="role"/>, in the order of <see cref="ServerRole"/>.</summary>
    public static IReadOnlyList<string> Names(ServerRole role) => [.. RoleNames.Where(r => role.HasFlag(r.Role)).Select(r => r.Name)];

    /// <summary>The name of <paramref name="role"/> (<c>admin</c>), or the names of the roles it holds separated by commas.</summary>
    public static string Name(ServerRole role) => string.Join(", ", Names(role));

    /// <summary>Parses role names, in any case; a name that is not a role is an error, never ignored.</summary>
    public static bool TryParse(IEnumerable<string> names, out ServerRole role)
    {
        role = ServerRole.None;
        foreach (var name in names)
        {
            var found = RoleNames.FirstOrDefault(r => string.Equals(r.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (found.Name is null) { role = ServerRole.None; return false; }
            role |= found.Role;
        }
        return true;
    }
}
