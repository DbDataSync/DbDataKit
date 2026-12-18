using System.Formats.Asn1;
using System.Text;

namespace DbDataKit.Kerberos;

/// <summary>A salt and iteration count the KDC names for one encryption type (ETYPE-INFO2, RFC 4120 5.2.7.5).</summary>
internal sealed record SaltInfo(int EncryptionType, string? Salt, int Iterations);

/// <summary>A KRB-ERROR: its code, the KDC's own words when it gave any, and the salts it named when it asked for pre-authentication.</summary>
internal sealed record KdcError(int Code, string? Text, IReadOnlyList<SaltInfo> Salts);

/// <summary>An AS reply: the encrypted part's type and key version (the version of the account's key), and the encrypted part.</summary>
internal sealed record AsReply(int EncryptionType, uint? KeyVersion, byte[] Cipher, IReadOnlyList<SaltInfo> Salts);

/// <summary>What the decrypted part of an AS reply says that the suite reads: the nonce it must echo, and when the account's password expires.</summary>
internal sealed record AsReplyPart(uint Nonce, DateTimeOffset? PasswordExpires);

/// <summary>
/// The few Kerberos messages of RFC 4120 an account's first sign-in needs, in DER with System.Formats.Asn1: the AS request (with and without the
/// encrypted timestamp), the AS reply and the KRB-ERROR. Kerberos's module uses explicit tags, so each context tag wraps the element it tags.
/// </summary>
internal static class KerberosMessages
{
    public const int PaEncTimestamp = 2;
    public const int PaEtypeInfo2 = 19;
    private const int NtPrincipal = 1;
    private const int NtSrvInst = 2;
    private const int UsagePaEncTimestamp = 1;
    internal const int UsageAsRepEncPart = 3;
    private const int LastReqPasswordExpires = 6;

    private static Asn1Tag Ctx(int n) => new(TagClass.ContextSpecific, n, isConstructed: true);

    private static Asn1Tag App(int n) => new(TagClass.Application, n, isConstructed: true);

