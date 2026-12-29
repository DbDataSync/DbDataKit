using System.ComponentModel;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataKit.Identity;

/// <summary>The input of an operation that lists and takes nothing.</summary>
public sealed record IdentityListInput;

/// <summary>The input of an operation that acts on one thing by its id.</summary>
public sealed record IdentityIdInput([property: Description("The id, as the list of its kind gives it.")] string Id);

/// <summary>What an operation removed or changed, by its id.</summary>
public sealed record IdentityDone(string Id);

/// <summary>A person of the home: an account that is not a service account.</summary>
public sealed record IdentityPerson(string Id, string Name, string? Email, bool EmailVerified, bool Enabled, IReadOnlyList<string> WaysIn, IReadOnlyList<string> Groups);

public sealed record IdentityPeople(IReadOnlyList<IdentityPerson> People);

public sealed record PersonInviteInput(
    [property: Description("The address of the person invited.")] string Email,
    [property: Description("The role the person gets in the app and on the server named: viewer, operator, author, approver or admin; viewer when left out.")] string? Role = null,
    [property: Description("An app the person gets the role in when they redeem the invitation, such as console.")] string? App = null,
    [property: Description("A server's instance id the person gets the role on when they redeem the invitation.")] string? Server = null);

/// <summary>An invitation: its link holds the code, so it is given once. <c>Role</c> is what the person gets in the app and on the server it names, or null when it names neither.</summary>
public sealed record IdentityInvite(string Url, string Expires, string? Role);

public sealed record IdentityGroup(string Id, string Name, IReadOnlyList<string> Members);

public sealed record IdentityGroups(IReadOnlyList<IdentityGroup> Groups);

public sealed record GroupCreateInput([property: Description("The group's name, unique without regard to case.")] string Name);

public sealed record IdentityMade(string Id, string Name);

public sealed record GroupMemberInput(
    [property: Description("The group's id, as group list gives it.")] string Group,
    [property: Description("The person's id, as person list gives it.")] string User);

public sealed record IdentityMember(string Group, string User);

public sealed record IdentityAssignment(string Id, string SubjectKind, string Subject, string SubjectName, string Scope, string Target, string? Project, IReadOnlyList<string> Roles);

public sealed record IdentityAssignments(IReadOnlyList<IdentityAssignment> Assignments);

public sealed record RoleAssignmentSetInput(
    [property: Description("The roles given: viewer, operator, author, approver or admin. To take roles away, remove the assignment.")] IReadOnlyList<string> Roles,
    [property: Description("The person's id, for roles of one person; or give group.")] string? User = null,
    [property: Description("The group's id, for roles of its members; or give user.")] string? Group = null,
    [property: Description("The server's instance id the roles hold on; or give app.")] string? Server = null,
    [property: Description("A project of that server, for roles in that project only.")] string? Project = null,
    [property: Description("The app the roles hold in; or give server.")] string? App = null);

public sealed record IdentityAppClient(string Id, string Name, IReadOnlyList<string> RedirectUris, IReadOnlyList<string> LogoutRedirectUris, bool Confidential);

public sealed record IdentityAppClients(IReadOnlyList<IdentityAppClient> Clients);

public sealed record AppClientRegisterInput(
    [property: Description("The client's name, as a person reads it at sign-in.")] string Name,
    [property: Description("The addresses the home may send a signed-in person back to.")] IReadOnlyList<string>? RedirectUris = null,
    [property: Description("The addresses the home may send a person to after signing out.")] IReadOnlyList<string>? LogoutRedirectUris = null,
    [property: Description("True for a public client (PKCE, no secret); a confidential client gets a secret, given once.")] bool? Public = null);

public sealed record AppClientRedirectAddInput(
    [property: Description("The client's id, as the list of clients gives it.")] string Id,
    [property: Description("The https addresses to add; the ones the client has stay.")] IReadOnlyList<string>? RedirectUris = null);

/// <summary>A client registered: a confidential client's secret is given once.</summary>
public sealed record IdentityAppClientMade(string Id, string Name, bool Confidential, string? Secret);

public sealed record IdentityGroupMapping(string Id, string Source, string Group, string Scope, string Target, string? Project, IReadOnlyList<string> Roles);

public sealed record IdentityGroupMappings(IReadOnlyList<IdentityGroupMapping> GroupMappings);

