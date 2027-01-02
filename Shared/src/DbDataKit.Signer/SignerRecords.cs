using System.Text.Json;
using System.Text.Json.Serialization;

namespace DbDataKit.Signer;

/// <summary>A join token the signer recorded when the console made it.</summary>
/// <param name="Verifier">The base64url Ed25519 public key made from the token, which checks the join's proof.</param>
/// <param name="Product">The product the token joins (<c>runner</c>, <c>proxy-x64</c>, <c>host</c>).</param>
/// <param name="Group">The group the token joins; null for none.</param>
/// <param name="Ceiling">The role names of the console's ceiling on the peer that joins.</param>
/// <param name="ExpiresAt">When the token stops working.</param>
/// <param name="RecordedAt">When the signer recorded it.</param>
/// <param name="SpentAt">When a join spent it; null while it waits.</param>
/// <param name="CancelledAt">When the console cancelled it; null when it did not.</param>
/// <param name="Machine">For a machine's token, the machine it joins, which the host's certificate names; null for a server's.</param>
public sealed record SignerTokenRow(string Verifier, string Product, string? Group, string[] Ceiling, DateTimeOffset ExpiresAt, DateTimeOffset RecordedAt,
    DateTimeOffset? SpentAt = null, DateTimeOffset? CancelledAt = null, string? Machine = null);

/// <summary>A certificate the signer issued.</summary>
/// <param name="Serial">Its serial (upper-case hex).</param>
/// <param name="Fingerprint">The SHA-256 of the certificate, 64 lower-case hex digits.</param>
/// <param name="Name">The peer it names (<c>spiffe://suite.example.com/runner/eu/runner-1</c>).</param>
/// <param name="Instance">The peer's instance.</param>
/// <param name="NotAfter">When it ends.</param>
/// <param name="IssuedAt">When the signer issued it.</param>
/// <param name="RevokedAt">When it was revoked; null while it stands.</param>
/// <param name="HostKey">For a host's certificate, the host service's own base64url Ed25519 key its join named; null otherwise.</param>
/// <param name="Machine">For a host's certificate, the machine it names, as the join token named it; null otherwise.</param>
public sealed record SignerCertificateRow(string Serial, string Fingerprint, string Name, string Instance, DateTimeOffset NotAfter, DateTimeOffset IssuedAt,
    DateTimeOffset? RevokedAt = null, string? HostKey = null, string? Machine = null)
{
    /// <summary>The role names of the console's ceiling on the peer, from the join token it joined with; a renewal keeps them, and every policy names them
    /// for <see cref="Name"/>. Null for a peer with no roles.</summary>
    public string[]? Ceiling { get; init; }
}

/// <summary>A zone's seal key the signer made and gave to the host of its cluster's first node; the signer keeps only that it did, never the key.</summary>
/// <param name="Zone">The zone.</param>
/// <param name="Machine">The machine of the node whose host it was given to.</param>
/// <param name="GivenAt">When the signer gave it.</param>
/// <param name="SetUpAt">When the host said the cluster was set up under it; null before. From then on a host of the cluster gives the key, and the
/// signer makes none for the zone.</param>
/// <param name="Cluster">The id of the cluster that host set up last, which every host of the zone compares its node's with; null before, and in
/// a record of a set-up made before the signer kept it.</param>
public sealed record SignerSealRow(string Zone, string Machine, DateTimeOffset GivenAt, DateTimeOffset? SetUpAt = null, string? Cluster = null);

/// <summary>The policy the signer signs: its number, the digest of what it says, the text it was read from, and when the signer found it was restored.</summary>
public sealed record SignerPolicyRow(long Sequence, string Digest, string? Text, DateTimeOffset? RestoredAt = null)
{
    /// <summary>The ODBC proxies the policy listed, so a part exported on the signer's machine lists them as the console's did.</summary>
    public DbDataKit.Trust.JoinedProxy[]? Proxies { get; init; }
}

/// <summary>What the signer keeps of the suite: <c>signer-records.json</c> in its folder (format <c>signer-records/1</c>).</summary>
public sealed class SignerBook
{
    public string Schema { get; set; } = SignerRecords.Schema;

    public List<SignerTokenRow> Tokens { get; set; } = [];

    public List<SignerCertificateRow> Certificates { get; set; } = [];

    public SignerPolicyRow? Policy { get; set; }

    public List<SignerSealRow> Seals { get; set; } = [];

    /// <summary>The nonces of the peers' proofs the signer took, kept for <see cref="DbDataKit.Trust.PeerProof.NonceLife"/>, so a proof is not taken
    /// twice, also across a restart of the signer.</summary>
    public List<SignerNonceRow> Nonces { get; set; } = [];
}

