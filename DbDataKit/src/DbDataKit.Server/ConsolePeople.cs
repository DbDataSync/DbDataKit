using DbDataKit.Identity;
using DbDataKit.State;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server;

/// <summary>
/// Who a user id names at the console, and what they may do here: one of its own accounts (its break-glass administrators, who hold <c>admin</c>) or a person who signed in through the identity
/// home (who holds what the home last assigned them in the console's app, and nothing when it assigned nothing). Writes and the list of accounts are the console's accounts only; a person of the
/// home is found by id, as the audit, a subscription or a release names them.
/// Design: Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in
/// </summary>
public sealed class ConsolePeople(IUserAccounts accounts, FederatedUsers federated, Func<string?> appId) : IUserAccounts, IHostRoles
{
    /// <summary>Wraps the console's account and session stores so each answers for the home's people too.</summary>
    public static void Register(IServiceCollection services)
    {
        Decorate<IUserAccounts>(services, (sp, inner) => new ConsolePeople(inner, sp.GetRequiredService<FederatedUsers>(), () => sp.GetRequiredService<ConsoleHome>().Record?.AppId));
        Decorate<ISessionStore>(services, (sp, inner) => new ConsoleSessions(inner, sp.GetRequiredService<FederatedUsers>()));
        services.AddSingleton<IHostRoles>(sp => (ConsolePeople)sp.GetRequiredService<IUserAccounts>());
    }

    private static void Decorate<T>(IServiceCollection services, Func<IServiceProvider, T, T> wrap) where T : class
    {
        var descriptor = services.Last(d => d.ServiceType == typeof(T));
        services.Remove(descriptor);
        services.AddSingleton(sp =>
        {
            var inner = descriptor.ImplementationInstance as T
                ?? (descriptor.ImplementationFactory is { } factory ? (T)factory(sp) : (T)ActivatorUtilities.CreateInstance(sp, descriptor.ImplementationType!));
            return wrap(sp, inner);
        });
    }

    private string App => appId() ?? HomeRecord.DefaultApp;

    public UserRecord? Get(string id) => accounts.Get(id) ?? federated.Get(id);

    /// <summary>
    /// What <paramref name="userId"/> may do at the console: <c>admin</c> for an enabled account of its own (a disabled one signs in nowhere), the home's assignments in the console's app for a person
    /// of the home, and nothing for anyone else.
    /// </summary>
    public ServerRole RolesOf(string userId) =>
        accounts.Get(userId) is { } own ? (own.Enabled ? ServerRoles.Close(ServerRole.Admin) : ServerRole.None) : federated.RolesIn(userId, App);

    public UserRecord CreateUser(string displayName, string? email, bool emailVerified = false) => accounts.CreateUser(displayName, email, emailVerified);

    public UserRecord? FindByEmail(string? email) => accounts.FindByEmail(email);

    public UserRecord SetVerifiedEmail(string userId, string email) => accounts.SetVerifiedEmail(userId, email);

    public void AddCredential(string userId, string method, string subject, string? secret = null, string? label = null) => accounts.AddCredential(userId, method, subject, secret, label);

    public UserRecord? FindByCredential(string method, string subject) => accounts.FindByCredential(method, subject);

    public IReadOnlyList<UserCredentialRecord> CredentialsOf(string userId) => accounts.CredentialsOf(userId);

    public UserRecord UpsertFederated(string id, string displayName, string? email, bool emailVerified = false) => accounts.UpsertFederated(id, displayName, email, emailVerified);

    public void SetEnabled(string userId, bool enabled) => accounts.SetEnabled(userId, enabled);

    public IReadOnlyList<UserRecord> List() => accounts.List();

    public bool Any() => accounts.Any();

    public bool RemoveCredential(string userId, string credentialId) => accounts.RemoveCredential(userId, credentialId);
}

/// <summary>The console's sessions: those of its own accounts, and those of people who signed in through the identity home. One cookie names either; a session is looked for among its accounts' first.</summary>
public sealed class ConsoleSessions(ISessionStore accounts, FederatedUsers federated) : ISessionStore
{
    public SessionRecord Create(string userId) => accounts.Create(userId);

    public UserRecord? Resolve(string sessionId, IUserAccounts users) => accounts.Resolve(sessionId, users) ?? federated.Resolve(sessionId);

    public void Delete(string sessionId)
    {
        accounts.Delete(sessionId);
        federated.Delete(sessionId);
    }

    public void DeleteAllFor(string userId)
    {
        accounts.DeleteAllFor(userId);
        federated.DeleteAllFor(userId);
    }
}
