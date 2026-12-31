using System.Security.Cryptography;
using System.Text.Json;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataKit.Identity;

/// <summary>
/// The <c>federation</c> module: what a console keeps about the identity home it signs people in through and the people who signed in through it. They are not accounts of the console:
/// <c>federated_person</c> holds the home's word on each (their name, address and the roles the home gave them, replaced at each sign-in and refresh), <c>home_session</c> is a console
/// session that came from the home, with the refresh token that asks the home again and the id token that tells the home whose session to end at sign-out (both kept protected by the host,
/// never as the home gave them), and <c>identity_home</c> is the one home the console signs people in through, which its join with a Gateway set up.
/// </summary>
public static class FederationModule
{
    public const string Name = "federation";

    public static StateModule Module { get; } = new(
        Name,
        StateScopeKind.Install,
        [
            """
            CREATE TABLE {table:federated_role} (
                account_id  {{key}} PRIMARY KEY REFERENCES {table:identity.account}(id),
                roles       {{json}} NOT NULL,   -- the dbdata_roles claim
                updated_at  {{time}} NOT NULL
            );

            CREATE TABLE {table:federated_session} (
                session_id    {{key}} PRIMARY KEY,
                account_id    {{key}} NOT NULL,
                refresh_token {{text}} NULL,
                id_token      {{text}} NULL,
                refreshed_at  {{time}} NOT NULL
            );
            CREATE INDEX {index:federated_session_by_account} ON {table:federated_session}(account_id);
            """,
            """
            -- People who sign in through the home are no accounts of the console: their sessions and the home's word on them are kept here, apart from the console's own accounts.
            DROP TABLE {table:federated_role};
            DROP TABLE {table:federated_session};

            -- A person as the home last described them: id is the home's user id (the subject of its tokens), roles the dbdata_roles claim.
            CREATE TABLE {table:federated_person} (
                id             {{key}} PRIMARY KEY,
                display_name   {{text}} NOT NULL,
                email          {{text}} NULL,
                email_verified {{bool}} NOT NULL,
                roles          {{json}} NOT NULL,
                updated_at     {{time}} NOT NULL
            );

            -- A console session of a person who signed in through the home: the cookie names id, as it names a session of an account.
            CREATE TABLE {table:home_session} (
                id            {{key}} PRIMARY KEY,
                person_id     {{key}} NOT NULL REFERENCES {table:federated_person}(id),
                created_at    {{time}} NOT NULL,
                expires_at    {{time}} NOT NULL,
                seen_at       {{time}} NOT NULL,
                refresh_token {{text}} NULL,
                id_token      {{text}} NULL,
                refreshed_at  {{time}} NOT NULL
            );
            CREATE INDEX {index:home_session_by_person} ON {table:home_session}(person_id);

            -- The identity home this console signs people in through: one row at most. server is the Gateway's instance id, issuer where browsers are sent, address where the console
            -- reaches the home itself (its address on the network the two share), certificate the fingerprint of the certificate the home presents there, client the id the home
            -- registered this console under (its secret is in the console's secret store), app the app the console's roles are assigned in.
            CREATE TABLE {table:identity_home} (
                slot         {{key}} PRIMARY KEY,
                server       {{key}} NOT NULL,
                issuer       {{text}} NOT NULL,
                address      {{text}} NOT NULL,
                certificate  {{key}} NULL,
                client       {{key}} NOT NULL,
                app          {{key}} NOT NULL,
                created_at   {{time}} NOT NULL
            );
            """,
        ],
        dependsOn: [IdentityModule.Module],
        retention: [new RetentionRule("home_session", "expires_at")]);
}

