using System.Formats.Asn1;
using System.Text;

namespace DbDataKit.Kerberos.Tests;

/// <summary>
/// A browser's first Negotiate token read without accepting it (<see cref="NegotiateTokens"/>): a Kerberos ticket's encryption type and service, and
/// NTLM raw or inside SPNEGO. The tokens are built here the way a browser's GSS-API library builds them; a real one is read in <see cref="TestDomainWindowsSignInTests"/>.
/// </summary>
public sealed class NegotiateTokensTests
{
    internal const string KerberosOid = "1.2.840.113554.1.2.2";
    private const string NtlmOid = "1.3.6.1.4.1.311.2.2.10";

    /// <summary>An AP-REQ for <paramref name="service"/> whose ticket is encrypted with <paramref name="etype"/>, in a Kerberos GSS token inside SPNEGO.</summary>
    internal static byte[] SpnegoKerberos(int etype, string service = "HTTP/app.corp.example.com") => Spnego(KerberosOid, Gss(KerberosOid, [0x01, 0x00, .. ApRequest(etype, service)]));

    internal static byte[] ApRequest(int etype, string service)
    {
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence(new Asn1Tag(TagClass.Application, 14)))
        using (w.PushSequence())
        {
            Field(w, 0, x => x.WriteInteger(5));
            Field(w, 1, x => x.WriteInteger(14));
            Field(w, 2, x => x.WriteBitString(new byte[4]));
            Field(w, 3, x =>
            {
                using (x.PushSequence(new Asn1Tag(TagClass.Application, 1)))
                using (x.PushSequence())
                {
                    Field(x, 0, y => y.WriteInteger(5));
                    Field(x, 1, y => KerberosMessages.GeneralString(y, "CORP.EXAMPLE.COM"));
                    Field(x, 2, y =>
                    {
                        using (y.PushSequence())
                        {
                            Field(y, 0, z => z.WriteInteger(2));
                            Field(y, 1, z =>
                            {
                                using (z.PushSequence())
                                    foreach (var part in service.Split('/')) KerberosMessages.GeneralString(z, part);
                            });
                        }
                    });
                    Field(x, 3, y => EncryptedData(y, etype));
                }
            });
            Field(w, 4, x => EncryptedData(x, etype));
        }
        return w.Encode();
    }

    private static void EncryptedData(AsnWriter w, int etype)
    {
        using (w.PushSequence())
        {
            Field(w, 0, x => x.WriteInteger(etype));
            Field(w, 1, x => x.WriteInteger(3));
            Field(w, 2, x => x.WriteOctetString(new byte[32]));
        }
    }

    private static void Field(AsnWriter w, int tag, Action<AsnWriter> write)
    {
        using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, tag))) write(w);
    }

    /// <summary>A GSS-API initial context token: [APPLICATION 0] with the mechanism's OID and its token unwrapped.</summary>
    internal static byte[] Gss(string oid, byte[] inner)
    {
        var o = new AsnWriter(AsnEncodingRules.DER);
        o.WriteObjectIdentifier(oid);
        byte[] body = [.. o.Encode(), .. inner];
        var w = new AsnWriter(AsnEncodingRules.DER);
        w.WriteEncodedValue(Tlv(0x60, body));
        return w.Encode();
    }

    private static byte[] Spnego(string firstMechanism, byte[]? mechToken)
    {
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
        using (w.PushSequence())
        {
            Field(w, 0, x => { using (x.PushSequence()) x.WriteObjectIdentifier(firstMechanism); });
            if (mechToken is not null) Field(w, 2, x => x.WriteOctetString(mechToken));
        }
        return Gss("1.3.6.1.5.5.2", w.Encode());
    }

    private static byte[] Tlv(byte tag, byte[] body)
    {
        var length = body.Length < 0x80 ? [(byte)body.Length] : body.Length < 0x100 ? new byte[] { 0x81, (byte)body.Length } : [0x82, (byte)(body.Length >> 8), (byte)body.Length];
        return [tag, .. length, .. body];
    }

    [Theory]
    [InlineData(EncryptionTypes.Aes256, false)]
    [InlineData(EncryptionTypes.Aes128, false)]
    [InlineData(EncryptionTypes.Rc4, true)]
    public void A_kerberos_ticket_is_read_for_its_encryption_type_and_service(int etype, bool weak)
    {
        var token = NegotiateTokens.Inspect(SpnegoKerberos(etype));
        Assert.Equal(new NegotiateToken(NegotiateMechanism.Kerberos, etype, "HTTP/app.corp.example.com"), token);
        Assert.Equal(weak, token.IsWeakTicket);
        // a Kerberos token sent without SPNEGO is read the same way
        Assert.Equal(etype, NegotiateTokens.Inspect(Gss(KerberosOid, [0x01, 0x00, .. ApRequest(etype, "HTTP/x")])).TicketEncryptionType);
    }

    [Fact]
    public void NTLM_is_recognised_raw_and_inside_SPNEGO()
    {
        var raw = Encoding.ASCII.GetBytes("NTLMSSP\0\x01\0\0\0");
        Assert.Equal(NegotiateMechanism.Ntlm, NegotiateTokens.Inspect(raw).Mechanism);
        Assert.Equal(NegotiateMechanism.Ntlm, NegotiateTokens.Inspect(Spnego(NtlmOid, raw)).Mechanism);
        Assert.Equal(NegotiateMechanism.Ntlm, NegotiateTokens.Inspect(Spnego(NtlmOid, null)).Mechanism);
    }

    [Fact]
    public void A_token_that_cannot_be_read_is_unknown()
    {
        Assert.Equal(NegotiateMechanism.Unknown, NegotiateTokens.Inspect([]).Mechanism);
        Assert.Equal(NegotiateMechanism.Unknown, NegotiateTokens.Inspect([0x60, 0x05, 0x06, 0x01]).Mechanism);
        Assert.Equal(NegotiateMechanism.Unknown, NegotiateTokens.Inspect("hello"u8).Mechanism);
    }

    [Fact]
    public void A_sid_goes_to_its_binary_form_and_back()
    {
        const string sid = "S-1-5-21-24210069-1193570508-4137316756-1104";
        Assert.Equal(sid, Sids.ToText(Sids.ToBytes(sid)));
        Assert.Equal("S-1-5-32-545", Sids.ToText(Convert.FromBase64String("AQIAAAAAAAUgAAAAIQIAAA==")));
    }
}
