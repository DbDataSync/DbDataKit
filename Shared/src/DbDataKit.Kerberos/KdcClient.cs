using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace DbDataKit.Kerberos;

/// <summary>Why a sign-in to the KDC failed, in words an administrator acts on; <see cref="Code"/> is the KRB-ERROR's code, or null when no KDC answered.</summary>
public sealed class KerberosException(string message, int? code = null, Exception? inner = null) : Exception(message, inner)
{
    public int? Code { get; } = code;
}

/// <summary>What the first sign-in with a password learned: the keys made with the KDC's salt, the account's key version, and when its password expires.</summary>
public sealed record PasswordSignIn(uint KeyVersion, IReadOnlyList<(int Type, byte[] Key)> Keys, string Salt, DateTimeOffset? PasswordExpires, string Kdc);

/// <summary>What a sign-in with a stored key learned: the key version the KDC used, and when the password expires.</summary>
public sealed record KeySignIn(uint? KeyVersion, DateTimeOffset? PasswordExpires, string Kdc);

/// <summary>
/// The AS exchange of RFC 4120 against a domain's KDC, over TCP, written in the suite so that a service needs no Kerberos library to make a keytab.
/// A request with no pre-authentication makes the KDC name the salt and the iteration count of each key the account has (ETYPE-INFO2); the keys are
/// made from the password with that salt; a second request carries the timestamp encrypted with the AES-256 key, and the reply, which only the
/// account's key opens, gives the key version and the password's expiry. A wrong password, an unknown account, an account with no AES key and a
/// clock too far off each fail with their own words.
/// </summary>
public sealed class KdcClient(TimeProvider? clock = null, TimeSpan? timeout = null)
{
    /// <summary>The port of a KDC named without one.</summary>
    public const int DefaultPort = 88;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(10);

    /// <summary>Signs in as <paramref name="account"/> with its password on the first KDC of <paramref name="kdcs"/> that answers.</summary>
    public async Task<PasswordSignIn> SignInWithPasswordAsync(IReadOnlyList<string> kdcs, string realm, string account, string password, CancellationToken ct)
    {
        return await OnFirstKdcAsync(kdcs, realm, async kdc =>
        {
            var nonce = Nonce();
            var first = await ExchangeAsync(kdc, KerberosMessages.AsRequest(account, realm, nonce, _clock.GetUtcNow()), ct);
            IReadOnlyList<SaltInfo> salts = first switch
            {
                KdcError { Code: KdcErrors.PreauthRequired } e => e.Salts,
                // an account that needs no pre-authentication is answered at once; its reply names the salt
                AsReply r => r.Salts,
                KdcError e => throw Failure(e, realm, account),
                _ => [],
            };
            var aes = salts.Where(s => EncryptionTypes.IsSupported(s.EncryptionType)).ToList();
            if (salts.Count > 0 && aes.Count == 0)
                throw new KerberosException($"The account {account}@{realm} has no AES key, only {string.Join(", ", salts.Select(s => EncryptionTypes.Name(s.EncryptionType)))}. "
                    + "Set its msDS-SupportedEncryptionTypes to 24 (AES-128 and AES-256), then set its password again so the domain makes the AES keys.", KdcErrors.EtypeNoSupport);
            var types = aes.Count > 0 ? aes.Select(s => s.EncryptionType).Distinct().OrderByDescending(t => t).ToList() : [.. EncryptionTypes.Supported];
            var keys = new List<(int Type, byte[] Key)>();
            string? usedSalt = null;
            foreach (var type in types)
            {
                var info = aes.FirstOrDefault(s => s.EncryptionType == type);
                var salt = info?.Salt ?? KerberosKeys.ActiveDirectorySalt(realm, account);
                usedSalt ??= salt;
                keys.Add((type, KerberosKeys.StringToKey(type, password, salt, info?.Iterations ?? KerberosKeys.DefaultIterations)));
            }

            var (reply, part, _) = await ProveAsync(kdc, realm, account, keys[0], ct);
            if (reply.KeyVersion is null)
                throw new KerberosException($"The KDC {kdc} signed {account}@{realm} in but did not say the version of its key, which a keytab needs. Ask a domain administrator for the account's msDS-KeyVersionNumber.");
            return new PasswordSignIn(reply.KeyVersion.Value, keys, usedSalt!, part.PasswordExpires, kdc);
        }, ct);
    }

    /// <summary>Signs in as <paramref name="account"/> with a key from its keytab: proves that the key is still the account's.</summary>
    public async Task<KeySignIn> SignInWithKeyAsync(IReadOnlyList<string> kdcs, string realm, string account, int type, byte[] key, CancellationToken ct)
    {
        return await OnFirstKdcAsync(kdcs, realm, async kdc =>
        {
            var (reply, part, _) = await ProveAsync(kdc, realm, account, (type, key), ct);
            return new KeySignIn(reply.KeyVersion, part.PasswordExpires, kdc);
        }, ct);
    }

    private async Task<(AsReply Reply, AsReplyPart Part, uint Nonce)> ProveAsync(string kdc, string realm, string account, (int Type, byte[] Key) key, CancellationToken ct)
    {
        var nonce = Nonce();
        var answer = await ExchangeAsync(kdc, KerberosMessages.AsRequest(account, realm, nonce, _clock.GetUtcNow(), key), ct);
        if (answer is KdcError error) throw Failure(error, realm, account);
        var reply = (AsReply)answer;
        if (reply.EncryptionType != key.Type)
            throw new KerberosException($"The KDC {kdc} answered {account}@{realm} with an {EncryptionTypes.Name(reply.EncryptionType)} key, not the {EncryptionTypes.Name(key.Type)} key it was asked for.");
        var part = KerberosMessages.ReadAsReplyPart(key.Key, reply.Cipher)
            ?? throw new KerberosException($"The KDC {kdc}'s reply for {account}@{realm} does not open with the account's key: the password does not match the key the domain holds.", KdcErrors.PreauthFailed);
        if (part.Nonce != nonce) throw new KerberosException($"The KDC {kdc}'s reply for {account}@{realm} does not answer this request (another nonce).");
        return (reply, part, nonce);
    }

