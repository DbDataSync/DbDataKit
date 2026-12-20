using System.Formats.Asn1;

namespace DbDataKit.Kerberos;

/// <summary>What the first token of a browser's <c>Authorization: Negotiate</c> header carries.</summary>
public enum NegotiateMechanism
{
    /// <summary>A Kerberos AP-REQ: the ticket's encryption type and service name are read.</summary>
    Kerberos,

    /// <summary>NTLM, raw or inside SPNEGO.</summary>
    Ntlm,

    /// <summary>Anything else, or a token that cannot be read.</summary>
    Unknown,
}

/// <summary>A browser's first Negotiate token: its mechanism, and for Kerberos the ticket's encryption type and the service it was issued for.</summary>
/// <param name="Mechanism">Kerberos, NTLM or unknown.</param>
/// <param name="TicketEncryptionType">The type the service ticket is encrypted with (18 AES-256, 17 AES-128, 23 arcfour-hmac); null when not Kerberos.</param>
/// <param name="Service">The service principal name the ticket is for (<c>HTTP/app.corp.example.com</c>); null when not Kerberos.</param>
public sealed record NegotiateToken(NegotiateMechanism Mechanism, int? TicketEncryptionType = null, string? Service = null)
{
    /// <summary>A Kerberos ticket encrypted with a type other than AES.</summary>
    public bool IsWeakTicket => Mechanism == NegotiateMechanism.Kerberos && TicketEncryptionType is { } type && !EncryptionTypes.IsSupported(type);
}

/// <summary>
/// Reads a browser's first Negotiate token without accepting it: a GSS-API initial context token (RFC 2743, 3.1) of SPNEGO (RFC 4178) or of Kerberos
/// (RFC 4121), whose Kerberos AP-REQ (RFC 4120, 5.5.1) carries the ticket's encryption type in the clear. The home's Windows sign-in on Linux reads it
/// before the Negotiate handler, so an NTLM token or an arcfour-hmac ticket is refused with a message that says what to change.
/// Design: docs/kerberos.md#windows-sign-in-on-linux
/// </summary>
public static class NegotiateTokens
{
    private const string SpnegoOid = "1.3.6.1.5.5.2";
    private const string KerberosOid = "1.2.840.113554.1.2.2";
    private const string MicrosoftKerberosOid = "1.2.840.48018.1.2.2";
    private const string NtlmOid = "1.3.6.1.4.1.311.2.2.10";

    private static ReadOnlySpan<byte> NtlmSignature => "NTLMSSP\0"u8;

    /// <summary>What <paramref name="token"/> carries; <see cref="NegotiateMechanism.Unknown"/> for a token that cannot be read.</summary>
    public static NegotiateToken Inspect(ReadOnlySpan<byte> token)
    {
        try
        {
            return InspectGss(token, depth: 0);
        }
        catch (Exception ex) when (ex is AsnContentException or ArgumentException or InvalidOperationException or IndexOutOfRangeException or OverflowException)
        {
            return new NegotiateToken(NegotiateMechanism.Unknown);
        }
    }

    private static NegotiateToken InspectGss(ReadOnlySpan<byte> token, int depth)
    {
        if (token.StartsWith(NtlmSignature)) return new NegotiateToken(NegotiateMechanism.Ntlm);
        // a SPNEGO token after the first one is a NegTokenResp ([1]); the first is an initial context token: [APPLICATION 0] { OID, the mechanism's token }
        if (token.IsEmpty || token[0] != 0x60 || depth > 2) return new NegotiateToken(NegotiateMechanism.Unknown);
        var reader = new AsnReader(token.ToArray(), AsnEncodingRules.BER);
        var inner = reader.ReadEncodedValue().Span;
        var length = HeaderLength(inner);
        var body = inner[length..];
        var oidReader = new AsnReader(body.ToArray(), AsnEncodingRules.BER);
        var oidValue = oidReader.ReadEncodedValue();
        var oid = new AsnReader(oidValue, AsnEncodingRules.BER).ReadObjectIdentifier();
        var rest = body[oidValue.Length..];
        return oid switch
        {
            SpnegoOid => InspectSpnego(rest, depth),
            KerberosOid or MicrosoftKerberosOid => InspectKerberos(rest),
            NtlmOid => new NegotiateToken(NegotiateMechanism.Ntlm),
            _ => new NegotiateToken(NegotiateMechanism.Unknown),
        };
    }

