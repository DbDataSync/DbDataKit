using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Data.Common;

namespace DbDataKit.State;

/// <summary>
/// Server-side sessions on the <c>identity</c> module, so signing somebody out, or disabling them, takes effect on their next request. The session id is the bearer credential, 32 random bytes in hex. A session lasts
/// <see cref="SessionSettings.Length"/> from sign-in (use does not extend it); with an <see cref="SessionSettings.IdleTimeout"/>, one that was not used for that long is refused and removed (plan 13a U22).
/// </summary>
public sealed class IdentitySessionStore(StateDatabase database, SessionSettings? settings = null) : ISessionStore
{
    private const string Module = IdentityModule.Name;

    private readonly SessionSettings _settings = settings ?? SessionSettings.Default;

    public SessionRecord Create(string userId)
    {
        var now = database.Time.GetUtcNow();
        var session = new SessionRecord(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), userId, now + _settings.Length);
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "INSERT INTO {table:session} (id, account_id, created_at, expires_at, seen_at) VALUES ($id, $account, $created, $expires, $created);");
            cmd.Bind(database, "id", session.Id).Bind(database, "account", userId).Bind(database, "created", now).Bind(database, "expires", session.ExpiresAtUtc);
            cmd.ExecuteNonQuery();
        });
        return session;
    }

    /// <summary>
    /// The user a session belongs to, or null for an unknown or expired one, one that was idle for longer than the idle timeout, or a disabled user. The user is read fresh each time, so disabling somebody or changing
    /// their role takes effect on their next request. With an idle timeout, a use is recorded (at most once in a while: a tenth of the timeout, and not more often than a minute).
    /// </summary>
    public UserRecord? Resolve(string sessionId, IUserAccounts users)
    {
        var now = database.Time.GetUtcNow();
        var found = database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "SELECT account_id, expires_at, seen_at FROM {table:session} WHERE id = $id;");
            cmd.Bind(database, "id", sessionId);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? (UserId: reader.GetString(0), Expires: reader.Time(1), Seen: reader.NullableTime(2)) : default((string UserId, DateTimeOffset Expires, DateTimeOffset? Seen)?);
        });
        if (found is not var (userId, expires, seen) || expires <= now) return null;

        if (_settings.IdleTimeout is { } idle)
        {
            // a session made before the column existed has no use recorded: its sign-in is its last use
            var last = seen ?? expires - _settings.Length;
            if (now - last > idle)
            {
                Delete(sessionId);
                return null;
            }
            if (now - last > TimeSpan.FromTicks(Math.Min(idle.Ticks / 10, TimeSpan.FromMinutes(1).Ticks)))
                database.Retry(() =>
                {
                    using var connection = database.OpenConnection();
                    using var cmd = database.Command(Module, connection, "UPDATE {table:session} SET seen_at = $seen WHERE id = $id;");
                    cmd.Bind(database, "seen", now).Bind(database, "id", sessionId);
                    cmd.ExecuteNonQuery();
                });
        }
        return users.Get(userId) is { Enabled: true } user ? user : null;
    }

    public void Delete(string sessionId) => Run("DELETE FROM {table:session} WHERE id = $key;", sessionId);

    public void DeleteAllFor(string userId) => Run("DELETE FROM {table:session} WHERE account_id = $key;", userId);

    private void Run(string sql, string key) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, sql);
            cmd.Bind(database, "key", key);
            cmd.ExecuteNonQuery();
        });
}

/// <summary>Invitations on the <c>identity</c> module. The code is shown once and only its hash is kept. An invitation gives no role of its own: one of the identity home may carry grants, roles
/// in an app or on a server that the home assigns when it is redeemed.</summary>
public sealed class IdentityInviteStore(StateDatabase database) : IInviteStore
{
    private const string Module = IdentityModule.Name;
    private const string Columns = "id, account_id, created_by, created_at, expires_at, redeemed_at, email, grants";

    /// <summary>How long an invitation works unless its maker says otherwise: a day. An invitation that works for a month is a password with an expiry date nobody remembers.</summary>
    public static TimeSpan DefaultLifetime { get; } = TimeSpan.FromHours(24);