    /// <summary>An AS request for a ticket to <c>krbtgt/REALM</c> for <paramref name="account"/>, asking for the AES types; with a key, it carries the encrypted timestamp that proves the password.</summary>
    public static byte[] AsRequest(string account, string realm, uint nonce, DateTimeOffset now, (int Type, byte[] Key)? preauth = null)
    {
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence(App(10)))
        using (w.PushSequence())
        {
            Explicit(w, 1, x => x.WriteInteger(5));
            Explicit(w, 2, x => x.WriteInteger(10));
            if (preauth is { } p)
            {
                using (w.PushSequence(Ctx(3)))
                using (w.PushSequence())
                    PaData(w, PaEncTimestamp, EncryptedTimestamp(p.Type, p.Key, now));
            }

            using (w.PushSequence(Ctx(4)))
            using (w.PushSequence())
            {
                // forwardable and renewable-ok, as kinit asks
                Explicit(w, 0, x => x.WriteBitString([0x40, 0x00, 0x00, 0x10]));
                Explicit(w, 1, x => PrincipalName(x, NtPrincipal, account));
                Explicit(w, 2, x => GeneralString(x, realm));
                Explicit(w, 3, x => PrincipalName(x, NtSrvInst, "krbtgt", realm));
                Explicit(w, 5, x => x.WriteGeneralizedTime(now.AddDays(1), omitFractionalSeconds: true));
                Explicit(w, 7, x => x.WriteInteger(nonce));
                Explicit(w, 8, x =>
                {
                    using (x.PushSequence())
                        foreach (var type in EncryptionTypes.Supported) x.WriteInteger(type);
                });
            }
        }
        return w.Encode();
    }

    private static byte[] EncryptedTimestamp(int type, byte[] key, DateTimeOffset now)
    {
        var ts = new AsnWriter(AsnEncodingRules.DER);
        using (ts.PushSequence())
        {
            Explicit(ts, 0, x => x.WriteGeneralizedTime(now, omitFractionalSeconds: true));
            Explicit(ts, 1, x => x.WriteInteger(now.Millisecond * 1000));
        }
        var cipher = AesCts.Encrypt(key, UsagePaEncTimestamp, ts.Encode());
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence())
        {
            Explicit(w, 0, x => x.WriteInteger(type));
            Explicit(w, 2, x => x.WriteOctetString(cipher));
        }
        return w.Encode();
    }

    /// <summary>Reads the KDC's answer: an AS reply, or a KRB-ERROR. Anything else is not Kerberos and throws.</summary>
    public static object ReadReply(byte[] message)
    {
        var reader = new AsnReader(message, AsnEncodingRules.DER);
        var tag = reader.PeekTag();
        if (tag.TagClass != TagClass.Application) throw new InvalidDataException("The KDC's answer is not a Kerberos message.");
        return tag.TagValue switch
        {
            11 => ReadAsReply(reader.ReadSequence(App(11)).ReadSequence()),
            30 => ReadError(reader.ReadSequence(App(30)).ReadSequence()),
            _ => throw new InvalidDataException($"The KDC answered with Kerberos message {tag.TagValue}, not an AS reply or an error."),
        };
    }

    private static AsReply ReadAsReply(AsnReader seq)
    {
        IReadOnlyList<SaltInfo> salts = [];
        int? type = null;
        uint? kvno = null;
        byte[]? cipher = null;
        while (seq.HasData)
        {
            var field = seq.PeekTag().TagValue;
            var inner = seq.ReadSequence(Ctx(field));
            switch (field)
            {
                case 2:
                    salts = SaltsOf(inner.ReadSequence());
                    break;
                case 6:
                    var enc = inner.ReadSequence();
                    while (enc.HasData)
                    {
                        var f = enc.PeekTag().TagValue;
                        var v = enc.ReadSequence(Ctx(f));
                        if (f == 0) type = (int)ReadInteger(v);
                        else if (f == 1) kvno = (uint)ReadInteger(v);
                        else if (f == 2) cipher = v.ReadOctetString();
                    }
                    break;
            }
        }
        if (type is null || cipher is null) throw new InvalidDataException("The KDC's AS reply has no encrypted part.");
        return new AsReply(type.Value, kvno, cipher, salts);
    }

    private static KdcError ReadError(AsnReader seq)
    {
        var code = -1;
        string? text = null;
        IReadOnlyList<SaltInfo> salts = [];
        while (seq.HasData)
        {
            var field = seq.PeekTag().TagValue;
            var inner = seq.ReadSequence(Ctx(field));
            switch (field)
            {
                case 6:
                    code = (int)ReadInteger(inner);
                    break;
                case 11:
                    text = ReadGeneralString(inner);
                    break;
                case 12:
                    // the e-data of a request for pre-authentication is METHOD-DATA; another error's e-data is not read
                    try { salts = SaltsOf(new AsnReader(inner.ReadOctetString(), AsnEncodingRules.DER).ReadSequence()); }
                    catch (AsnContentException) { salts = []; }
                    break;
            }
        }
        return new KdcError(code, text, salts);
    }

    /// <summary>The ETYPE-INFO2 entries of a METHOD-DATA (a list of PA-DATA).</summary>
    private static IReadOnlyList<SaltInfo> SaltsOf(AsnReader methodData)
    {
        var salts = new List<SaltInfo>();
        while (methodData.HasData)
        {
            var pa = methodData.ReadSequence();
            var paType = (int)ReadInteger(pa.ReadSequence(Ctx(1)));
            var value = pa.ReadSequence(Ctx(2)).ReadOctetString();
            if (paType != PaEtypeInfo2) continue;
            var entries = new AsnReader(value, AsnEncodingRules.DER).ReadSequence();
            while (entries.HasData)
            {
                var entry = entries.ReadSequence();
                int type = 0, iterations = KerberosKeys.DefaultIterations;
                string? salt = null;
                while (entry.HasData)
                {
                    var f = entry.PeekTag().TagValue;
                    var v = entry.ReadSequence(Ctx(f));
                    if (f == 0) type = (int)ReadInteger(v);
                    else if (f == 1) salt = ReadGeneralString(v);
                    else if (f == 2)
                    {
                        // the AES types' parameter is the iteration count, four bytes, big-endian (RFC 3962, 4)
                        var p = v.ReadOctetString();
                        if (p.Length == 4) iterations = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(p);
                    }
                }
                salts.Add(new SaltInfo(type, salt, iterations));
            }
        }
        return salts;
    }

    /// <summary>The encrypted part of an AS reply, decrypted with the account's key: its nonce and when the password expires; null when the key does not open it.</summary>
    public static AsReplyPart? ReadAsReplyPart(byte[] key, byte[] cipher)
    {
        var plain = AesCts.Decrypt(key, UsageAsRepEncPart, cipher);
        if (plain is null) return null;
        var reader = new AsnReader(plain, AsnEncodingRules.DER);
        var tag = reader.PeekTag();
        // RFC 4120 names EncASRepPart (25); some KDCs send EncTGSRepPart (26) in an AS reply, and RFC 4120 tells clients to accept both
        if (tag.TagClass != TagClass.Application || tag.TagValue is not (25 or 26)) throw new InvalidDataException("The AS reply's encrypted part is not an EncKDCRepPart.");
        var seq = reader.ReadSequence(App(tag.TagValue)).ReadSequence();
        uint nonce = 0;
        DateTimeOffset? keyExpiration = null, lastReqExpiration = null;
        while (seq.HasData)
        {
            var field = seq.PeekTag().TagValue;
            var inner = seq.ReadSequence(Ctx(field));
            switch (field)
            {
                case 1:
                    var lastReq = inner.ReadSequence();
                    while (lastReq.HasData)
                    {
                        var item = lastReq.ReadSequence();
                        var type = (int)ReadInteger(item.ReadSequence(Ctx(0)));
                        var value = item.ReadSequence(Ctx(1)).ReadGeneralizedTime();
                        if (Math.Abs(type) == LastReqPasswordExpires) lastReqExpiration = value;
                    }
                    break;
                case 2:
                    nonce = (uint)ReadInteger(inner);
                    break;
                case 3:
                    keyExpiration = inner.ReadGeneralizedTime();
                    break;
            }
        }
        // a password that never expires is often sent as the largest time the KDC can write; read it as no expiry
        var expires = keyExpiration ?? lastReqExpiration;
        if (expires is { } e && e.Year >= 2037) expires = null;
        return new AsReplyPart(nonce, expires);
    }

    private static long ReadInteger(AsnReader reader) => (long)reader.ReadInteger();

    private static void Explicit(AsnWriter w, int n, Action<AsnWriter> write)
    {
        using (w.PushSequence(Ctx(n)))
            write(w);
    }

    private static void PaData(AsnWriter w, int type, byte[] value)
    {
        using (w.PushSequence())
        {
            Explicit(w, 1, x => x.WriteInteger(type));
            Explicit(w, 2, x => x.WriteOctetString(value));
        }
    }

    private static void PrincipalName(AsnWriter w, int type, params string[] parts)
    {
        using (w.PushSequence())
        {
            Explicit(w, 0, x => x.WriteInteger(type));
            Explicit(w, 1, x =>
            {
                using (x.PushSequence())
                    foreach (var part in parts) GeneralString(x, part);
            });
        }
    }

    // System.Formats.Asn1 writes no GeneralString, so its encoding is written whole: the universal tag 27, the length, the bytes
    internal static void GeneralString(AsnWriter w, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var length = new AsnWriter(AsnEncodingRules.DER);
        length.WriteOctetString(bytes);
        var encoded = length.Encode();
        encoded[0] = (byte)UniversalTagNumber.GeneralString;
        w.WriteEncodedValue(encoded);
    }

    internal static string ReadGeneralString(AsnReader reader)
    {
        var encoded = reader.ReadEncodedValue();
        AsnDecoder.ReadEncodedValue(encoded.Span, AsnEncodingRules.DER, out var offset, out var length, out _);
        return Encoding.UTF8.GetString(encoded.Span.Slice(offset, length));
    }
}
