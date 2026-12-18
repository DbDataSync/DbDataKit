using DbDataKit.Kerberos;

namespace DbDataKit.Identity;

/// <summary>
/// The home's Windows sign-in on Linux: people's Kerberos tickets for an SPN registered on one of the service's Kerberos accounts
/// (<c>HTTP/&lt;name&gt;</c>), accepted with that account's keytab, and their SID, name and groups read from the domain's directory with an LDAP (GSSAPI)
/// bind. The process signs in to the domain as the account (<see cref="KerberosProcessAccount"/>), which puts the keytab where the Negotiate handler reads it.
/// Only Kerberos is taken: an NTLM token is refused, and so is a ticket encrypted with a type other than AES, naming the account setting to change.
/// Design: docs/kerberos.md#windows-sign-in-on-linux
/// </summary>
/// <param name="account">The name of the Kerberos account whose keytab holds the SPNs (<c>web</c>).</param>
/// <param name="source">The service's Kerberos accounts.</param>
/// <param name="ldapServers">The domain controllers to read people's groups from (<c>dc1.corp.example.com</c>, <c>host:port</c>); empty: the account's KDCs, else the domain's name.</param>
/// <param name="process">The process's account; null: <see cref="KerberosProcessAccount.Current"/>.</param>
public sealed class WindowsSignInOnLinux(string account, KerberosProcessAccount.Source source, IReadOnlyList<string> ldapServers, KerberosProcessAccount? process = null)
{
    /// <summary>What the process's sign-in as the account is for, in the audit and in the refusal of a second account.</summary>
    public const string UsedBy = "The identity home's Windows sign-in";

    private readonly KerberosProcessAccount _process = process ?? KerberosProcessAccount.Current;
    private Ready? _ready;

    private sealed record Ready(KerberosAccount Account, DomainDirectory Directory);

    /// <summary>The Kerberos account the sign-in accepts tickets with.</summary>
    public string Account => account;

    /// <summary>
    /// Null when the sign-in can take tickets for <paramref name="host"/>; else what stops it: the account is missing, the process signs in as another
    /// account, the account has no SPN <c>HTTP/&lt;host&gt;</c>, the directory cannot be read, or the account's <c>msDS-SupportedEncryptionTypes</c> lets
    /// the domain issue arcfour-hmac tickets for it. A success is kept; a problem is checked again at the next sign-in.
    /// </summary>
    public async Task<string?> ProblemAsync(string host, CancellationToken ct)
    {
        // two first sign-ins at once both prepare: the process's sign-in is idempotent, and either result is kept
        var ready = _ready;
        if (ready is null)
        {
            try
            {
                ready = _ready = await PrepareAsync(ct);
            }
            catch (Exception ex) when (ex is KerberosException or KerberosAccountConflictException or KeyNotFoundException or InvalidOperationException or IOException or PlatformNotSupportedException)
            {
                return ex.Message;
            }
        }

        var spn = "HTTP/" + host;
        return ready.Account.Spns.Any(s => string.Equals(s, spn, StringComparison.OrdinalIgnoreCase))
            ? null
            : $"People reach the identity home at {host}, and the Kerberos account '{account}' ({ready.Account.Principal}) holds no key for {spn}. "
              + $"Register the SPN on the account in the domain (setspn -S {spn} {ready.Account.Account}), then enter the account again with {spn} among its service names.";
    }

    private async Task<Ready> PrepareAsync(CancellationToken ct)
    {
        await _process.UseAsync(account, UsedBy, source, ct);
        var described = await source.Accounts.GetAsync(account, ct)
            ?? throw new KeyNotFoundException($"The Windows sign-in accepts tickets with the Kerberos account '{account}', which this service does not hold.");
        var directory = new DomainDirectory(described.Domain, DomainDirectory.ServersFor(described, ldapServers));
        var types = await directory.SupportedEncryptionTypesAsync(described.Account, ct);
        if (types is not { } bits || (bits & EncryptionTypes.DirectoryAesBits) == 0)
            throw new KerberosException(
                $"The account {described.Account} has {EncryptionTypes.DirectoryAttribute} {(types is null ? "unset" : $"= {types}")}, so the domain may encrypt people's tickets for it with arcfour-hmac, which the sign-in does not accept. "
                + $"Set {EncryptionTypes.DirectoryAttribute} to 24 (AES-128 and AES-256) on {described.Account} in Active Directory, then set its password again.");
        return new Ready(described, directory);
    }

    /// <summary>Why a browser's first token is refused before it is accepted, or null to accept it: NTLM, a ticket with no AES encryption, or a token that is not Kerberos.</summary>
    public string? Refuse(NegotiateToken token)
    {
        var principal = _ready?.Account.Account ?? account;
        return token.Mechanism switch
        {
            NegotiateMechanism.Ntlm =>
                "The browser offered NTLM, which this home does not take on Linux: it signs people in with Kerberos only. A browser falls back to NTLM when it gets no Kerberos ticket for the address: "
                + "check that the address's name has its SPN (HTTP/<name>) on the account, and that the browser sends Windows credentials to this site (the Local intranet zone, or the policy that lists it).",
            NegotiateMechanism.Kerberos when token.IsWeakTicket =>
                $"The ticket for {token.Service ?? "this site"} is encrypted with {EncryptionTypes.Name(token.TicketEncryptionType!.Value)}, which this home does not accept. "
                + $"Set {EncryptionTypes.DirectoryAttribute} to 24 (AES-128 and AES-256) on the account {principal} in Active Directory, set its password again, and sign out of Windows and in again for a new ticket.",
            NegotiateMechanism.Kerberos => null,
            _ => "The browser's Negotiate token is not one this home reads (Kerberos is the one it takes on Linux).",
        };
    }

    /// <summary>The person whose ticket was accepted, from the directory: SID, <c>DOMAIN\name</c>, UPN and every group.</summary>
    public Task<DomainAccount> FindAsync(string principal, CancellationToken ct) =>
        (_ready ?? throw new InvalidOperationException("The Windows sign-in was not made ready (ProblemAsync) before a person was looked up.")).Directory.FindAsync(principal, ct);
}