    public MintedInvite Create(string? forUserId = null, string? createdByUserId = null, TimeSpan? lifetime = null, string? email = null) =>
        Create(forUserId, createdByUserId, lifetime, email, []);

    /// <summary>As the other <c>Create</c>, for a new person who is given <paramref name="grants"/> when they redeem it (the identity home applies them).</summary>
    public MintedInvite Create(string? forUserId, string? createdByUserId, TimeSpan? lifetime, string? email, IReadOnlyList<InviteGrant> grants)
    {
        if (grants.Count > 0 && email is null) throw new ArgumentException("Only an invitation for a new person gives roles: one for an existing account adds a way in.", nameof(grants));
        // An invitation that makes a new account says whose: the address is the account's key. One that adds a way in to an existing account needs none.
        if (email is not null)
        {
            if (forUserId is not null) throw new ArgumentException("An invitation for an existing user carries no address: the account has its own.", nameof(email));
            if (AccountKey.Normalize(email) is null) throw new AccountConflictException($"'{email}' is not an email address (user@domain).");
            if (new IdentityUserStore(database).FindByEmail(email) is { } holder)
                throw new AccountConflictException(
                    $"The address '{email.Trim()}' already belongs to '{holder.DisplayName}'. One address is one account: invite that person for their existing account (the user's id is {holder.Id}) to add a way to sign in.", holder.Id);
        }

        var code = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var now = database.Time.GetUtcNow();
        var invite = new InviteRecord(database.NewId().ToString("N"), forUserId, createdByUserId, now, now + (lifetime ?? DefaultLifetime), null, email?.Trim()) { Grants = grants };
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection,
                "INSERT INTO {table:invite} (id, code_hash, account_id, created_by, email, created_at, expires_at, grants) VALUES ($id, $hash, $account, $by, $email, $created, $expires, $grants);");
            cmd.Bind(database, "id", invite.Id).Bind(database, "hash", Hash(code)).Bind(database, "account", forUserId, System.Data.DbType.String)
                .Bind(database, "by", createdByUserId, System.Data.DbType.String).Bind(database, "email", invite.Email, System.Data.DbType.String)
                .Bind(database, "created", invite.CreatedAtUtc).Bind(database, "expires", invite.ExpiresAtUtc)
                .Bind(database, "grants", grants.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(grants), System.Data.DbType.String);
            cmd.ExecuteNonQuery();
        });
        return new MintedInvite(invite, code);
    }

    /// <summary>The invitation a code opens, or null when it is unknown, used or past its time.</summary>
    public InviteRecord? Find(string code) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, $"SELECT {Columns} FROM {{table:invite}} WHERE code_hash = $hash;");
            cmd.Bind(database, "hash", Hash(code));
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;
            var invite = Read(reader);
            return invite is { RedeemedAtUtc: null } && invite.ExpiresAtUtc > database.Time.GetUtcNow() ? invite : null;
        });

    public bool Redeem(string inviteId, string userId) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "UPDATE {table:invite} SET redeemed_at = $now, redeemed_by = $account WHERE id = $id AND redeemed_at IS NULL;");
            cmd.Bind(database, "now", database.Time.GetUtcNow()).Bind(database, "account", userId).Bind(database, "id", inviteId);
            return cmd.ExecuteNonQuery() == 1;
        });

    public void DeleteBootstrapInvites() =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "DELETE FROM {table:invite} WHERE created_by IS NULL AND redeemed_at IS NULL;");
            cmd.ExecuteNonQuery();
        });

    public IReadOnlyList<InviteRecord> ListOutstanding() =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, $"SELECT {Columns} FROM {{table:invite}} WHERE redeemed_at IS NULL AND expires_at > $now ORDER BY created_at DESC;");
            cmd.Bind(database, "now", database.Time.GetUtcNow());
            using var reader = cmd.ExecuteReader();
            var invites = new List<InviteRecord>();
            while (reader.Read()) invites.Add(Read(reader));
            return (IReadOnlyList<InviteRecord>)invites;
        });

    private static InviteRecord Read(DbDataReader reader) => new(
        reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.Time(3), reader.Time(4), reader.NullableTime(5), reader.IsDBNull(6) ? null : reader.GetString(6))
    {
        Grants = reader.IsDBNull(7) ? [] : System.Text.Json.JsonSerializer.Deserialize<List<InviteGrant>>(reader.GetString(7)) ?? [],
    };

    private static string Hash(string code) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));
}