/// <summary>The identity home a console signs people in through, as its join with a Gateway recorded it.</summary>
/// <param name="Server">The instance id of the Gateway whose identity module the home is.</param>
/// <param name="Issuer">The home's address as people's browsers reach it, which is its issuer.</param>
/// <param name="Address">Where the console reaches the home itself: the issuer's path at the Gateway's address on the network the console and the Gateway share. The same as <paramref name="Issuer"/> when they are one.</param>
/// <param name="CertificateFingerprint">The fingerprint of the certificate the home presents at <paramref name="Address"/>, which the console accepts there; null: the machine's trust decides.</param>
/// <param name="ClientId">The id the home registered this console under.</param>
/// <param name="AppId">The app the console's roles are assigned in at the home (<c>app:&lt;AppId&gt;</c>).</param>
public sealed record HomeRecord(string Server, Uri Issuer, Uri Address, string? CertificateFingerprint, string ClientId, string AppId = HomeRecord.DefaultApp)
{
    /// <summary>The app a console's roles are assigned in.</summary>
    public const string DefaultApp = "console";
}

/// <summary>
/// How long the home's word on a person's roles is trusted inside a session.
/// </summary>
/// <param name="RefreshInterval">How often a session's roles are read again from the home: the first request after this much time asks. A role removed at the home applies within this interval (plus the time that request takes).</param>
/// <param name="Grace">How much longer the last roles are kept when the home cannot be asked. Past <c>RefreshInterval + Grace</c> since the last answer the person holds no role on any server (their sign-in to the console itself stays).</param>
/// <param name="RetryAfterFailure">How soon after an unreachable home the next request asks again, so a home that is down does not make every request wait for it.</param>
/// <param name="Protect">Keeps a secret for the state database (the host's data protection); the home's tokens are never written as they are.</param>
/// <param name="Unprotect">Reads what <paramref name="Protect"/> kept.</param>
public sealed record FederationPolicy(TimeSpan RefreshInterval, TimeSpan Grace, TimeSpan RetryAfterFailure, Func<string, string> Protect, Func<string, string> Unprotect)
{
    public static readonly TimeSpan DefaultRefreshInterval = TimeSpan.FromMinutes(5), DefaultGrace = TimeSpan.FromMinutes(10), DefaultRetryAfterFailure = TimeSpan.FromSeconds(30);

    /// <summary>The defaults, with the host's protection of secrets.</summary>
    public static FederationPolicy With(Func<string, string> protect, Func<string, string> unprotect) => new(DefaultRefreshInterval, DefaultGrace, DefaultRetryAfterFailure, protect, unprotect);
}

/// <summary>What a request's refresh of a session's roles came to.</summary>
public enum RefreshOutcome
{
    /// <summary>The session is not one that came from the home: nothing to ask.</summary>
    NotFederated,
    /// <summary>Asked recently enough, or the home could not be asked just now and the last answer still stands.</summary>
    Current,
    /// <summary>The home answered; the roles are what it said.</summary>
    Refreshed,
    /// <summary>The home could not be asked and its last answer is older than the interval and the grace: the person holds no role on any server until it answers.</summary>
    Lapsed,
    /// <summary>The home said no (the person has no role on this console any more, is disabled, or the sign-in was ended there): the session is ended here.</summary>
    Ended,
}

