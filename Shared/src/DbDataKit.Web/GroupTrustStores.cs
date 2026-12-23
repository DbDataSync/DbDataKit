using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DbDataKit.State;

namespace DbDataKit.Web.Trust;

/// <summary>
/// The <c>trust</c> module: what a group of instances keeps as one server. Kept per group: the group's settings (its instance id and the values its servers
/// write for themselves), the group's key check and the secrets its clients keep on it (a published data source's login, encrypted with the group's key,
/// never in the clear), and, in the console's state, the join tokens it made.
/// </summary>
public static class TrustModule
{
    public const string Name = "trust";

    public static StateModule Module { get; } = new(
        Name,
        StateScopeKind.Group,
        [
            """
            -- The group's settings: its instance id, the wrong pairing attempts since the last good one, the certificate a self-signed group presents. A value under a name,
            -- written once or replaced only while it is still the value read.
            CREATE TABLE {table:setting} (
                name   {{key}} PRIMARY KEY,
                value  {{text}} NOT NULL
            );

            -- The clients paired with the group, one row each. public_key is the client's signing key (base64url); ceiling is the most the client may grant, as role names
            -- separated by commas; kind is console or another client kind. A pairing made through any instance holds for all of them.
            CREATE TABLE {table:paired_client} (
                id          {{key}} PRIMARY KEY,
                name        {{text}} NOT NULL,
                public_key  {{text}} NOT NULL,
                ceiling     {{text}} NOT NULL,
                kind        {{key}} NOT NULL,
                paired_at   {{time}} NOT NULL
            );

            -- The pairing codes waiting to be redeemed: the hash of each code (never the code), until when, and the most it lets the client grant (a role set as a number).
            CREATE TABLE {table:pairing_code} (
                hash        {{key}} PRIMARY KEY,
                expires_at  {{time}} NOT NULL,
                ceiling     {{int}} NOT NULL,
                label       {{text}} NULL
            );

            -- Which key a group's encrypted values are protected with: a known value encrypted with it, so an instance given another key refuses to start instead of failing every session.
            CREATE TABLE {table:group_key} (
                name         {{key}} PRIMARY KEY,
                check_value  {{text}} NOT NULL
            );

            -- A secret a client of the group keeps on it, by its full name (dbdatakit:gateway:managed-<client>:<name>); the value encrypted with the group's key, never in the clear.
            CREATE TABLE {table:group_secret} (
                name   {{key}} PRIMARY KEY,
                value  {{text}} NOT NULL
            );
            """,
            """
            -- Plan 24a UC04: the compatibility generation a client reported when it paired (null for a pairing made before, or by a client that does not say).
            ALTER TABLE {table:paired_client} {{addcolumn}} generation {{int}} NULL;
            """,
            """
            -- The join tokens a console made (its state keeps the module for itself): never the token, only its verifier, the public half of a key made from
            -- the token. product, ceiling (role names separated by commas) and group_name are what the token lets a server become; ended_at is the earliest of
            -- expires_at, spent_at and cancelled_at, so retention removes a token some time after it stopped working. row_version makes a change to one token
            -- atomic on every engine: two joins with one token cannot both spend it.
            CREATE TABLE {table:join_token} (
                id            {{key}} PRIMARY KEY,
                verifier      {{key}} NOT NULL,
                product       {{key}} NOT NULL,
                ceiling       {{text}} NOT NULL,
                group_name    {{key}} NULL,
                made_by       {{text}} NOT NULL,
                made_by_name  {{text}} NULL,
                made_at       {{time}} NOT NULL,
                expires_at    {{time}} NOT NULL,
                tries         {{int}} NOT NULL,
                spent_at      {{time}} NULL,
                cancelled_at  {{time}} NULL,
                ended_at      {{time}} NOT NULL,
                row_version   {{int}} NOT NULL
            );
            CREATE UNIQUE INDEX {index:join_token_by_verifier} ON {table:join_token}(verifier);
            """,
            """
            -- A server takes the console's token by the key in the published trust policy and trusts no client by pairing: the paired clients and the
            -- pairing codes waiting are gone with pairing.
            DROP TABLE {table:paired_client};
            DROP TABLE {table:pairing_code};
            """,
        ],
        // a join token is kept for a while after it ended, so a late join with it is still audited with who made it
        retention: [new RetentionRule("join_token", "ended_at")]);
}

/// <summary>A group's settings on the <c>trust</c> module: the same behaviour as <see cref="GroupSettings"/>.</summary>
public sealed class GroupSettings(StateDatabase database) : IGroupSettings
{
    private const string Module = TrustModule.Name;

    public string? Get(string name) => database.Retry(() =>
    {
        using var connection = database.OpenConnection();
        using var cmd = database.Command(Module, connection, "SELECT value FROM {table:setting} WHERE name = $name;");
        cmd.Bind(database, "name", name);
        return cmd.ExecuteScalar() as string;
    });

    public string Put(string name, string value, string? expected = null) => database.Retry(() =>
    {
        using var connection = database.OpenConnection();
        using (var write = database.Command(Module, connection, expected is null
            // another instance may write it first: its value is the group's, and the insert then does nothing
            ? database.Dialect.InsertOrIgnore("{table:setting}", "name, value", "$name, $value", "name")
            : "UPDATE {table:setting} SET value = $value WHERE name = $name AND value = $expected;"))
        {
            write.Bind(database, "name", name).Bind(database, "value", value);
            if (expected is not null) write.Bind(database, "expected", expected);
            write.ExecuteNonQuery();
        }

        using var read = database.Command(Module, connection, "SELECT value FROM {table:setting} WHERE name = $name;");
        read.Bind(database, "name", name);
        return (string)read.ExecuteScalar()!;
    });

    /// <summary>The names of the settings that start with <paramref name="prefix"/>, in order.</summary>
    public IReadOnlyList<string> Names(string prefix) => database.Retry(() =>
    {
        using var connection = database.OpenConnection();
        using var cmd = database.Command(Module, connection, "SELECT name FROM {table:setting};");
        var names = new List<string>();
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) names.Add(reader.GetString(0));
        return (IReadOnlyList<string>)[.. names.Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
    });

    /// <summary>Removes the setting; true when there was one.</summary>
    public bool Remove(string name) => database.Retry(() =>
    {
        using var connection = database.OpenConnection();
        using var cmd = database.Command(Module, connection, "DELETE FROM {table:setting} WHERE name = $name;");
        cmd.Bind(database, "name", name);
        return cmd.ExecuteNonQuery() > 0;
    });
}
