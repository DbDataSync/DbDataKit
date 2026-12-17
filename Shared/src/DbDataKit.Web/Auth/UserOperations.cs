using System.ComponentModel;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.State;
using DbDataKit.Web.Auth.Controllers;

namespace DbDataKit.Web.Auth;

/// <summary>The input of <c>user list</c>: it takes nothing.</summary>
public sealed record UserListInput;

/// <summary>Everyone who can sign in here.</summary>
public sealed record UserList(IReadOnlyList<UserSummary> Users);

/// <summary>The input of <c>user update</c>: what is left out stays as it is.</summary>
public sealed record UserUpdateInput(
    [property: Description("The account's id, as user list gives it.")] string Id,
    [property: Description("Admin or Viewer.")] string? Role = null,
    [property: Description("Whether the person may sign in; false also ends their sessions.")] bool? Enabled = null,
    [property: Description("The account's address, vouched for by the administrator: the key the person's other ways of signing in are matched on.")] string? Email = null);

/// <summary>The input of <c>user credential-remove</c>.</summary>
public sealed record UserCredentialRemoveInput(
    [property: Description("The account's id.")] string Id,
    [property: Description("The credential's id, as user list gives it.")] string CredentialId);

/// <summary>The way in that was removed.</summary>
public sealed record UserCredentialRemoved(string Id, string CredentialId);

/// <summary>The input of <c>invite create</c>.</summary>
public sealed record InviteCreateInput(
    [property: Description("The role the person gets: Admin or Viewer.")] string Role,
    [property: Description("An existing account's id, to give that person another way in.")] string? ForUserId = null,
    [property: Description("A new person's address: required for a new person, not allowed with for_user_id.")] string? Email = null);

/// <summary>The input of <c>invite list</c>: it takes nothing.</summary>
public sealed record InviteListInput;

/// <summary>The invitations not yet used and not expired.</summary>
public sealed record InviteList(IReadOnlyList<InviteSummary> Invites);

/// <summary>
/// The people who sign in to a server and the invitations that let them in, as operations: <c>user list</c>, <c>user update</c>, <c>user credential-remove</c>, <c>invite create</c> and <c>invite list</c>.
/// The Users screen (<see cref="UsersController"/>, <see cref="InvitesController"/>), an MCP client and the built-in agent all call these, through <see cref="OperationPipeline"/>, as the signed-in
/// person. Every one needs the <c>admin</c> role; the pipeline checks it, and nothing here does.
/// </summary>
public sealed class UserOperations(IUserAccounts users, ISessionStore sessions, IInviteStore invites, IHttpContextAccessor http, LocalAccounts? local = null)
{
    private readonly LocalAccounts _local = local ?? LocalAccounts.Any;

    public Operation<UserListInput, UserList> List => new("user", "list", "Lists the people who can sign in here: role, whether enabled, address and the ways each signs in", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(new UserList([.. users.List().Select(Summarise)])))
    { Needs = [Need.OnServer(OperationRoles.Admin)] };

    public Operation<UserUpdateInput, UserSummary> Update => new("user", "update", "Changes a person's role, whether they may sign in, or their address", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(UpdateUser(input)))
    { Needs = [Need.OnServer(OperationRoles.Admin)], TargetInput = ["id"], AsksEveryTime = true };

    public Operation<UserCredentialRemoveInput, UserCredentialRemoved> RemoveCredential => new("user", "credential-remove", "Removes one way a person signs in (never their last)", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(RemoveOne(input)))
    { Needs = [Need.OnServer(OperationRoles.Admin)], TargetInput = ["id"], Traits = TraitTable.For(EffectClass.RepoFilesOnly) | Traits.Deletes };

    public Operation<InviteCreateInput, CreatedInvite> CreateInvite => new("invite", "create", "Makes an invitation link for a new person or for one who lost their way in; the link is shown once", EffectClass.RepoFilesOnly,
        (caller, input, _) => Task.FromResult(Invite(caller, input)))
    { Needs = [Need.OnServer(OperationRoles.Admin)], TargetInput = ["email", "for_user_id"], Traits = TraitTable.For(EffectClass.RepoFilesOnly) | Traits.Outward };

    public Operation<InviteListInput, InviteList> ListInvites => new("invite", "list", "Lists the invitations not yet used and not expired", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(new InviteList([.. invites.ListOutstanding().Select(i => new InviteSummary(i.Id, i.Role.ToString(), i.UserId, i.CreatedAtUtc, i.ExpiresAtUtc))])))
    { Needs = [Need.OnServer(OperationRoles.Admin)] };

    /// <summary>Every operation of users and invitations, in the order the golden list of tools has them.</summary>
    public IReadOnlyList<Operation> All => [List, Update, RemoveCredential, CreateInvite, ListInvites];