    private static async Task<T> OnFirstKdcAsync<T>(IReadOnlyList<string> kdcs, string realm, Func<string, Task<T>> sign, CancellationToken ct)
    {
        if (kdcs.Count == 0) throw new KerberosException($"No KDC is known for {realm}: name one, or let DNS answer _kerberos._tcp for the domain.");
        var unreachable = new List<string>();
        Exception? last = null;
        foreach (var kdc in kdcs)
        {
            ct.ThrowIfCancellationRequested();
            try { return await sign(kdc); }
            catch (KdcUnreachableException ex)
            {
                unreachable.Add($"{kdc} ({ex.Message})");
                last = ex;
            }
        }
        throw new KerberosException($"No KDC of {realm} answered: {string.Join("; ", unreachable)}.", inner: last);
    }

    private async Task<object> ExchangeAsync(string kdc, byte[] request, CancellationToken ct)
    {
        var (host, port) = HostAndPort(kdc);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_timeout);
        byte[] message;
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, timeout.Token);
            var stream = client.GetStream();
            var framed = new byte[4 + request.Length];
            BinaryPrimitives.WriteInt32BigEndian(framed, request.Length);
            request.CopyTo(framed, 4);
            await stream.WriteAsync(framed, timeout.Token);
            var size = new byte[4];
            await stream.ReadExactlyAsync(size, timeout.Token);
            var length = BinaryPrimitives.ReadInt32BigEndian(size);
            if (length is <= 0 or > 1 << 20) throw new KdcUnreachableException($"it answered a message of {length} bytes, which is not Kerberos");
            message = new byte[length];
            await stream.ReadExactlyAsync(message, timeout.Token);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new KdcUnreachableException($"no answer within {_timeout.TotalSeconds:0} seconds", ex);
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            throw new KdcUnreachableException(ex.Message, ex);
        }
        try { return KerberosMessages.ReadReply(message); }
        catch (Exception ex) when (ex is InvalidDataException or System.Formats.Asn1.AsnContentException)
        {
            throw new KdcUnreachableException($"its answer is not Kerberos: {ex.Message}", ex);
        }
    }

    /// <summary>A KDC as written in a setting: <c>host</c>, <c>host:port</c>, <c>[v6 address]:port</c> or a bare IPv6 address.</summary>
    internal static (string Host, int Port) HostAndPort(string kdc)
    {
        static int Port(string text) => int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var p) && p is > 0 and < 65536
            ? p : throw new KerberosException($"'{text}' is not a port.");
        if (kdc.StartsWith('['))
        {
            var end = kdc.IndexOf(']');
            if (end < 0) throw new KerberosException($"'{kdc}' is not a KDC's address.");
            return (kdc[1..end], end + 1 < kdc.Length && kdc[end + 1] == ':' ? Port(kdc[(end + 2)..]) : DefaultPort);
        }
        var colons = kdc.Count(c => c == ':');
        return colons == 1 ? (kdc[..kdc.IndexOf(':')], Port(kdc[(kdc.IndexOf(':') + 1)..])) : (kdc, DefaultPort);
    }

    private static uint Nonce() => (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);

    private static KerberosException Failure(KdcError error, string realm, string account)
    {
        var said = string.IsNullOrWhiteSpace(error.Text) ? "" : $" (the KDC said: {error.Text})";
        var message = error.Code switch
        {
            KdcErrors.ClientUnknown => $"The domain {realm} has no account {account}{said}. Name the account by its sAMAccountName, without the domain.",
            KdcErrors.PreauthFailed => $"The password of {account}@{realm} is not right{said}.",
            KdcErrors.ClientRevoked => $"The account {account}@{realm} is disabled or locked out{said}.",
            KdcErrors.KeyExpired => $"The password of {account}@{realm} has expired{said}. Set a new one in the domain, then enter it here.",
            KdcErrors.EtypeNoSupport => $"The account {account}@{realm} has no AES key{said}. Set its msDS-SupportedEncryptionTypes to 24 (AES-128 and AES-256), then set its password again so the domain makes the AES keys.",
            KdcErrors.Skew => $"This machine's clock and the KDC's differ by more than the domain allows (usually five minutes){said}. Set the clock from the domain's time.",
            KdcErrors.WrongRealm => $"The KDC is not the KDC of {realm}{said}. Check the domain's name.",
            _ => $"The KDC refused {account}@{realm} with Kerberos error {error.Code}{said}.",
        };
        return new KerberosException(message, error.Code);
    }

    private sealed class KdcUnreachableException(string message, Exception? inner = null) : Exception(message, inner);
}

/// <summary>The KRB-ERROR codes of RFC 4120 (7.5.9) the suite names in words.</summary>
public static class KdcErrors
{
    public const int ClientUnknown = 6;
    public const int EtypeNoSupport = 14;
    public const int ClientRevoked = 18;
    public const int KeyExpired = 23;
    public const int PreauthFailed = 24;
    public const int PreauthRequired = 25;
    public const int Skew = 37;
    public const int WrongRealm = 68;
}