/// <summary>
/// Values that are used once, on the <c>identity</c> module, so any instance sharing the state can use what another put there, and only one of them can. A purpose keeps one
/// use's keys apart from another's. The clock is the database's.
/// </summary>
public sealed class IdentityOneTimeValues(StateDatabase database) : IOneTimeValues
{
    private const string Module = IdentityModule.Name;
    private static readonly TimeSpan SweepEvery = TimeSpan.FromMinutes(1);

    private long _nextSweepTicks;

    public void Hold(string purpose, string key, string value, DateTimeOffset expires)
    {
        Sweep();
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "INSERT INTO {table:one_time_value} (key_hash, purpose, value, expires_at) VALUES ($hash, $purpose, $value, $expires);");
            cmd.Bind(database, "hash", Hash(purpose, key)).Bind(database, "purpose", purpose).Bind(database, "value", value).Bind(database, "expires", expires);
            cmd.ExecuteNonQuery();
        });
    }

    /// <summary>The value held under the key, which is removed by being read: null when there is none, it has expired, or another caller took it first.</summary>
    public string? Take(string purpose, string key)
    {
        var hash = Hash(purpose, key);
        var now = database.Time.GetUtcNow();
        return database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            string? value;
            DateTimeOffset expires;
            using (var read = database.Command(Module, connection, "SELECT value, expires_at FROM {table:one_time_value} WHERE key_hash = $hash;"))
            {
                read.Bind(database, "hash", hash);
                using var reader = read.ExecuteReader();
                if (!reader.Read()) return null;
                value = reader.IsDBNull(0) ? null : reader.GetString(0);
                expires = reader.Time(1);
            }

            using var delete = database.Command(Module, connection, "DELETE FROM {table:one_time_value} WHERE key_hash = $hash;");
            delete.Bind(database, "hash", hash);
            // the delete is what decides: of two callers that both read the row, one removes it
            return delete.ExecuteNonQuery() != 1 ? null : expires > now ? value : null;
        });
    }

    /// <summary>Claims a key that may be used only once (a management token's id) and remembers it until <paramref name="forgetAfter"/>. False when another use got there first.</summary>
    public bool TryClaim(string purpose, string key, DateTimeOffset forgetAfter)
    {
        Sweep();
        var hash = Hash(purpose, key);
        return database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            try
            {
                using var insert = database.Command(Module, connection, "INSERT INTO {table:one_time_value} (key_hash, purpose, value, expires_at) VALUES ($hash, $purpose, NULL, $expires);");
                insert.Bind(database, "hash", hash).Bind(database, "purpose", purpose).Bind(database, "expires", forgetAfter);
                insert.ExecuteNonQuery();
                return true;
            }
            catch (DbException) when (Exists(connection, hash))
            {
                // the key is the primary key: another use got there first
                return false;
            }
        });
    }

    private bool Exists(DbConnection connection, string hash)
    {
        using var cmd = database.Command(Module, connection, "SELECT COUNT(*) FROM {table:one_time_value} WHERE key_hash = $hash;");
        cmd.Bind(database, "hash", hash);
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    private void Sweep()
    {
        var now = database.Time.GetUtcNow();
        var next = Interlocked.Read(ref _nextSweepTicks);
        if (now.UtcTicks < next || Interlocked.CompareExchange(ref _nextSweepTicks, (now + SweepEvery).UtcTicks, next) != next) return;
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "DELETE FROM {table:one_time_value} WHERE expires_at <= $now;");
            cmd.Bind(database, "now", now);
            cmd.ExecuteNonQuery();
        });
    }

    private static string Hash(string purpose, string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(purpose + "\n" + key)));
}