    private UserSummary UpdateUser(UserUpdateInput input)
    {
        if (users.Get(input.Id) is not { } user) throw new OperationFailedException($"There is no user '{input.Id}'.") { Reason = OperationFailures.NotFound };

        if (input.Email is { } email)
        {
            try { users.SetVerifiedEmail(input.Id, email); }
            catch (AccountConflictException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.Conflict }; }
        }

        if (input.Role is { } roleName)
        {
            if (!Enum.TryParse<UserRole>(roleName, ignoreCase: true, out var role))
                throw new OperationFailedException($"'{roleName}' is not a role. Use Admin or Viewer.");
            if (_local.AdministratorsOnly && role != UserRole.Admin) throw new OperationFailedException(_local.Refusal);
            // demoting the last enabled administrator would lock everybody out of the tool that manages the lockout
            if (role != UserRole.Admin && user.Role == UserRole.Admin && LastAdmin(user))
                throw new OperationFailedException("This is the only enabled administrator. Promote somebody else before demoting them.");
            users.SetRole(input.Id, role);
        }

        if (input.Enabled is { } enabled)
        {
            if (!enabled && LastAdmin(user))
                throw new OperationFailedException(
                    "This is the only enabled administrator. Disabling them would lock everybody out " +
                    "of the tool that manages the lockout — promote somebody else first.");
            users.SetEnabled(input.Id, enabled);
            if (!enabled) sessions.DeleteAllFor(input.Id);
        }

        return Summarise(users.Get(input.Id)!);
    }

    /// <summary>
    /// Refused when it is the person's last way in: an account with no credential cannot be signed into and cannot be given a new one except by an invitation, which is a support call rather than a
    /// decision anybody meant to make.
    /// </summary>
    private UserCredentialRemoved RemoveOne(UserCredentialRemoveInput input)
    {
        if (users.Get(input.Id) is null) throw new OperationFailedException($"There is no user '{input.Id}'.") { Reason = OperationFailures.NotFound };
        if (users.CredentialsOf(input.Id).Count <= 1)
            throw new OperationFailedException(
                "This is the only way this user can sign in. Enrol another credential before " +
                "removing this one — an account with none can only be recovered with an invitation.");
        if (!users.RemoveCredential(input.Id, input.CredentialId))
            throw new OperationFailedException($"The user '{input.Id}' has no credential '{input.CredentialId}'.") { Reason = OperationFailures.NotFound };
        return new UserCredentialRemoved(input.Id, input.CredentialId);
    }

    private CreatedInvite Invite(OperationCaller caller, InviteCreateInput input)
    {
        if (!Enum.TryParse<UserRole>(input.Role, ignoreCase: true, out var role))
            throw new OperationFailedException($"'{input.Role}' is not a role. Use Admin or Viewer.");
        if (_local.AdministratorsOnly && role != UserRole.Admin) throw new OperationFailedException(_local.Refusal);
        if (input.ForUserId is not null && users.Get(input.ForUserId) is null)
            throw new OperationFailedException("No such user.") { Reason = OperationFailures.NotFound };
        if (input.ForUserId is null && string.IsNullOrWhiteSpace(input.Email))
            throw new OperationFailedException("An invitation for a new user needs the person's email address: it is how the same person is recognised whichever way they sign in.");
        if (input.ForUserId is not null && !string.IsNullOrWhiteSpace(input.Email))
            throw new OperationFailedException("An invitation for an existing user carries no address: the account has its own.");
        if (http.HttpContext?.Request is not { } request)
            throw new OperationFailedException("An invitation link names this server's address, and this call came with none; make it from the server's web address.");

        MintedInvite minted;
        try { minted = invites.Create(role, input.ForUserId, caller.Person, email: string.IsNullOrWhiteSpace(input.Email) ? null : input.Email); }
        catch (AccountConflictException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.Conflict }; }
        // the code goes in the fragment, which browsers do not send to a server and access logs therefore never record: it is a bearer credential
        return new CreatedInvite($"{request.Scheme}://{request.Host}{request.PathBase}/invite#{minted.Code}", minted.Invite.ExpiresAtUtc, role.ToString());
    }

    private bool LastAdmin(UserRecord user) =>
        user.Role == UserRole.Admin
        && users.List().Count(u => u.Role == UserRole.Admin && u.Enabled && u.Id != user.Id) == 0;

    private UserSummary Summarise(UserRecord user) => new(
        user.Id, user.DisplayName, user.Email, user.Role.ToString(), user.Enabled,
        users.CredentialsOf(user.Id)
            .Select(c => new UserCredentialSummary(c.Id, c.Method, c.Label, c.CreatedAtUtc, c.LastUsedAtUtc))
            .ToList(),
        user.EmailVerified);
}