public sealed record GroupMappingSetInput(
    [property: Description("Where the group comes from: entra or windows.")] string Source,
    [property: Description("The external group: an Entra group id, a Windows group.")] string Group,
    [property: Description("The roles its members hold: viewer, operator, author, approver or admin.")] IReadOnlyList<string> Roles,
    [property: Description("The server's instance id the roles hold on; or give app.")] string? Server = null,
    [property: Description("A project of that server, for roles in that project only.")] string? Project = null,
    [property: Description("The app the roles hold in; or give server.")] string? App = null);

public sealed record IdentityAttributeMapping(string Id, string Source, string Group, string Attribute, string Value);

public sealed record IdentityAttributeMappings(IReadOnlyList<IdentityAttributeMapping> AttributeMappings);

public sealed record AttributeMappingAddInput(
    [property: Description("Where the group comes from: entra or windows.")] string Source,
    [property: Description("The external group: an Entra group id, a Windows group.")] string Group,
    [property: Description("The attribute: lower case letters, digits and underscores, starting with a letter.")] string Attribute,
    [property: Description("The value the group gives its members.")] string Value);

public sealed record AccessTokenListInput([property: Description("A person's or a service account's id, for their tokens only.")] string? User = null);

/// <summary>A personal access token or a service account's token, never its secret.</summary>
public sealed record IdentityAccessToken(string Id, string User, string? UserName, string Name, string Created, string? Expires, string? Revoked, string? LastUsed, bool Active);

public sealed record IdentityAccessTokens(IReadOnlyList<IdentityAccessToken> Tokens);

public sealed record IdentityServiceAccount(string Id, string Name, string? Description, string CreatedBy, int ActiveTokens);

public sealed record IdentityServiceAccounts(IReadOnlyList<IdentityServiceAccount> ServiceAccounts);

public sealed record ServiceAccountCreateInput(
    [property: Description("The account's name: what its tokens sign in as.")] string Name,
    [property: Description("What the account is for.")] string? Description = null);

public sealed record ServiceAccountNameInput([property: Description("The account's name.")] string Name);

public sealed record ServiceAccountTokenCreateInput(
    [property: Description("The service account's name.")] string ServiceAccount,
    [property: Description("The token's name, saying where it is used.")] string Name,
    [property: Description("How many days it works; the home's default when left out.")] int? Days = null,
    [property: Description("True for a token that never expires, where the home allows one.")] bool? NoExpiry = null);

public sealed record AccessTokenCreateInput(
    [property: Description("The person's or the service account's id.")] string User,
    [property: Description("The token's name, saying where it is used.")] string Name,
    [property: Description("How many days it works; the home's default when left out.")] int? Days = null);

/// <summary>A token made: its secret is given once.</summary>
public sealed record IdentityTokenMade(string Id, string Token, string UserName, string? Expires);

/// <summary>
/// The identity home's administration as operations: people, groups, role assignments, app clients, external group and attribute mappings, access tokens and service accounts. The home's
/// management API answers the screens' calls with them (<see cref="IdentityAdminApi"/>), the console offers them to agents through its relay, and every one needs <c>admin</c> on the server that
/// hosts the home: the pipeline checks it, and nothing here does. <c>role-assignment set</c> and <c>group-mapping set</c> store roles as data, as their lists read them, and are marked so.
/// Design: docs/agent-tools.md#the-identity-homes-tools
/// </summary>
public sealed class IdentityOperations(StateDatabase state, string publicUrl, AccessTokenPolicy? tokenPolicy = null)
{
    private readonly IdentityUserStore _users = new(state);
    private readonly HomeDirectory _directory = new(state);
    private readonly OidcClients _clients = new(state);
    private AccessTokens Tokens => new(state, _users, tokenPolicy);

    private static IReadOnlyList<OperationNeed> Admin => [Need.OnServer(OperationRoles.Admin)];

    private static Traits Removes => TraitTable.For(EffectClass.RepoFilesOnly) | Traits.Deletes;

    private static Traits GivesSecret => TraitTable.For(EffectClass.RepoFilesOnly) | Traits.Outward;

    // ---- people ----

    public Operation<IdentityListInput, IdentityPeople> PersonList => new("person", "list", "Lists the people of the identity home: address, whether enabled, the ways each signs in and their groups", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(People()))
    { Needs = Admin };

    public Operation<PersonInviteInput, IdentityInvite> PersonInvite => new("person", "invite", "Makes an invitation link for a new person of the identity home; the link is shown once", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(Invite(input)))
    { Needs = Admin, TargetInput = ["email"], Traits = GivesSecret, StoresRoles = true };