    // NegotiationToken ::= CHOICE { negTokenInit [0] NegTokenInit, ... }; NegTokenInit ::= SEQUENCE { mechTypes [0], reqFlags [1], mechToken [2], ... }
    private static NegotiateToken InspectSpnego(ReadOnlySpan<byte> negotiation, int depth)
    {
        var reader = new AsnReader(negotiation.ToArray(), AsnEncodingRules.DER);
        var choice = reader.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0));
        var init = choice.ReadSequence();
        string? firstMechanism = null;
        byte[]? mechToken = null;
        while (init.HasData)
        {
            var tag = init.PeekTag();
            if (tag.HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
            {
                var types = init.ReadSequence(tag).ReadSequence();
                if (types.HasData) firstMechanism = types.ReadObjectIdentifier();
            }
            else if (tag.HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 2)))
            {
                mechToken = init.ReadSequence(tag).ReadOctetString();
            }
            else
            {
                init.ReadEncodedValue();
            }
        }

        if (mechToken is not null)
        {
            var inner = InspectGss(mechToken, depth + 1);
            if (inner.Mechanism != NegotiateMechanism.Unknown) return inner;
        }
        return firstMechanism switch
        {
            NtlmOid => new NegotiateToken(NegotiateMechanism.Ntlm),
            KerberosOid or MicrosoftKerberosOid => new NegotiateToken(NegotiateMechanism.Kerberos),
            _ => new NegotiateToken(NegotiateMechanism.Unknown),
        };
    }

    // after the OID: TOK_ID (2 bytes, 01 00 for an AP-REQ), then AP-REQ ::= [APPLICATION 14] SEQUENCE { pvno [0], msg-type [1], ap-options [2], ticket [3], authenticator [4] }
    private static NegotiateToken InspectKerberos(ReadOnlySpan<byte> rest)
    {
        if (rest.Length < 2 || rest[0] != 0x01 || rest[1] != 0x00) return new NegotiateToken(NegotiateMechanism.Kerberos);
        var request = new AsnReader(rest[2..].ToArray(), AsnEncodingRules.DER).ReadSequence(new Asn1Tag(TagClass.Application, 14)).ReadSequence();
        while (request.HasData)
        {
            var tag = request.PeekTag();
            if (!tag.HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 3))) { request.ReadEncodedValue(); continue; }
            // Ticket ::= [APPLICATION 1] SEQUENCE { tkt-vno [0], realm [1], sname [2] PrincipalName, enc-part [3] EncryptedData }
            var ticket = request.ReadSequence(tag).ReadSequence(new Asn1Tag(TagClass.Application, 1)).ReadSequence();
            string? service = null;
            int? type = null;
            while (ticket.HasData)
            {
                var field = ticket.PeekTag();
                if (field.HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 2)))
                {
                    // PrincipalName ::= SEQUENCE { name-type [0] Int32, name-string [1] SEQUENCE OF KerberosString }
                    var name = ticket.ReadSequence(field).ReadSequence();
                    name.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0));
                    var parts = name.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 1)).ReadSequence();
                    var names = new List<string>();
                    while (parts.HasData) names.Add(KerberosMessages.ReadGeneralString(parts));
                    service = string.Join('/', names);
                }
                else if (field.HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 3)))
                {
                    // EncryptedData ::= SEQUENCE { etype [0] Int32, kvno [1] UInt32 OPTIONAL, cipher [2] OCTET STRING }
                    var data = ticket.ReadSequence(field).ReadSequence();
                    data.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).TryReadInt32(out var etype);
                    type = etype;
                }
                else
                {
                    ticket.ReadEncodedValue();
                }
            }
            return new NegotiateToken(NegotiateMechanism.Kerberos, type, service);
        }
        return new NegotiateToken(NegotiateMechanism.Kerberos);
    }

    /// <summary>The length of a BER tag and length (short or long form) at the start of an encoded value.</summary>
    private static int HeaderLength(ReadOnlySpan<byte> encoded)
    {
        var first = encoded[1];
        return first < 0x80 ? 2 : 2 + (first & 0x7f);
    }
}
