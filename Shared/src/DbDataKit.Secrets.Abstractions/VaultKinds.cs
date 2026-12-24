namespace DbDataKit.Secrets;

/// <summary>
/// The vaults the suite reads secrets from: a vault connection's kind, and the provider a zone of the trust policy names for its secrets.
/// Design: docs/vaults.md
/// </summary>
public static class VaultKinds
{
    /// <summary>OpenBao, which the suite runs itself, one cluster per zone.</summary>
    public const string OpenBao = "openbao";

    /// <summary>A HashiCorp Vault the customer runs: the same API as <see cref="OpenBao"/>.</summary>
    public const string HashiCorpVault = "hashicorp-vault";

    /// <summary>An Azure Key Vault the customer runs.</summary>
    public const string AzureKeyVault = "azure-key-vault";

    public static readonly IReadOnlyList<string> All = [OpenBao, HashiCorpVault, AzureKeyVault];
}