    public Operation<IdentityIdInput, IdentityDone> PersonDisable => new("person", "disable", "Disables a person: their sessions and tokens end, and the account is kept so the audit still names it", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(Disable(input.Id)))
    { Needs = Admin, TargetInput = ["id"], AsksEveryTime = true };

    public Operation<IdentityIdInput, IdentityDone> PersonEnable => new("person", "enable", "Lets a disabled person sign in again", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(Enable(input.Id)))
    { Needs = Admin, TargetInput = ["id"], AsksEveryTime = true };

    // ---- groups ----

    public Operation<IdentityListInput, IdentityGroups> GroupList => new("group", "list", "Lists the groups of the identity home with their members", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(Groups()))
    { Needs = Admin };

    public Operation<GroupCreateInput, IdentityMade> GroupCreate => new("group", "create", "Makes a group of the identity home", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(CreateGroup(input.Name)))
    { Needs = Admin, TargetInput = ["name"] };

    public Operation<IdentityIdInput, IdentityDone> GroupRemove => new("group", "remove", "Removes a group and the roles assigned to it", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(_directory.RemoveGroup(input.Id) ? new IdentityDone(input.Id) : throw NotFound("group")))
    { Needs = Admin, TargetInput = ["id"], Traits = Removes };

    public Operation<GroupMemberInput, IdentityMember> GroupMemberAdd => new("group", "member-add", "Adds a person to a group, so they hold its roles", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(AddMember(input)))
    { Needs = Admin, TargetInput = ["user"], DetailInput = ["group"], AsksEveryTime = true };

    public Operation<GroupMemberInput, IdentityMember> GroupMemberRemove => new("group", "member-remove", "Takes a person out of a group, and with it the group's roles", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(RemoveMember(input)))
    { Needs = Admin, TargetInput = ["user"], DetailInput = ["group"], AsksEveryTime = true };

    // ---- role assignments ----

    public Operation<IdentityListInput, IdentityAssignments> RoleAssignmentList => new("role-assignment", "list", "Lists the roles the identity home assigns to people and groups, on servers, projects and apps", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(Assignments()))
    { Needs = Admin, StoresRoles = true };

    public Operation<RoleAssignmentSetInput, IdentityAssignments> RoleAssignmentSet => new("role-assignment", "set", "Gives a person or a group roles on a server, a project of it or an app; assigning again replaces what was assigned there", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(Assign(input)))
    { Needs = Admin, TargetInput = ["user", "group"], AsksEveryTime = true, StoresRoles = true };

    public Operation<IdentityIdInput, IdentityDone> RoleAssignmentRemove => new("role-assignment", "remove", "Removes a role assignment; the people it gave roles lose them at once", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(_directory.RemoveAssignment(input.Id) ? new IdentityDone(input.Id) : throw NotFound("assignment")))
    { Needs = Admin, TargetInput = ["id"], Traits = Removes };

    // ---- app clients ----

    public Operation<IdentityListInput, IdentityAppClients> AppClientList => new("app-client", "list", "Lists the apps that sign in through the identity home, never a secret", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(Clients()))
    { Needs = Admin };

    public Operation<AppClientRegisterInput, IdentityAppClientMade> AppClientRegister => new("app-client", "register", "Registers an app that signs in through the identity home; a confidential client's secret is shown once", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(RegisterClient(input)))
    { Needs = Admin, TargetInput = ["name"], Traits = GivesSecret };

    public Operation<AppClientRedirectAddInput, IdentityDone> AppClientRedirectAdd => new("app-client", "redirect-add", "Adds sign-in return addresses to an app client, which keeps the ones it has: the home may then send a signed-in person there", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(AddRedirects(input)))
    { Needs = Admin, TargetInput = ["id"], AsksEveryTime = true };

    public Operation<IdentityIdInput, IdentityDone> AppClientRemove => new("app-client", "remove", "Removes an app client: the app can no longer sign people in", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(_clients.Remove(input.Id) ? new IdentityDone(input.Id) : throw NotFound("client")))
    { Needs = Admin, TargetInput = ["id"], Traits = Removes };

    // ---- external group mappings ----

    public Operation<IdentityListInput, IdentityGroupMappings> GroupMappingList => new("group-mapping", "list", "Lists the external groups mapped to roles on servers, projects and apps", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(Mappings()))
    { Needs = Admin, StoresRoles = true };