/// <summary>
/// People who sign in to a console through the identity home. They have no account here, no password and no passkey: each is kept under the home's user id (so every audit entry and token
/// names the same user in every console and server), with the roles the home gave them: in the console's app (<c>app:&lt;appId&gt;</c>, what they may do at the console) and on each server. Their sessions are kept here too, apart from the sessions of the console's own accounts, and end when the home says so.
/// Design: Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in
/// </summary>
public sealed class FederatedUsers(StateDatabase database, FederationPolicy policy, SessionSettings? sessions = null, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? database.Time;
    private readonly SessionSettings _sessions = sessions ?? SessionSettings.Default;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> _failedAt = new(StringComparer.Ordinal);

    private const string Module = FederationModule.Name;

    // ---- the home ----

    /// <summary>The home this console signs people in through, or null while no Gateway has set one up.</summary>
    public HomeRecord? Home() => database.Retry(() =>
    {
        using var connection = database.OpenConnection();
        using var cmd = database.Command(Module, connection, "SELECT server, issuer, address, certificate, client, app FROM {table:identity_home};");
        using var reader = cmd.ExecuteReader();
        return reader.Read()
            ? new HomeRecord(reader.GetString(0), new Uri(reader.GetString(1)), new Uri(reader.GetString(2)), reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4), reader.GetString(5))
            : null;
    });

    /// <summary>
    /// Records the home, replacing the one before. Another home, or another client at it, ends every session the earlier one signed in; the same home at a new address or with a new certificate
    /// keeps them, as its refresh tokens still hold. A home at another Gateway also takes away the roles the earlier one gave its people, who are kept by name for the audit.
    /// </summary>
    public void SetHome(HomeRecord home)
    {
        var before = Home();
        var another = before is null || before.Server != home.Server || before.ClientId != home.ClientId;
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            // one transaction: a home that cannot be recorded leaves the earlier one, its sessions and its roles as they were
            using var transaction = database.BeginTransaction(connection, Module);
            void Run(string sql)
            {
                using var cmd = database.Command(Module, connection, transaction, sql);
                cmd.ExecuteNonQuery();
            }
            if (another) Run("DELETE FROM {table:home_session};");
            if (before is not null && before.Server != home.Server) Run(NoRoles);
            Run("DELETE FROM {table:identity_home};");
            using var insert = database.Command(Module, connection, transaction,
                "INSERT INTO {table:identity_home} (slot, server, issuer, address, certificate, client, app, created_at) VALUES ('home', $server, $issuer, $address, $certificate, $client, $app, $at);");
            insert.Bind(database, "server", home.Server).Bind(database, "issuer", home.Issuer.AbsoluteUri).Bind(database, "address", home.Address.AbsoluteUri)
                .Bind(database, "certificate", home.CertificateFingerprint, System.Data.DbType.String).Bind(database, "client", home.ClientId).Bind(database, "app", home.AppId).Bind(database, "at", _clock.GetUtcNow());
            insert.ExecuteNonQuery();
            transaction.Commit();
        });
    }

    private const string NoRoles = "UPDATE {table:federated_person} SET roles = CAST('{}' AS {{json}});";

    /// <summary>Forgets the home: the console signs nobody in through it any more, every session it signed in ends and its people hold no role here.</summary>
    public void ClearHome() => database.Retry(() =>
    {
        using var connection = database.OpenConnection();
        foreach (var sql in new[] { "DELETE FROM {table:home_session};", "DELETE FROM {table:identity_home};", NoRoles })
        {
            using var cmd = database.Command(Module, connection, sql);
            cmd.ExecuteNonQuery();
        }
    });

    // ---- people ----

    /// <summary>
    /// Keeps the person as the home describes them and returns who they are here, or null when the home gives them no role in the console's app <paramref name="appId"/> (they may sign in to the
    /// home and still not to here). Such a person's sessions and what the home said of them before are dropped.
    /// </summary>
    public UserRecord? SignIn(HomeIdentity identity, string appId = HomeRecord.DefaultApp)
    {
        if (!identity.Roles.TryGetValue("app:" + appId, out var names) || names.Count == 0)
        {
            Forget(identity.UserId);
            return null;
        }
        var now = _clock.GetUtcNow();
        var name = string.IsNullOrWhiteSpace(identity.Name) ? identity.UserId : identity.Name;
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using (var update = database.Command(Module, connection,
                "UPDATE {table:federated_person} SET display_name = $name, email = $email, email_verified = $verified, roles = CAST($roles AS {{json}}), updated_at = $at WHERE id = $id;"))
            {
                Person(update, identity, name, now);
                if (update.ExecuteNonQuery() == 1) return;
            }
            using var insert = database.Command(Module, connection,
                "INSERT INTO {table:federated_person} (id, display_name, email, email_verified, roles, updated_at) VALUES ($id, $name, $email, $verified, CAST($roles AS {{json}}), $at);");
            Person(insert, identity, name, now);
            insert.ExecuteNonQuery();
        });
        return Get(identity.UserId);
    }

    private void Person(System.Data.Common.DbCommand cmd, HomeIdentity identity, string name, DateTimeOffset now) =>
        cmd.Bind(database, "id", identity.UserId).Bind(database, "name", name).Bind(database, "email", identity.Email, System.Data.DbType.String)
            .Bind(database, "verified", identity.EmailVerified && identity.Email is not null).Bind(database, "roles", JsonSerializer.Serialize(identity.Roles)).Bind(database, "at", now);

    /// <summary>A person who signed in through the home, as a user of this console, or null for an id the home never signed in here.</summary>
    public UserRecord? Get(string id)
    {
        var row = database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "SELECT display_name, email, email_verified, updated_at FROM {table:federated_person} WHERE id = $id;");
            cmd.Bind(database, "id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ((string, string?, bool, DateTimeOffset)?)(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.Bool(2), reader.Time(3)) : null;
        });
        if (row is not var (name, email, verified, at)) return null;
        return new UserRecord(id, name, email, Enabled: true, at, verified ? AccountKey.Normalize(email) : null);
    }

    /// <summary>
    /// What the home last said the person holds in the console's app <paramref name="appId"/> (<c>app:&lt;appId&gt;</c>), with what each role implies: what they may do at the console. None for an id the
    /// home never signed in here, or one it gave no role there; a role name that is not a server role gives nothing.
    /// </summary>
    public ServerRole RolesIn(string id, string appId = HomeRecord.DefaultApp)
    {
        var json = database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "SELECT roles FROM {table:federated_person} WHERE id = $id;");
            cmd.Bind(database, "id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? reader.GetString(0) : null;
        });
        if (json is null) return ServerRole.None;
        var held = JsonSerializer.Deserialize<Dictionary<string, string[]>>(json) ?? [];
        var roles = ServerRole.None;
        if (held.TryGetValue("app:" + appId, out var names))
            foreach (var name in names)
                if (ServerRoles.TryParse([name], out var one)) roles |= one;
        return ServerRoles.Close(roles);
    }

    /// <summary>What the home says the user holds on <paramref name="serverId"/> and on each of its Build projects; null when the user does not sign in through the home (their roles are the console's).</summary>
    public ServerRolesOf? RolesOn(string userId, string serverId)
    {
        var row = database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "SELECT roles, updated_at FROM {table:federated_person} WHERE id = $id;");
            cmd.Bind(database, "id", userId);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? (Json: reader.GetString(0), At: reader.Time(1)) : ((string Json, DateTimeOffset At)?)null;
        });
        if (row is not { } found) return null;
        // The home's word does not last forever: past the interval and the grace without an answer, nothing is held on any server.
        if (_clock.GetUtcNow() - found.At > policy.RefreshInterval + policy.Grace) return new ServerRolesOf(ServerRole.None, new Dictionary<string, ServerRole>());
        var held = JsonSerializer.Deserialize<Dictionary<string, string[]>>(found.Json) ?? [];
        ServerRole Parse(string key) => held.TryGetValue(key, out var names) && ServerRoles.TryParse(names, out var r) ? ServerRoles.Close(r) : ServerRole.None;
        var prefix = $"server:{serverId}/";
        var projects = held.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToDictionary(k => k[prefix.Length..], Parse);
        return new ServerRolesOf(Parse($"server:{serverId}"), projects);
    }

    // ---- sessions ----

    /// <summary>Starts a console session for a person who just signed in through the home, keeping the grant so their roles can be asked for again and their sign-out can end the home's session.</summary>
    public SessionRecord Start(string personId, HomeGrant grant)
    {
        var now = _clock.GetUtcNow();
        var session = new SessionRecord(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), personId, now + _sessions.Length);
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using (var expired = database.Command(Module, connection, "DELETE FROM {table:home_session} WHERE expires_at <= $now;"))
            {
                expired.Bind(database, "now", now);
                expired.ExecuteNonQuery();
            }
            using var insert = database.Command(Module, connection,
                "INSERT INTO {table:home_session} (id, person_id, created_at, expires_at, seen_at, refresh_token, id_token, refreshed_at) VALUES ($id, $person, $now, $expires, $now, $refresh, $idToken, $now);");
            insert.Bind(database, "id", session.Id).Bind(database, "person", personId).Bind(database, "now", now).Bind(database, "expires", session.ExpiresAtUtc);
            insert.Bind(database, "refresh", grant.RefreshToken is null ? null : policy.Protect(grant.RefreshToken), System.Data.DbType.String);
            insert.Bind(database, "idToken", grant.IdToken is null ? null : policy.Protect(grant.IdToken), System.Data.DbType.String);
            insert.ExecuteNonQuery();
        });
        return session;
    }

    /// <summary>
    /// The person a session from the home belongs to, or null for an unknown or expired one, or one idle for longer than the install's idle timeout. As with a session of an account, a use is
    /// recorded at most once in a while.
    /// </summary>
    public UserRecord? Resolve(string sessionId)
    {
        var now = _clock.GetUtcNow();
        var found = database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "SELECT person_id, expires_at, seen_at FROM {table:home_session} WHERE id = $id;");
            cmd.Bind(database, "id", sessionId);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ((string, DateTimeOffset, DateTimeOffset)?)(reader.GetString(0), reader.Time(1), reader.Time(2)) : null;
        });
        if (found is not var (person, expires, seen) || expires <= now) return null;
        if (_sessions.IdleTimeout is { } idle)
        {
            if (now - seen > idle)
            {
                Delete(sessionId);
                return null;
            }
            if (now - seen > TimeSpan.FromTicks(Math.Min(idle.Ticks / 10, TimeSpan.FromMinutes(1).Ticks)))
                Run("UPDATE {table:home_session} SET seen_at = $at WHERE id = $id;", ("at", now), ("id", sessionId));
        }
        return Get(person);
    }

    /// <summary>Ends one session from the home.</summary>
    public void Delete(string sessionId)
    {
        Run("DELETE FROM {table:home_session} WHERE id = $id;", ("id", sessionId));
        _failedAt.TryRemove(sessionId, out _);
    }

    /// <summary>Drops a person the home no longer lets in here: their sessions and what the home said of them.</summary>
    private void Forget(string personId)
    {
        DeleteAllFor(personId);
        Run("DELETE FROM {table:federated_person} WHERE id = $id;", ("id", personId));
    }

    /// <summary>Ends every session of a person.</summary>
    public void DeleteAllFor(string personId) => Run("DELETE FROM {table:home_session} WHERE person_id = $id;", ("id", personId));

    private void Run(string sql, params (string Name, object Value)[] values) => database.Retry(() =>
    {
        using var connection = database.OpenConnection();
        using var cmd = database.Command(Module, connection, sql);
        foreach (var (name, value) in values) cmd.Bind(database, name, value);
        cmd.ExecuteNonQuery();
    });

    private sealed record Held(string PersonId, string? RefreshToken, string? IdToken, DateTimeOffset RefreshedAt);

    private Held? Read(string sessionId) => database.Retry(() =>
    {
        using var connection = database.OpenConnection();
        using var cmd = database.Command(Module, connection, "SELECT person_id, refresh_token, id_token, refreshed_at FROM {table:home_session} WHERE id = $id AND expires_at > $now;");
        cmd.Bind(database, "id", sessionId).Bind(database, "now", _clock.GetUtcNow());
        using var reader = cmd.ExecuteReader();
        return reader.Read()
            ? new Held(reader.GetString(0), reader.IsDBNull(1) ? null : policy.Unprotect(reader.GetString(1)), reader.IsDBNull(2) ? null : policy.Unprotect(reader.GetString(2)), reader.Time(3))
            : null;
    });

    /// <summary>
    /// Reads the person's roles from the home again when the last answer for this session is older than <see cref="FederationPolicy.RefreshInterval"/>. Called on a request that carries the session; one at a time per session (a refresh token
    /// works once). The roles are lowered by the console's ceiling afterwards exactly as at sign-in: this only replaces what the home's word was, never what a console grants.
    /// </summary>
    public async Task<RefreshOutcome> RefreshAsync(OpenIdClient client, string sessionId, CancellationToken ct, string appId = HomeRecord.DefaultApp)
    {
        if (Read(sessionId) is not { } first) return RefreshOutcome.NotFederated;
        if (_clock.GetUtcNow() - first.RefreshedAt < policy.RefreshInterval) return RefreshOutcome.Current;
        if (_failedAt.TryGetValue(sessionId, out var failed) && _clock.GetUtcNow() - failed < policy.RetryAfterFailure) return Standing(first);

        var gate = _locks.GetOrAdd(sessionId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            // another request may have refreshed while this one waited
            if (Read(sessionId) is not { } held) return RefreshOutcome.Ended;
            if (_clock.GetUtcNow() - held.RefreshedAt < policy.RefreshInterval) return RefreshOutcome.Current;
            if (held.RefreshToken is null) return Standing(held);   // the home gave no refresh token: nothing can renew the roles, so they lapse after the interval and the grace
            try
            {
                var (identity, grant) = await client.RefreshAsync(held.RefreshToken, ct);
                _failedAt.TryRemove(sessionId, out _);
                // a token that names someone else is not this session's person
                if (identity.UserId != held.PersonId) return End(sessionId, held.PersonId, everySession: true);
                if (SignIn(identity, appId) is null) return End(sessionId, held.PersonId, everySession: true);
                Run("UPDATE {table:home_session} SET refresh_token = $refresh, id_token = $idToken, refreshed_at = $at WHERE id = $id;",
                    ("refresh", grant.RefreshToken is null ? DBNull.Value : policy.Protect(grant.RefreshToken)), ("idToken", grant.IdToken is null ? DBNull.Value : policy.Protect(grant.IdToken)),
                    ("at", _clock.GetUtcNow()), ("id", sessionId));
                return RefreshOutcome.Refreshed;
            }
            catch (OpenIdClientException e) when (e.HomeRefused)
            {
                _failedAt.TryRemove(sessionId, out _);
                return End(sessionId, held.PersonId);
            }
            catch (OpenIdClientException)
            {
                _failedAt[sessionId] = _clock.GetUtcNow();
                return Standing(held);
            }
        }
        finally { gate.Release(); }
    }

    private RefreshOutcome Standing(Held held) => _clock.GetUtcNow() - held.RefreshedAt > policy.RefreshInterval + policy.Grace ? RefreshOutcome.Lapsed : RefreshOutcome.Current;

    /// <summary>Ends a session (every session of the person when the home gave them no access here).</summary>
    private RefreshOutcome End(string sessionId, string personId, bool everySession = false)
    {
        if (everySession) DeleteAllFor(personId); else Delete(sessionId);
        _failedAt.TryRemove(sessionId, out _);
        return RefreshOutcome.Ended;
    }

    /// <summary>
    /// Signing out of the console: ends the session and returns where to send the browser to end the person's session at the home (OpenID Connect RP-Initiated Logout), or null for a session that
    /// did not come from the home or a home with no end-session endpoint (or one that cannot be reached for its address: the console's own session is ended either way).
    /// </summary>
    public async Task<string?> SignOutAsync(OpenIdClient? client, string sessionId, CancellationToken ct)
    {
        var held = Read(sessionId);
        if (held is null) return null;
        End(sessionId, held.PersonId);
        if (client is null) return null;
        try { return (await client.EndSessionUriAsync(held.IdToken, null, ct))?.AbsoluteUri; }
        catch (OpenIdClientException) { return null; }
    }
}
