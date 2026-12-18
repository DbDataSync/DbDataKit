using System.Data.Common;

namespace DbDataKit.State;

/// <summary>
/// Accounts and their credentials on the <c>identity</c> module. One account, any number of credentials; an address is one account, and only an address a source vouches for is ever
/// matched on. An account holds no role: what a person may do is the identity home's role assignments and group mappings (a console's own accounts are its break-glass administrators).
/// Times come from the database's clock, ids are UUID v7 as 32 hex digits.
/// </summary>
public sealed class IdentityUserStore(StateDatabase database) : IUserAccounts
{
    private const string Module = IdentityModule.Name;
    private const string Columns = "id, display_name, email, enabled, created_at, email_key";

    private string NewId() => database.NewId().ToString("N");

    /// <summary>
    /// A new account. <paramref name="emailVerified"/> says whether the address is one its source vouches for (an administrator typed it, the domain gave it): only then it becomes the account's key
    /// and two sign-in methods can meet on it. An address nobody checked is stored for display and git attribution and is never matched on. A verified address another account already holds is
    /// refused (<see cref="AccountConflictException"/>).
    /// </summary>
    public UserRecord CreateUser(string displayName, string? email, bool emailVerified = false) =>
        database.Retry(() =>
        {
            var key = emailVerified ? RequireKey(email) : null;
            if (key is not null && FindByEmail(key) is { } holder)
                throw InUse(email!, holder);
            var user = new UserRecord(NewId(), displayName, email?.Trim(), Enabled: true, database.Time.GetUtcNow(), key);
            Insert(user, email);
            return user;
        });

    private void Insert(UserRecord user, string? email)
    {
        using var connection = database.OpenConnection();
        using var cmd = database.Command(Module, connection,
            "INSERT INTO {table:account} (id, display_name, email, email_key, enabled, created_at) VALUES ($id, $name, $email, $key, $enabled, $created);");
        cmd.Bind(database, "id", user.Id).Bind(database, "name", user.DisplayName).Bind(database, "email", user.Email, System.Data.DbType.String)
            .Bind(database, "key", user.EmailKey, System.Data.DbType.String).Bind(database, "enabled", user.Enabled)
            .Bind(database, "created", user.CreatedAtUtc);
        try { cmd.ExecuteNonQuery(); }
        catch (Exception ex) when (user.EmailKey is not null && IsDuplicate(ex))
        {
            // two sign-ins racing for the same address: the unique index decided, and the loser is told so
            throw new AccountConflictException($"The address '{email}' is already used by another account.", inner: ex);
        }
    }

    private static string RequireKey(string? email) =>
        AccountKey.Normalize(email) ?? throw new AccountConflictException($"'{email}' is not an email address (user@domain), so no account can be matched on it.");

    private static AccountConflictException InUse(string email, UserRecord holder) =>
        new($"The address '{email.Trim()}' is already used by another account ('{holder.DisplayName}'). One address is one account: use that account, or ask an administrator to change one of the two.", holder.Id);

    private static bool IsDuplicate(Exception ex) =>
        ex.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("duplicate", StringComparison.OrdinalIgnoreCase);