    public Operation<GroupMappingSetInput, IdentityGroupMappings> GroupMappingSet => new("group-mapping", "set", "Maps an external group to roles on a server, a project of it or an app; mapping again replaces what the group was given there", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(Map(input)))
    { Needs = Admin, TargetInput = ["group"], AsksEveryTime = true, StoresRoles = true };

    public Operation<IdentityIdInput, IdentityDone> GroupMappingRemove => new("group-mapping", "remove", "Removes a group mapping; the people it gave roles lose them at once", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(_directory.RemoveExternalMapping(input.Id) ? new IdentityDone(input.Id) : throw NotFound("group mapping")))
    { Needs = Admin, TargetInput = ["id"], Traits = Removes };

    // ---- attribute mappings ----

    public Operation<IdentityListInput, IdentityAttributeMappings> AttributeMappingList => new("attribute-mapping", "list", "Lists the attribute values external groups give their members", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(AttributeMappings()))
    { Needs = Admin };

    public Operation<AttributeMappingAddInput, IdentityAttributeMappings> AttributeMappingAdd => new("attribute-mapping", "add", "Lets an external group give its members an attribute value; the same again changes nothing", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(MapAttribute(input)))
    { Needs = Admin, TargetInput = ["attribute"], AsksEveryTime = true };

    public Operation<IdentityIdInput, IdentityDone> AttributeMappingRemove => new("attribute-mapping", "remove", "Removes an attribute mapping; the people it gave the value lose it at once", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(_directory.RemoveAttributeMapping(input.Id) ? new IdentityDone(input.Id) : throw NotFound("attribute mapping")))
    { Needs = Admin, TargetInput = ["id"], Traits = Removes };

    // ---- tokens and service accounts ----

    public Operation<AccessTokenListInput, IdentityAccessTokens> AccessTokenList => new("access-token", "list", "Lists the access tokens of people and service accounts, never a secret", EffectClass.OfflineOnly,
        (_, input, _) => Task.FromResult(TokenList(Blank(input.User))))
    { Needs = Admin };

    public Operation<AccessTokenCreateInput, IdentityTokenMade> AccessTokenCreate => new("access-token", "create", "Makes an access token for a person or a service account (a console makes one for an MCP client); the token is shown once", EffectClass.RepoFilesOnly,
        (caller, input, _) => Task.FromResult(CreateToken(input, caller.Person)))
    { Needs = Admin, TargetInput = ["user"], Traits = GivesSecret };

    public Operation<IdentityIdInput, IdentityDone> AccessTokenRevoke => new("access-token", "revoke", "Revokes anyone's access token", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(Tokens.Revoke(input.Id) ? new IdentityDone(input.Id) : throw NotFound("token that is not already revoked")))
    { Needs = Admin, TargetInput = ["id"], Traits = Removes };

    public Operation<IdentityListInput, IdentityServiceAccounts> ServiceAccountList => new("service-account", "list", "Lists the service accounts and how many active tokens each has", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(ServiceAccounts()))
    { Needs = Admin };

    public Operation<ServiceAccountCreateInput, IdentityMade> ServiceAccountCreate => new("service-account", "create", "Makes a service account, which signs in with its tokens only", EffectClass.RepoFilesOnly,
        (caller, input, _) => Task.FromResult(CreateServiceAccount(input, caller.Person)))
    { Needs = Admin, TargetInput = ["name"], AsksEveryTime = true };

    public Operation<ServiceAccountNameInput, IdentityDone> ServiceAccountRemove => new("service-account", "remove", "Removes a service account and ends its tokens", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(Tokens.RemoveServiceAccount(input.Name) ? new IdentityDone(input.Name) : throw NotFound("service account")))
    { Needs = Admin, TargetInput = ["name"], Traits = Removes };

    public Operation<ServiceAccountTokenCreateInput, IdentityTokenMade> ServiceAccountTokenCreate => new("service-account", "token-create", "Makes a token of a service account; the token is shown once", EffectClass.RepoFilesOnly,
        (caller, input, _) => Task.FromResult(CreateServiceToken(input, caller.Person)))
    { Needs = Admin, TargetInput = ["service_account"], Traits = GivesSecret };

