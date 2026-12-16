using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Net;
using System.Net.Sockets;
using System.Text;

using DbDataKit.Kerberos;

namespace DbDataKit.Testing;

/// <summary>
/// A KDC for one account, in the test's process, over TCP: it asks for pre-authentication naming the account's salt and key types, checks the
/// encrypted timestamp with the key made from the password, and answers an AS reply whose encrypted part carries the request's nonce, the key
/// version and the password's expiry. Every message is built here with System.Formats.Asn1, apart from the library's own encoder, so a mistake
/// in one is not hidden by the same mistake in the other. <see cref="Address"/> is the KDC to name in a request.
/// </summary>
public sealed class FakeKdc : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _serving;

    public FakeKdc(string realm, string account, string password, uint keyVersion = 5, int[]? types = null, string? salt = null, DateTimeOffset? passwordExpires = null, bool sendKeyVersion = true)
    {
        Realm = realm;
        Account = account;
        Password = password;
        KeyVersion = keyVersion;
        Types = types ?? [EncryptionTypes.Aes256, EncryptionTypes.Aes128];
        Salt = salt ?? KerberosKeys.ActiveDirectorySalt(realm, account);
        PasswordExpires = passwordExpires;
        SendKeyVersion = sendKeyVersion;
        _listener.Start();
        _serving = ServeAsync();
    }

    public string Realm { get; }
    public string Account { get; }
    public string Password { get; set; }
    public uint KeyVersion { get; set; }
    public int[] Types { get; }
    public string Salt { get; }
    public DateTimeOffset? PasswordExpires { get; }
    public bool SendKeyVersion { get; }

    /// <summary>The requests that carried an encrypted timestamp.</summary>
    public int SignIns { get; private set; }

    public string Address => $"127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

    private async Task ServeAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch (OperationCanceledException) { return; }
            using (client)
            {
                var stream = client.GetStream();
                var size = new byte[4];
                await stream.ReadExactlyAsync(size);
                var request = new byte[BinaryPrimitives.ReadInt32BigEndian(size)];
                await stream.ReadExactlyAsync(request);
                var answer = Answer(request);
                var framed = new byte[4 + answer.Length];
                BinaryPrimitives.WriteInt32BigEndian(framed, answer.Length);
                answer.CopyTo(framed, 4);
                await stream.WriteAsync(framed);
            }
        }
    }

    private byte[] Answer(byte[] request)
    {
        var (cname, nonce, timestamp) = ReadRequest(request);
        if (cname != Account) return Error(KdcErrors.ClientUnknown, null);
        var aes = Types.Where(EncryptionTypes.IsSupported).ToArray();
        if (timestamp is null) return Error(KdcErrors.PreauthRequired, EtypeInfo2());
        if (aes.Length == 0) return Error(KdcErrors.EtypeNoSupport, null);
        var (type, cipher) = timestamp.Value;
        var key = KerberosKeys.StringToKey(type, Password, Salt);
        if (AesCts.Decrypt(key, 1, cipher) is null) return Error(KdcErrors.PreauthFailed, null);
        SignIns++;
        return Reply(type, key, nonce);
    }

    private static (string Cname, uint Nonce, (int Type, byte[] Cipher)? Timestamp) ReadRequest(byte[] request)
    {
        var seq = new AsnReader(request, AsnEncodingRules.DER).ReadSequence(App(10)).ReadSequence();
        (int, byte[])? timestamp = null;
        string cname = "";
        uint nonce = 0;
        while (seq.HasData)
        {
            var field = seq.PeekTag().TagValue;
            var inner = seq.ReadSequence(Ctx(field));
            if (field == 3)
            {
                var list = inner.ReadSequence();
                while (list.HasData)
                {
                    var pa = list.ReadSequence();
                    var type = (int)pa.ReadSequence(Ctx(1)).ReadInteger();
                    var value = pa.ReadSequence(Ctx(2)).ReadOctetString();
                    if (type != 2) continue;
                    var enc = new AsnReader(value, AsnEncodingRules.DER).ReadSequence();
                    var etype = (int)enc.ReadSequence(Ctx(0)).ReadInteger();
                    timestamp = (etype, enc.ReadSequence(Ctx(2)).ReadOctetString());
                }
            }
            else if (field == 4)
            {
                var body = inner.ReadSequence();
                while (body.HasData)
                {
                    var f = body.PeekTag().TagValue;
                    var v = body.ReadSequence(Ctx(f));
                    if (f == 1)
                    {
                        var name = v.ReadSequence();
                        name.ReadSequence(Ctx(0));
                        var parts = name.ReadSequence(Ctx(1)).ReadSequence();
                        cname = General(parts.ReadEncodedValue());
                    }
                    else if (f == 7) nonce = (uint)v.ReadInteger();
                    else v.ReadEncodedValue();
                }
            }
        }
        return (cname, nonce, timestamp);
    }

    private byte[] EtypeInfo2()
    {
        var info = new AsnWriter(AsnEncodingRules.DER);
        using (info.PushSequence())
        {
            foreach (var type in Types)
            {
                using (info.PushSequence())
                {
                    Explicit(info, 0, w => w.WriteInteger(type));
                    if (EncryptionTypes.IsSupported(type))
                    {
                        Explicit(info, 1, w => WriteGeneral(w, Salt));
                        Explicit(info, 2, w => w.WriteOctetString([0, 0, 0x10, 0]));
                    }
                }
            }
        }
        var methods = new AsnWriter(AsnEncodingRules.DER);
        using (methods.PushSequence())
        {
            using (methods.PushSequence())
            {
                Explicit(methods, 1, w => w.WriteInteger(19));
                Explicit(methods, 2, w => w.WriteOctetString(info.Encode()));
            }
        }
        return methods.Encode();
    }

    private byte[] Error(int code, byte[]? data)
    {
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence(App(30)))
        using (w.PushSequence())
        {
            Explicit(w, 0, x => x.WriteInteger(5));
            Explicit(w, 1, x => x.WriteInteger(30));
            Explicit(w, 4, x => x.WriteGeneralizedTime(DateTimeOffset.UtcNow, omitFractionalSeconds: true));
            Explicit(w, 5, x => x.WriteInteger(0));
            Explicit(w, 6, x => x.WriteInteger(code));
            Explicit(w, 9, x => WriteGeneral(x, Realm));
            Explicit(w, 10, x => Principal(x, 2, "krbtgt", Realm));
            if (data is not null) Explicit(w, 12, x => x.WriteOctetString(data));
        }
        return w.Encode();
    }

    private byte[] Reply(int type, byte[] key, uint nonce)
    {
        var part = new AsnWriter(AsnEncodingRules.DER);
        using (part.PushSequence(App(25)))
        using (part.PushSequence())
        {
            Explicit(part, 0, x => { using (x.PushSequence()) { Explicit(x, 0, y => y.WriteInteger(type)); Explicit(x, 1, y => y.WriteOctetString(new byte[key.Length])); } });
            Explicit(part, 1, x => { using (x.PushSequence()) { } });
            Explicit(part, 2, x => x.WriteInteger(nonce));
            if (PasswordExpires is { } e) Explicit(part, 3, x => x.WriteGeneralizedTime(e, omitFractionalSeconds: true));
            Explicit(part, 4, x => x.WriteBitString([0, 0, 0, 0]));
            Explicit(part, 5, x => x.WriteGeneralizedTime(DateTimeOffset.UtcNow, omitFractionalSeconds: true));
            Explicit(part, 7, x => x.WriteGeneralizedTime(DateTimeOffset.UtcNow.AddHours(10), omitFractionalSeconds: true));
            Explicit(part, 9, x => WriteGeneral(x, Realm));
            Explicit(part, 10, x => Principal(x, 2, "krbtgt", Realm));
        }
        var cipher = AesCts.Encrypt(key, KerberosMessages.UsageAsRepEncPart, part.Encode());
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence(App(11)))
        using (w.PushSequence())
        {
            Explicit(w, 0, x => x.WriteInteger(5));
            Explicit(w, 1, x => x.WriteInteger(11));
            Explicit(w, 3, x => WriteGeneral(x, Realm));
            Explicit(w, 4, x => Principal(x, 1, Account));
            // a ticket the client never opens: its encrypted part is only bytes here
            Explicit(w, 5, x =>
            {
                using (x.PushSequence(App(1)))
                using (x.PushSequence())
                {
                    Explicit(x, 0, y => y.WriteInteger(5));
                    Explicit(x, 1, y => WriteGeneral(y, Realm));
                    Explicit(x, 2, y => Principal(y, 2, "krbtgt", Realm));
                    Explicit(x, 3, y => { using (y.PushSequence()) { Explicit(y, 0, z => z.WriteInteger(type)); Explicit(y, 2, z => z.WriteOctetString(new byte[32])); } });
                }
            });
            Explicit(w, 6, x =>
            {
                using (x.PushSequence())
                {
                    Explicit(x, 0, y => y.WriteInteger(type));
                    if (SendKeyVersion) Explicit(x, 1, y => y.WriteInteger(KeyVersion));
                    Explicit(x, 2, y => y.WriteOctetString(cipher));
                }
            });
        }
        return w.Encode();
    }

    private static Asn1Tag Ctx(int n) => new(TagClass.ContextSpecific, n, true);

    private static Asn1Tag App(int n) => new(TagClass.Application, n, true);

    private static void Explicit(AsnWriter w, int n, Action<AsnWriter> write)
    {
        using (w.PushSequence(Ctx(n))) write(w);
    }

    private static void Principal(AsnWriter w, int type, params string[] parts)
    {
        using (w.PushSequence())
        {
            Explicit(w, 0, x => x.WriteInteger(type));
            Explicit(w, 1, x => { using (x.PushSequence()) foreach (var p in parts) WriteGeneral(x, p); });
        }
    }

    private static void WriteGeneral(AsnWriter w, string value)
    {
        var o = new AsnWriter(AsnEncodingRules.DER);
        o.WriteOctetString(Encoding.UTF8.GetBytes(value));
        var bytes = o.Encode();
        bytes[0] = 27;
        w.WriteEncodedValue(bytes);
    }

    private static string General(ReadOnlyMemory<byte> encoded)
    {
        AsnDecoder.ReadEncodedValue(encoded.Span, AsnEncodingRules.DER, out var offset, out var length, out _);
        return Encoding.UTF8.GetString(encoded.Span.Slice(offset, length));
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        try { await _serving; }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { }
        _stop.Dispose();
    }
}