    public UserRecord? FindByEmail(string? email)
    {
        if (AccountKey.Normalize(email) is not { } key) return null;
        return database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, $"SELECT {Columns} FROM {{table:account}} WHERE email_key = $key;");
            cmd.Bind(database, "key", key);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? Read(reader) : null;
        });
    }

    public UserRecord SetVerifiedEmail(string userId, string email)
    {
        var key = RequireKey(email);
        if (FindByEmail(key) is { } holder && holder.Id != userId)
            throw InUse(email, holder);
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "UPDATE {table:account} SET email = $email, email_key = $key WHERE id = $id;");
            cmd.Bind(database, "email", email.Trim()).Bind(database, "key", key).Bind(database, "id", userId);
            try { cmd.ExecuteNonQuery(); }
            catch (Exception ex) when (IsDuplicate(ex)) { throw new AccountConflictException($"The address '{email}' is already used by another account.", inner: ex); }
        });
        return Get(userId) ?? throw new InvalidOperationException($"No user '{userId}'.");
    }

    public void AddCredential(string userId, string method, string subject, string? secret = null, string? label = null) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection,
                "INSERT INTO {table:credential} (id, account_id, method, subject, secret, label, created_at) VALUES ($id, $account, $method, $subject, $secret, $label, $created);");
            cmd.Bind(database, "id", NewId()).Bind(database, "account", userId).Bind(database, "method", method).Bind(database, "subject", subject)
                .Bind(database, "secret", secret, System.Data.DbType.String).Bind(database, "label", label, System.Data.DbType.String).Bind(database, "created", database.Time.GetUtcNow());
            cmd.ExecuteNonQuery();
        });

    public UserRecord? FindByCredential(string method, string subject) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using (var touch = database.Command(Module, connection, "UPDATE {table:credential} SET last_used_at = $now WHERE method = $method AND subject = $subject;"))
            {
                touch.Bind(database, "now", database.Time.GetUtcNow()).Bind(database, "method", method).Bind(database, "subject", subject);
                touch.ExecuteNonQuery();
            }

            using var cmd = database.Command(Module, connection, """
                SELECT a.id, a.display_name, a.email, a.enabled, a.created_at, a.email_key
                FROM {table:account} a JOIN {table:credential} c ON c.account_id = a.id
                WHERE c.method = $method AND c.subject = $subject;
                """);
            cmd.Bind(database, "method", method).Bind(database, "subject", subject);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? Read(reader) : null;
        });

    public UserRecord? Get(string id) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, $"SELECT {Columns} FROM {{table:account}} WHERE id = $id;");
            cmd.Bind(database, "id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? Read(reader) : null;
        });

    public IReadOnlyList<UserRecord> List() =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, $"SELECT {Columns} FROM {{table:account}} ORDER BY display_name;");
            using var reader = cmd.ExecuteReader();
            var users = new List<UserRecord>();
            while (reader.Read()) users.Add(Read(reader));
            return (IReadOnlyList<UserRecord>)users;
        });

    /// <summary>Whether anybody exists at all: what decides a fresh install is a fresh install.</summary>
    public bool Any() =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "SELECT CASE WHEN EXISTS (SELECT 1 FROM {table:account}) THEN 1 ELSE 0 END;");
            return Convert.ToInt32(cmd.ExecuteScalar()) == 1;
        });

    public IReadOnlyList<UserCredentialRecord> CredentialsOf(string userId) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection,
                "SELECT id, account_id, method, subject, secret, label, created_at, last_used_at FROM {table:credential} WHERE account_id = $account ORDER BY created_at;");
            cmd.Bind(database, "account", userId);
            using var reader = cmd.ExecuteReader();
            var credentials = new List<UserCredentialRecord>();
            while (reader.Read())
                credentials.Add(new UserCredentialRecord(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5), reader.Time(6), reader.NullableTime(7)));
            return (IReadOnlyList<UserCredentialRecord>)credentials;
        });

    /// <summary>
    /// An account under an id another system chose (the development administrator's fixed id), made on first use and kept in step after: the name follows, and a verified address is set when it
    /// changes.
    /// </summary>
    public UserRecord UpsertFederated(string id, string displayName, string? email, bool emailVerified = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (string.IsNullOrWhiteSpace(email)) { email = null; emailVerified = false; }
        if (Get(id) is not { } existing)
        {
            var key = emailVerified ? RequireKey(email) : null;
            if (key is not null && FindByEmail(key) is { } holder) throw InUse(email!, holder);
            database.Retry(() => Insert(new UserRecord(id, displayName, email?.Trim(), true, database.Time.GetUtcNow(), key), email));
            return Get(id)!;
        }

        if (emailVerified && AccountKey.Normalize(email) != existing.EmailKey) SetVerifiedEmail(id, email!);
        else if (email is not null && existing.EmailKey is null && existing.Email != email.Trim())
            Update(id, "email", email.Trim());
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "UPDATE {table:account} SET display_name = $name WHERE id = $id;");
            cmd.Bind(database, "id", id).Bind(database, "name", displayName);
            cmd.ExecuteNonQuery();
        });
        return Get(id)!;
    }

    public void SetEnabled(string userId, bool enabled) => Update(userId, "enabled", enabled);

    public bool RemoveCredential(string userId, string credentialId) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "DELETE FROM {table:credential} WHERE id = $id AND account_id = $account;");
            cmd.Bind(database, "id", credentialId).Bind(database, "account", userId);
            return cmd.ExecuteNonQuery() == 1;
        });

    // the column name is one of two literals chosen in this class, never operator input
    private void Update(string userId, string column, object value) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, $"UPDATE {{table:account}} SET {column} = $value WHERE id = $id;");
            cmd.Bind(database, "value", value).Bind(database, "id", userId);
            cmd.ExecuteNonQuery();
        });

    private static UserRecord Read(DbDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.Bool(3), reader.Time(4), reader.IsDBNull(5) ? null : reader.GetString(5));
}