/// <summary>A nonce of a peer's proof the signer took, and when.</summary>
public sealed record SignerNonceRow(string Nonce, DateTimeOffset At);

/// <summary>
/// The signer's records, one JSON file in the signer's folder, written whole under a lock file so two processes on one folder (the running service and
/// a command on its machine) never write over each other. A record that ended long ago is dropped when the file is next written: a token a day after it
/// ended, a certificate a day after its end, a proof's nonce once a proof with it would be refused for its time.
/// Design: docs/suite-trust.md#the-signer
/// </summary>
public sealed class SignerRecords(string folder, TimeProvider? clock = null) : IDisposable
{
    public const string Schema = "signer-records/1";
    public const string FileName = "signer-records.json";
    /// <summary>The lock file beside the records, held while one process changes them.</summary>
    public const string LockName = "signer-records.lock";
    private static readonly TimeSpan KeptAfterEnd = TimeSpan.FromDays(1);
    private static readonly TimeSpan LockWait = TimeSpan.FromSeconds(30);

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public void Dispose() => _gate.Dispose();

    /// <summary>The folder the records are kept in.</summary>
    public string Folder { get; } = Path.GetFullPath(folder);

    /// <summary>The records file.</summary>
    public string FilePath => Path.Combine(Folder, FileName);

    /// <summary>What <paramref name="read"/> finds in the records now.</summary>
    public async Task<T> ReadAsync<T>(Func<SignerBook, T> read, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var _ = await LockAsync(ct);
            return read(Load());
        }
        finally { _gate.Release(); }
    }

    /// <summary>Applies <paramref name="change"/> to the records and writes them, all under the lock; returns what it returned.</summary>
    public async Task<T> ChangeAsync<T>(Func<SignerBook, T> change, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var _ = await LockAsync(ct);
            var book = Load();
            var result = change(book);
            Save(book);
            return result;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Replaces the records with those in <paramref name="text"/>, the text of a records file (a copy the host kept), under the lock; throws
    /// <see cref="InvalidDataException"/> naming <paramref name="source"/> when it is not records of <see cref="Schema"/>, and nothing changes then.
    /// </summary>
    public async Task<SignerBook> ReplaceAsync(string text, string source, CancellationToken ct)
    {
        var book = Parse(text, source);
        await _gate.WaitAsync(ct);
        try
        {
            using var _ = await LockAsync(ct);
            Save(book);
            return book;
        }
        finally { _gate.Release(); }
    }

    private SignerBook Load() => File.Exists(FilePath) ? Parse(File.ReadAllText(FilePath), $"'{FilePath}'") : new SignerBook();

    private static SignerBook Parse(string text, string source)
    {
        SignerBook? book;
        try { book = JsonSerializer.Deserialize<SignerBook>(text, Json); }
        catch (JsonException ex) { throw new InvalidDataException($"The signer's records {source} are not valid JSON: {ex.Message}", ex); }
        if (book is null || book.Schema != Schema)
            throw new InvalidDataException($"The signer's records {source} are {book?.Schema ?? "of no schema"}; this signer reads {Schema}.");
        // a certificate recorded under a name of an earlier release is of a root this signer cannot keep: the install is set up again
        if (book.Certificates.FirstOrDefault(c => DbDataKit.Trust.SuiteName.Parse(c.Name) is null) is { } old)
        {
            _ = DbDataKit.Trust.SuiteName.Read(old.Name, out var why);
            throw new InvalidDataException($"The signer's records {source} list the certificate {old.Serial}, and {why}.");
        }
        return book;
    }

    private void Save(SignerBook book)
    {
        var now = _clock.GetUtcNow();
        book.Tokens.RemoveAll(t => (t.SpentAt ?? t.CancelledAt ?? t.ExpiresAt) + KeptAfterEnd < now);
        book.Certificates.RemoveAll(c => c.NotAfter + KeptAfterEnd < now);
        book.Nonces.RemoveAll(n => n.At + DbDataKit.Trust.PeerProof.NonceLife < now);
        var temporary = FilePath + ".new";
        File.WriteAllText(temporary, JsonSerializer.Serialize(book, Json));
        File.Move(temporary, FilePath, overwrite: true);
    }

    // the lock file, opened with no sharing: a second process waits for the first to close it
    private async Task<IDisposable> LockAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, LockName);
        var until = DateTime.UtcNow + LockWait;
        while (true)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            // another process holds it: wait for it, and past the wait the open's own error goes out
            catch (IOException) when (DateTime.UtcNow < until) { await Task.Delay(50, ct); }
        }
    }
}
