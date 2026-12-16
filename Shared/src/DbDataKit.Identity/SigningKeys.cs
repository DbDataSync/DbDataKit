using System.Buffers.Text;
using System.Security.Cryptography;
using DbDataKit.State;

namespace DbDataKit.Identity;

/// <summary>How the host protects a private key at rest (the console's protected store, DPAPI, a key file). The home never stores a key unprotected, so there is no default.</summary>
public interface ISigningKeyProtector
{
    byte[] Protect(byte[] privateKey);
    byte[] Unprotect(byte[] protectedKey);
}

/// <summary>The keys the home signs tokens with: ES256 (ECDSA P-256), which every OpenID Connect library supports. One is current; a retired one stays out of the JWKS.</summary>
public sealed class SigningKeys(StateDatabase database, ISigningKeyProtector protector)
{
    private const string Module = IdentityModule.Name;

    public sealed record Key(string Kid, ECDsa Private);

    /// <summary>The newest key that is not retired, made on first use.</summary>
    public Key Current()
    {
        var found = Load(activeOnly: true).FirstOrDefault();
        return found ?? Rotate();
    }

    /// <summary>Makes a new current key. The older ones keep verifying (they stay in the JWKS) until <see cref="Retire"/>.</summary>
    public Key Rotate()
    {
        var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var kid = Convert.ToHexString(SHA256.HashData(ecdsa.ExportSubjectPublicKeyInfo()))[..16].ToLowerInvariant();
        var stored = Convert.ToBase64String(protector.Protect(ecdsa.ExportPkcs8PrivateKey()));
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "INSERT INTO {table:signing_key} (kid, private_key, created_at) VALUES ($kid, $key, $at);");
            cmd.Bind(database, "kid", kid);
            cmd.Bind(database, "key", stored);
            cmd.Bind(database, "at", database.Time.GetUtcNow());
            cmd.ExecuteNonQuery();
        });
        return new Key(kid, ecdsa);
    }

    /// <summary>The key with that id, if it is not retired (what verifies a token the home issued).</summary>
    public Key? Find(string kid) => Load(activeOnly: true).FirstOrDefault(k => k.Kid == kid);

    public void Retire(string kid) => database.Retry(() =>
    {
        using var connection = database.OpenConnection();
        using var cmd = database.Command(Module, connection, "UPDATE {table:signing_key} SET retired_at = $at WHERE kid = $kid AND retired_at IS NULL;");
        cmd.Bind(database, "kid", kid);
        cmd.Bind(database, "at", database.Time.GetUtcNow());
        cmd.ExecuteNonQuery();
    });

    /// <summary>
    /// Protects every stored key that <paramref name="previous"/> opens again with this protector, retired ones too, in one transaction, and returns how many
    /// it wrote. A key this protector opens already is left as it is, so two hosts that do this at once over one state both end with every key under this
    /// protector. A key neither opens throws <see cref="CryptographicException"/> and nothing is written.
    /// </summary>
    public int Reprotect(ISigningKeyProtector previous) => database.Retry(() =>
    {
        using var connection = database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        var rows = new List<(string Kid, string Stored)>();
        using (var read = database.Command(Module, connection, transaction, "SELECT kid, private_key FROM {table:signing_key};"))
        {
            using var reader = read.ExecuteReader();
            while (reader.Read()) rows.Add((reader.GetString(0), reader.GetString(1)));
        }
        var written = 0;
        foreach (var (kid, stored) in rows)
        {
            var bytes = Convert.FromBase64String(stored);
            if (Opens(protector, bytes)) continue;
            var plain = previous.Unprotect(bytes);
            try
            {
                using var write = database.Command(Module, connection, transaction, "UPDATE {table:signing_key} SET private_key = $key WHERE kid = $kid;");
                write.Bind(database, "kid", kid);
                write.Bind(database, "key", Convert.ToBase64String(protector.Protect(plain)));
                write.ExecuteNonQuery();
                written++;
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        transaction.Commit();
        return written;
    });

    private static bool Opens(ISigningKeyProtector with, byte[] stored)
    {
        try
        {
            CryptographicOperations.ZeroMemory(with.Unprotect(stored));
            return true;
        }
        catch (CryptographicException) { return false; }
    }

    /// <summary>The public halves of every key that is not retired, as a JSON Web Key Set.</summary>
    public object Jwks() => new
    {
        keys = Load(activeOnly: true).Select(k =>
        {
            var p = k.Private.ExportParameters(false);
            return new { kty = "EC", crv = "P-256", use = "sig", alg = "ES256", kid = k.Kid, x = Base64Url.EncodeToString(p.Q.X!), y = Base64Url.EncodeToString(p.Q.Y!) };
        }).ToList(),
    };

    private List<Key> Load(bool activeOnly) => database.Retry(() =>
    {
        using var connection = database.OpenConnection();
        using var cmd = database.Command(Module, connection, activeOnly
            ? "SELECT kid, private_key FROM {table:signing_key} WHERE retired_at IS NULL ORDER BY created_at DESC, kid;"
            : "SELECT kid, private_key FROM {table:signing_key} ORDER BY created_at DESC, kid;");
        using var reader = cmd.ExecuteReader();
        var keys = new List<Key>();
        while (reader.Read())
        {
            var ecdsa = ECDsa.Create();
            ecdsa.ImportPkcs8PrivateKey(protector.Unprotect(Convert.FromBase64String(reader.GetString(1))), out _);
            keys.Add(new Key(reader.GetString(0), ecdsa));
        }
        return keys;
    });
}
