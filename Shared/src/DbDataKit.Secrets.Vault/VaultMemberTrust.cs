using System.Security.Cryptography.X509Certificates;

namespace DbDataKit.Secrets.Vault;

/// <summary>
/// What a member signs in to a vault with and how it knows it reached the right one: its own suite certificate, offered to OpenBao's and HashiCorp
/// Vault's certificate sign-in, and its check of an <c>openbao</c> node's certificate, which must be a suite certificate of the kind <c>vault</c> that
/// names the connection's zone. The suite's trust library gives both; a test gives its own.
/// Design: docs/vaults.md#openbao-and-hashicorp-vault
/// </summary>
/// <param name="Certificate">The member's suite certificate with its key, read at each new connection so a renewed one is used.</param>
/// <param name="NodeProblem">Why a node's certificate is not a vault node of the zone given, or null when it is.</param>
public sealed record VaultMemberTrust(Func<X509Certificate2> Certificate, Func<X509Certificate2, string, string?> NodeProblem);