    /// <summary>Every operation of the identity home, in the order the golden list of tools has them.</summary>
    public IReadOnlyList<Operation> All =>
    [
        PersonList, PersonInvite, PersonDisable, PersonEnable,
        GroupList, GroupCreate, GroupRemove, GroupMemberAdd, GroupMemberRemove,
        RoleAssignmentList, RoleAssignmentSet, RoleAssignmentRemove,
        AppClientList, AppClientRegister, AppClientRedirectAdd, AppClientRemove,
        GroupMappingList, GroupMappingSet, GroupMappingRemove,
        AttributeMappingList, AttributeMappingAdd, AttributeMappingRemove,
        AccessTokenList, AccessTokenCreate, AccessTokenRevoke,
        ServiceAccountList, ServiceAccountCreate, ServiceAccountRemove, ServiceAccountTokenCreate,
    ];

    private static OperationFailedException NotFound(string what) => new($"There is no such {what}.") { Reason = OperationFailures.NotFound };

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>A text the input must give, trimmed; blank is refused with <paramref name="refusal"/>.</summary>
    private static string Required(string? value, string refusal) => Blank(value) ?? throw new OperationFailedException(refusal);

    /// <summary>What the home's stores refuse in their own words (a bad name, an address another account holds, a token's lifetime) is the call's failure.</summary>
    private static T Stored<T>(Func<T> work)
    {
        try { return work(); }
        catch (Exception ex) when (ex is AccessTokenException or AccountConflictException or ArgumentException)
        {
            throw new OperationFailedException(ex.Message, ex);
        }
    }

    private static string Utc(DateTimeOffset at) => at.UtcDateTime.ToString("O");

    /// <summary>The roles an input names, as the home keeps them; none is refused here, since removing is its own call.</summary>
    private static ServerRole Roles(IReadOnlyList<string> names)
    {
        var trimmed = names.Select(n => n.Trim()).Where(n => n.Length > 0).ToArray();
        if (trimmed.Length == 0 || !ServerRoles.TryParse(trimmed, out var roles) || roles == ServerRole.None)
            throw new OperationFailedException("Name the roles: viewer, operator, author, approver or admin (to take roles away, remove the assignment).");
        return roles;
    }

    // ---- people ----

    private IdentityPeople People()
    {
        var services = Tokens.ServiceAccounts().Select(a => a.UserId).ToHashSet(StringComparer.Ordinal);
        return new IdentityPeople([.. _users.List().Where(u => !services.Contains(u.Id)).Select(u => new IdentityPerson(
            u.Id, u.DisplayName, u.Email, u.EmailVerified, u.Enabled,
            [.. _users.CredentialsOf(u.Id).Select(c => c.Method).Distinct()],
            [.. _directory.GroupsOf(u.Id).Select(g => g.Name)]))]);
    }

    private IdentityInvite Invite(PersonInviteInput input)
    {
        var email = Required(input.Email, "An invitation is for an address: give \"email\".");
        var (app, server) = (Blank(input.App), Blank(input.Server));
        // a role is held somewhere: an invitation that names no app and no server gives none, and one that names a role without a place is refused rather than read as nothing
        if (app is null && server is null && Blank(input.Role) is { } nowhere)
            throw new OperationFailedException($"The role '{nowhere}' is given in an app or on a server: name \"app\" or \"server\", or leave the role out.");
        var name = (Blank(input.Role) ?? OperationRoles.Viewer).ToLowerInvariant();
        if (!ServerRoles.TryParse([name], out _)) throw new OperationFailedException($"'{name}' is not a role: viewer, operator, author, approver or admin.");
        // the role in an app or on a server is given when the person redeems the invitation, since the account is made only then
        List<InviteGrant> grants = [];
        if (app is not null) grants.Add(new InviteGrant(app, null, [name]));
        if (server is not null) grants.Add(new InviteGrant(null, server, [name]));
        var minted = Stored(() => new IdentityInviteStore(state).Create(null, createdByUserId: null, lifetime: null, email: email, grants));
        // the code goes in the fragment, which a browser never sends to a server and an access log never records
        return new IdentityInvite($"{publicUrl.TrimEnd('/')}{IdentityHome.InvitePath}#{minted.Code}", Utc(minted.Invite.ExpiresAtUtc), grants.Count == 0 ? null : name);
    }

    private IdentityDone Disable(string id)
    {
        if (_users.Get(id) is null) throw NotFound("person");
        _users.SetEnabled(id, false);
        new IdentitySessionStore(state).DeleteAllFor(id);
        foreach (var token in Tokens.List(id).Where(t => t.RevokedAtUtc is null)) Tokens.Revoke(token.Id);
        return new IdentityDone(id);
    }

