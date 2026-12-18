using System.Security.Cryptography;
using System.Text.Json;
using DbDataKit.Secrets;

namespace DbDataKit.Kerberos;

/// <summary>Who acted on a Kerberos account: a person (their subject id), or the service itself (<c>system</c>, with its name).</summary>
public sealed record KerberosActor(string Kind, string Id)
{
    public static KerberosActor System(string service) => new("system", service);
}

/// <summary>One entry of the audit: <c>kerberos.account.set</c>, <c>kerberos.account.delete</c> or <c>kerberos.keytab.read</c>, the account's name, who, the outcome (<c>ok</c>, <c>refused</c>, <c>failed</c>) and a small JSON document of context, never a key or a password.</summary>
public sealed record KerberosAuditEntry(string Verb, string Account, KerberosActor Actor, string Outcome, string? Detail);

/// <summary>What a check of a stored keytab found: whether the domain still takes its key, and the key versions on both sides.</summary>
public sealed record KerberosCheck(bool Ok, string Message, uint KeytabKeyVersion, uint? DomainKeyVersion, DateTimeOffset? PasswordExpires, string? Kdc);

/// <summary>
/// The Kerberos accounts of one service, in its secret store. Making one signs in to the domain's KDC with the password, which proves it and gives
/// the account's salt, key version and password expiry; the AES keys made from it go into a keytab for the account's principal and each SPN, kept
/// as the secret <c>dbdatakit:&lt;service&gt;:kerberos:&lt;name&gt;:keytab</c>, and the description (<see cref="KerberosAccount"/>) beside it as
/// <c>...:account</c>. The password is used for that sign-in and the keys only, and is not kept. Every read of a keytab, for a check or a sign-in,
/// writes an audit entry; a keytab leaves the store only as a file in memory-backed storage (<see cref="OpenFilesAsync"/>).
/// Design: docs/kerberos.md#kerberos-accounts
/// </summary>
/// <param name="service">The service whose store this is (<c>runner</c>, <c>gateway</c>): the second part of the secrets' names.</param>
/// <param name="store">Where the secrets are written, listed and removed.</param>
/// <param name="reader">Where they are read: the same store as a provider.</param>
/// <param name="kdc">The client of the KDC exchange (a test gives one with its own clock or timeout).</param>
/// <param name="clock">The time a keytab and its description are dated with.</param>
/// <param name="locate">Finds the KDCs of a domain (<see cref="KdcLocator.FindAsync"/> unless a test names another).</param>
public sealed class KerberosAccounts(string service, ISecretStore store, ISecretProvider reader, KdcClient? kdc = null, TimeProvider? clock = null,
    Func<string, IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<string>>>? locate = null)
{
    /// <summary>
    /// The service part of the accounts a service keeps in its own store for itself (<c>dbdatakit:server:kerberos:&lt;name&gt;:...</c>, beside its state
    /// login's password): the account its state login signs in as, which is read before the state, and so before the group's store, is open.
    /// </summary>
    public const string OwnService = "server";

    /// <summary>The service's own accounts (<see cref="OwnService"/>), read through <paramref name="resolver"/>: what the state login reads.</summary>
    public static KerberosAccounts Own(ISecretResolver resolver)
    {
        var store = new ResolverAccountStore(resolver);
        return new KerberosAccounts(OwnService, store, store);
    }

    /// <summary>The service's own accounts, written to <paramref name="store"/>: what <c>&lt;program&gt; secret kerberos</c> makes on the service's machine.</summary>
    public static KerberosAccounts Own(ISecretStore store, ISecretResolver resolver) => new(OwnService, store, new ResolverAccountStore(resolver));

    public const string SetVerb = "kerberos.account.set";
    public const string DeleteVerb = "kerberos.account.delete";
    public const string ReadVerb = "kerberos.keytab.read";

    /// <summary>The kind an audit entry names its target with.</summary>
    public const string TargetKind = "kerberos-account";

    private const string KeytabPart = "keytab";
    private const string AccountPart = "account";

    private readonly KdcClient _kdc = kdc ?? new KdcClient(clock);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Func<string, IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<string>>> _locate = locate ?? KdcLocator.FindAsync;

    public string Service { get; } = service;

    public SecretName KeytabSecret(string name) => new(Service, ServerOwnedSecrets.KerberosKind, name, KeytabPart);

    public SecretName AccountSecret(string name) => new(Service, ServerOwnedSecrets.KerberosKind, name, AccountPart);

    /// <summary>The accounts held, by name. A description that cannot be read is skipped by this list and named by <see cref="GetAsync"/>.</summary>
    public async Task<IReadOnlyList<KerberosAccount>> ListAsync(CancellationToken ct)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        await foreach (var name in store.ListAsync($"{SecretName.Root}:{Service}:{ServerOwnedSecrets.KerberosKind}:", ct))
            if (name.Kind == ServerOwnedSecrets.KerberosKind && name.Part == AccountPart) names.Add(name.Name);
        var accounts = new List<KerberosAccount>();
        foreach (var name in names)
        {
            try
            {
                if (await GetAsync(name, ct) is { } account) accounts.Add(account);
            }
            catch (FormatException)
            {
                // a description of another version: GetAsync names it when the account is asked for
            }
        }
        return accounts;
    }

    /// <summary>The account's description, or null when the service holds no account of that name. Reading it reads no key.</summary>
    public async Task<KerberosAccount?> GetAsync(string name, CancellationToken ct)
    {
        var secret = AccountSecret(name);
        using var value = await reader.TryResolveAsync(secret.ToRef(), ct);
        return value is null ? null : KerberosAccount.FromJson(value.RevealString(), secret.ToString());
    }

    /// <summary>
    /// Makes (or makes anew) the account <paramref name="request"/> names from its password: signs in to the domain with it, writes the keytab and
    /// the description, and records who did it. A refusal by the KDC is a <see cref="KerberosException"/> in words, audited as failed.
    /// </summary>
    public async Task<KerberosAccount> SetAsync(KerberosAccountRequest request, string password, KerberosActor actor, Action<KerberosAuditEntry> audit, CancellationToken ct)
    {
        var problems = request.Check();
        if (problems.Count > 0) throw new ArgumentException(string.Join(" ", problems));
        if (password.Length == 0) throw new ArgumentException("The account's password is needed once, to make its keys.");
        var name = request.Name.ToLowerInvariant();
        var domain = request.Domain.ToLowerInvariant();
        var realm = domain.ToUpperInvariant();
        PasswordSignIn signIn;
        try
        {
            var kdcs = await _locate(domain, request.Kdcs, ct);
            signIn = await _kdc.SignInWithPasswordAsync(kdcs, realm, request.Account, password, ct);
        }
        catch (KerberosException ex)
        {
            audit(new KerberosAuditEntry(SetVerb, name, actor, "failed", Detail(new { principal = $"{request.Account}@{realm}", reason = ex.Message })));
            throw;
        }

        try
        {
            var entries = new List<KeytabEntry>();
            foreach (var (type, key) in signIn.Keys)
            {
                entries.Add(new KeytabEntry(realm, [request.Account], signIn.KeyVersion, type, key));
                foreach (var spn in request.Spns) entries.Add(new KeytabEntry(realm, spn.Split('/'), signIn.KeyVersion, type, key));
            }
            var account = new KerberosAccount(name, request.Account, realm, domain, request.Kdcs, signIn.KeyVersion, [.. signIn.Keys.Select(k => k.Type)],
                request.Spns, _clock.GetUtcNow(), actor.Id, signIn.PasswordExpires);
            var keytab = Keytab.Write(entries, account.Created);
            // the keytab first: a description is written only beside a keytab it describes
            using (var value = SecretValue.From(Convert.ToBase64String(keytab))) await store.SetAsync(KeytabSecret(name), value, ct);
            CryptographicOperations.ZeroMemory(keytab);
            using (var value = SecretValue.From(account.ToJson().ToJsonString())) await store.SetAsync(AccountSecret(name), value, ct);
            audit(new KerberosAuditEntry(SetVerb, name, actor, "ok", Detail(new
            {
                principal = account.Principal, key_version = account.KeyVersion, spns = account.Spns,
                encryption_types = account.EncryptionTypes.Select(EncryptionTypes.Name), kdc = signIn.Kdc,
            })));
            return account;
        }
        finally
        {
            foreach (var (_, key) in signIn.Keys) CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>Removes the account's keytab and description; true when there was one.</summary>
    public async Task<bool> DeleteAsync(string name, KerberosActor actor, Action<KerberosAuditEntry> audit, CancellationToken ct)
    {
        name = name.ToLowerInvariant();
        var existed = await GetAsync(name, ct) is not null || await HasKeytabAsync(name, ct);
        await store.DeleteAsync(AccountSecret(name), ct);
        await store.DeleteAsync(KeytabSecret(name), ct);
        if (existed) audit(new KerberosAuditEntry(DeleteVerb, name, actor, "ok", null));
        return existed;
    }

    /// <summary>Signs in to the domain with the stored AES-256 key: whether the domain still takes it. Reads the keytab, so it is audited as a read.</summary>
    public async Task<KerberosCheck> CheckAsync(string name, KerberosActor actor, Action<KerberosAuditEntry> audit, CancellationToken ct)
    {
        var (account, keytab) = await ReadAsync(name, actor, audit, "check", ct);
        var own = keytab.Where(e => e.Components.Length == 1 && e.Components[0] == account.Account).OrderByDescending(e => e.EncryptionType).FirstOrDefault()
            ?? throw new InvalidOperationException($"The keytab of {name} holds no key for {account.Principal}. Enter the account's password again to make it anew.");
        try
        {
            var kdcs = await _locate(account.Domain, account.Kdcs, ct);
            var signIn = await _kdc.SignInWithKeyAsync(kdcs, account.Realm, account.Account, own.EncryptionType, own.Key, ct);
            if (signIn.KeyVersion is { } domainVersion && domainVersion != own.KeyVersion)
                return new KerberosCheck(false, $"The domain signed {account.Principal} in, but its key is now version {domainVersion} and the keytab's is {own.KeyVersion}: the password was set again with the same value. Enter it here again so the keytab carries the new version.", own.KeyVersion, domainVersion, signIn.PasswordExpires, signIn.Kdc);
            return new KerberosCheck(true, $"The domain signs {account.Principal} in with the keytab's {EncryptionTypes.Name(own.EncryptionType)} key, version {own.KeyVersion}.", own.KeyVersion, signIn.KeyVersion, signIn.PasswordExpires, signIn.Kdc);
        }
        catch (KerberosException ex)
        {
            var message = ex.Code == KdcErrors.PreauthFailed
                ? $"The domain no longer takes the keytab's key for {account.Principal}: its password was changed after the keytab was made. Enter the new password here."
                : ex.Message;
            return new KerberosCheck(false, message, own.KeyVersion, null, null, null);
        }
        finally
        {
            foreach (var entry in keytab) CryptographicOperations.ZeroMemory(entry.Key);
        }
    }

    /// <summary>
    /// Writes the account's keytab and krb5.conf to a new folder under <paramref name="memoryRoot"/> (memory-backed storage only, see
    /// <see cref="MemoryBackedStorage"/>) for one use, and audits the read with its <paramref name="purpose"/>. The caller disposes what it gets,
    /// which removes the files.
    /// </summary>
    public async Task<KerberosFiles> OpenFilesAsync(string name, string memoryRoot, KerberosActor actor, string purpose, Action<KerberosAuditEntry> audit, CancellationToken ct)
    {
        var (account, keytab, bytes) = await ReadBytesAsync(name, actor, audit, purpose, ct, memoryRoot);
        try
        {
            return KerberosFiles.Write(memoryRoot, account, bytes, account.Kdcs);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            foreach (var entry in keytab) CryptographicOperations.ZeroMemory(entry.Key);
        }
    }

    private async Task<(KerberosAccount Account, List<KeytabEntry> Keytab)> ReadAsync(string name, KerberosActor actor, Action<KerberosAuditEntry> audit, string purpose, CancellationToken ct)
    {
        var (account, keytab, bytes) = await ReadBytesAsync(name, actor, audit, purpose, ct, null);
        CryptographicOperations.ZeroMemory(bytes);
        return (account, keytab);
    }

    private async Task<(KerberosAccount Account, List<KeytabEntry> Keytab, byte[] Bytes)> ReadBytesAsync(string name, KerberosActor actor, Action<KerberosAuditEntry> audit, string purpose, CancellationToken ct, string? folder)
    {
        name = name.ToLowerInvariant();
        var account = await GetAsync(name, ct) ?? throw new KeyNotFoundException($"This service holds no Kerberos account '{name}'.");
        byte[] bytes;
        using (var value = await reader.TryResolveAsync(KeytabSecret(name).ToRef(), ct))
        {
            if (value is null)
            {
                audit(new KerberosAuditEntry(ReadVerb, name, actor, "failed", Detail(new { purpose, reason = "no keytab" })));
                throw new KeyNotFoundException($"The Kerberos account '{name}' has no keytab ({KeytabSecret(name)} is missing). Enter the account's password again to make it.");
            }
            bytes = Convert.FromBase64String(value.RevealString());
        }
        audit(new KerberosAuditEntry(ReadVerb, name, actor, "ok", Detail(new { purpose, principal = account.Principal, folder })));
        return (account, Keytab.Read(bytes), bytes);
    }

    private async Task<bool> HasKeytabAsync(string name, CancellationToken ct)
    {
        await foreach (var held in store.ListAsync(KeytabSecret(name).ToString(), ct))
            if (held == KeytabSecret(name)) return true;
        return false;
    }

    private static string Detail(object value) => JsonSerializer.Serialize(value);
}