    private IdentityDone Enable(string id)
    {
        if (_users.Get(id) is null) throw NotFound("person");
        _users.SetEnabled(id, true);
        return new IdentityDone(id);
    }

    // ---- groups ----

    private IdentityGroups Groups() => new([.. _directory.Groups().Select(g => new IdentityGroup(g.Id, g.Name, _directory.MembersOf(g.Id)))]);

    private IdentityMade CreateGroup(string name)
    {
        name = Required(name, "A group needs a name.");
        if (_directory.Groups().Any(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new OperationFailedException($"There is already a group '{name}'.") { Reason = OperationFailures.Conflict };
        var group = Stored(() => _directory.CreateGroup(name));
        return new IdentityMade(group.Id, group.Name);
    }

    private IdentityMember AddMember(GroupMemberInput input)
    {
        if (_directory.Groups().All(g => g.Id != input.Group)) throw NotFound("group");
        if (Blank(input.User) is not { } user || _users.Get(user) is null) throw new OperationFailedException("Name the person to add: \"user\" is their id.");
        if (!_directory.MembersOf(input.Group).Contains(user)) _directory.AddMember(input.Group, user);
        return new IdentityMember(input.Group, user);
    }

    private IdentityMember RemoveMember(GroupMemberInput input)
    {
        if (!_directory.MembersOf(input.Group).Contains(input.User)) throw NotFound("member of that group");
        _directory.RemoveMember(input.Group, input.User);
        return new IdentityMember(input.Group, input.User);
    }

    // ---- role assignments ----

    private IdentityAssignments Assignments() => new([.. _directory.Assignments().Select(a => new IdentityAssignment(
        a.Id, a.Subject.Kind, a.Subject.Id, SubjectName(a.Subject), a.Scope, a.Target, a.Project, ServerRoles.Names(a.Roles)))]);

    private string SubjectName(AssignmentSubject subject) => subject.Kind == "user"
        ? _users.Get(subject.Id)?.DisplayName ?? subject.Id
        : _directory.Groups().FirstOrDefault(g => g.Id == subject.Id)?.Name ?? subject.Id;

    private IdentityAssignments Assign(RoleAssignmentSetInput input)
    {
        AssignmentSubject subject;
        if (Blank(input.User) is { } user)
        {
            if (_users.Get(user) is null) throw new OperationFailedException($"There is no person with the id '{user}'.");
            subject = AssignmentSubject.User(user);
        }
        else if (Blank(input.Group) is { } group)
        {
            if (_directory.Groups().All(g => g.Id != group)) throw new OperationFailedException($"There is no group with the id '{group}'.");
            subject = AssignmentSubject.Group(group);
        }
        else throw new OperationFailedException("Name who gets the roles: \"user\" or \"group\" (an id).");

        var roles = Roles(input.Roles);
        if (Blank(input.App) is { } app) Stored(() => { _directory.AssignApp(subject, app, roles); return true; });
        else if (Blank(input.Server) is { } server) Stored(() => { _directory.Assign(subject, server, roles, Blank(input.Project)); return true; });
        else throw new OperationFailedException("Name where: \"server\" (with \"project\" for a Build project) or \"app\".");
        return Assignments();
    }

    // ---- app clients ----

    private IdentityAppClients Clients() => new([.. _clients.List().Select(c => new IdentityAppClient(c.ClientId, c.Name, c.RedirectUris, c.PostLogoutRedirectUris ?? [], c.Confidential))]);

    private IdentityAppClientMade RegisterClient(AppClientRegisterInput input)
    {
        var name = Required(input.Name, "A client needs a name.");
        static string[] Addresses(IReadOnlyList<string>? list) => [.. (list ?? []).Select(s => s.Trim()).Where(s => s.Length > 0)];
        var (client, secret) = Stored(() => _clients.Register(name, Addresses(input.RedirectUris), confidential: input.Public is not true, Addresses(input.LogoutRedirectUris)));
        return new IdentityAppClientMade(client.ClientId, client.Name, client.Confidential, secret);
    }

    private IdentityDone AddRedirects(AppClientRedirectAddInput input)
    {
        string[] addresses = [.. (input.RedirectUris ?? []).Select(s => s.Trim()).Where(s => s.Length > 0)];
        return Stored(() => _clients.AddRedirectUris(input.Id, addresses)) ? new IdentityDone(input.Id) : throw NotFound("client");
    }

    // ---- external group mappings ----

    private IdentityGroupMappings Mappings() => new([.. _directory.ExternalMappings().Select(m => new IdentityGroupMapping(
        m.Id, m.Source, m.Group, m.Scope, m.Target, m.Project, ServerRoles.Names(m.Roles)))]);

    private IdentityGroupMappings Map(GroupMappingSetInput input)
    {
        var source = Required(input.Source, "Name the source: entra or windows.");
        var group = Required(input.Group, "Name the external group (an Entra group id, a Windows group).");
        var roles = Roles(input.Roles);
        if (Blank(input.App) is { } app) Stored(() => { _directory.MapExternalGroupToApp(source, group, app, roles); return true; });
        else if (Blank(input.Server) is { } server) Stored(() => { _directory.MapExternalGroup(source, group, server, roles, Blank(input.Project)); return true; });
        else throw new OperationFailedException("Name where: \"server\" (with \"project\" for a Build project) or \"app\".");
        return Mappings();
    }

    // ---- attribute mappings ----

    private IdentityAttributeMappings AttributeMappings() => new([.. _directory.AttributeMappings().Select(m => new IdentityAttributeMapping(m.Id, m.Source, m.Group, m.Attribute, m.Value))]);

    private IdentityAttributeMappings MapAttribute(AttributeMappingAddInput input)
    {
        var source = Required(input.Source, "Name the source: entra or windows.");
        var group = Required(input.Group, "Name the external group (an Entra group id, a Windows group).");
        var attribute = Required(input.Attribute, "Name the attribute (lower case letters, digits and underscores).");
        var value = Required(input.Value, "Give the value the group gives the attribute.");
        Stored(() => _directory.MapExternalGroupToAttribute(source, group, attribute, value));
        return AttributeMappings();
    }

    // ---- tokens and service accounts ----

    private IdentityAccessTokens TokenList(string? user)
    {
        var now = DateTimeOffset.UtcNow;
        return new([.. Tokens.List(user).Select(t => new IdentityAccessToken(
            t.Id, t.UserId, _users.Get(t.UserId)?.DisplayName, t.Name, Utc(t.CreatedAtUtc),
            t.ExpiresAtUtc is { } expires ? Utc(expires) : null, t.RevokedAtUtc is { } revoked ? Utc(revoked) : null, t.LastUsedAtUtc is { } used ? Utc(used) : null, t.IsActiveAt(now)))]);
    }

    private IdentityServiceAccounts ServiceAccounts()
    {
        var now = DateTimeOffset.UtcNow;
        var tokens = Tokens;
        return new([.. tokens.ServiceAccounts().Select(a => new IdentityServiceAccount(a.UserId, a.Name, a.Description, a.CreatedBy, tokens.List(a.UserId).Count(t => t.IsActiveAt(now))))]);
    }

    private IdentityMade CreateServiceAccount(ServiceAccountCreateInput input, string actor)
    {
        var name = Required(input.Name, "A service account needs a name.");
        var account = Stored(() => Tokens.CreateServiceAccount(name, Blank(input.Description), actor));
        return new IdentityMade(account.UserId, account.Name);
    }

    private IdentityTokenMade CreateToken(AccessTokenCreateInput input, string actor)
    {
        if (Blank(input.User) is not { } id || _users.Get(id) is not { } user) throw NotFound("person or service account");
        var name = Required(input.Name, "A token needs a name.");
        var made = Stored(() => Tokens.Create(user.Id, name, actor, input.Days is { } days ? TimeSpan.FromDays(days) : null));
        return new IdentityTokenMade(made.Record.Id, made.Secret, user.DisplayName, made.Record.ExpiresAtUtc is { } expires ? Utc(expires) : null);
    }

    private IdentityTokenMade CreateServiceToken(ServiceAccountTokenCreateInput input, string actor)
    {
        var tokens = Tokens;
        if (tokens.FindServiceAccount(input.ServiceAccount) is not { } account) throw NotFound("service account");
        var name = Required(input.Name, "A token needs a name.");
        var made = Stored(() => tokens.Create(account.UserId, name, actor, input.Days is { } days ? TimeSpan.FromDays(days) : null, noExpiry: input.NoExpiry is true));
        return new IdentityTokenMade(made.Record.Id, made.Secret, account.Name, made.Record.ExpiresAtUtc is { } expires ? Utc(expires) : null);
    }
}
