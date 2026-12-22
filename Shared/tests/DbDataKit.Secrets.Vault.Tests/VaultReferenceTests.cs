using DbDataKit.Connections;

namespace DbDataKit.Secrets.Vault.Tests;

public sealed class VaultReferenceTests
{
    [Theory]
    [InlineData("vault:corp/db/orders#password", "corp", "db/orders", "password", null)]
    [InlineData("vault:suite/app", "suite", "app", null, null)]
    [InlineData("VAULT:azure/orders-password@0123abcd", "azure", "orders-password", null, "0123abcd")]
    [InlineData("vault:corp/copies/orders@3#password", "corp", "copies/orders", "password", "3")]
    public void A_reference_names_the_connection_the_path_the_version_and_the_field(string text, string connection, string path, string? field, string? version)
    {
        var parsed = SecretRef.Parse(text);
        Assert.Equal(SecretRefKind.Vault, parsed.Kind);
        var reference = VaultReference.Parse(parsed.Target);
        Assert.Equal(new VaultReference(connection, path, field, version), reference);
        Assert.Equal(text.Replace("VAULT:", "vault:", StringComparison.Ordinal), reference.ToString());
    }

    [Theory]
    [InlineData("vault:corp", "<connection>/<path>")]
    [InlineData("vault:corp/../etc#x", "no '.' or '..' segment")]
    [InlineData("vault:corp/a b", "segments of letters")]
    [InlineData("vault:9corp/app", "not a connection name")]
    [InlineData("vault:corp/app#", "The field")]
    [InlineData("vault:corp/app@#x", "The version")]
    [InlineData("vault:corp/app@1.2", "The version")]
    public void A_malformed_reference_is_refused_naming_what_is_wrong(string text, string words)
    {
        Assert.False(SecretRef.TryParse(text, out _, out var error));
        Assert.Contains(words, error);
    }

    private static ConnectionLoadResult Load(string yaml) => ConnectionDefinitionLoader.LoadVaultConnection(yaml, "vaults/corp.yaml");

    [Fact]
    public void A_vault_connection_loads_and_is_refused_by_a_program_that_keeps_databases()
    {
        const string yaml = "schema: connection/2\nkind: openbao\nname: corp\nendpoint: https://vault.example.com:8200\nvault:\n  zone: main\n  mount: kv\nsign_in:\n  method: client_certificate\n";
        var load = Load(yaml);
        Assert.True(load.Ok, string.Join("\n", load.Diagnostics));
        Assert.Equal("kv", load.Definition!.Vault!.MountName);
        Assert.False(ConnectionDefinitionLoader.LoadDatabaseConnection(yaml, "connections/corp.yaml").Ok);
        Assert.True(ConnectionDefinitionLoader.LoadConnectionOfAnyKind(yaml, "connections/corp.yml").Ok);
    }

    [Theory]
    [InlineData("kind: openbao\nendpoint: http://vault.example.com:8200\nvault: { zone: main }\nsign_in: { method: client_certificate }", "Plain http is taken only")]
    [InlineData("kind: openbao\nendpoint: https://vault.example.com\nvault: { zone: main }\nsign_in: { method: token, key_secret: env:T }", "`method` is `token`, which does not match")]
    [InlineData("kind: hashicorp-vault\nendpoint: https://vault.example.com\nsign_in: { method: approle, client_id: r, client_secret_secret: env:S }", "`method` is `approle`, which does not match")]
    [InlineData("kind: hashicorp-vault\nendpoint: https://vault.example.com\nsign_in: { method: basic, user: a, password_secret: env:P }", "signs in with `client_certificate`")]
    [InlineData("kind: openbao\nendpoint: https://vault.example.com\nvault: { zone: main }\nsign_in: { method: client_certificate, certificate_file: /etc/c.pfx }", "`certificate_file`")]
    [InlineData("kind: openbao\nendpoint: https://vault.example.com\nsign_in: { method: client_certificate }", "names its zone")]
    [InlineData("kind: hashicorp-vault\nendpoint: https://vault.example.com\nvault: { zone: main }\nsign_in: { method: client_certificate }", "`zone` belongs to the kind `openbao`")]
    [InlineData("kind: azure-key-vault\nendpoint: https://x.vault.azure.net\nvault: { mount: kv }\nsign_in: { method: integrated }", "`mount` belongs to the kinds `openbao`")]
    [InlineData("kind: azure-key-vault\nendpoint: https://x.vault.azure.net\nsign_in: { method: oauth2_client_credentials, token_url: 'https://login.example.com/t', client_id: a, client_secret_secret: env:S }", "A client secret kept for the vault is not taken")]
    [InlineData("kind: openbao\nendpoint: https://vault.example.com\nvault: { zone: main }\nsign_in: { method: workload_identity, token_url: 'https://login.example.com/t', client_id: a }", "`workload_identity` signs in to the kind `azure-key-vault`")]
    [InlineData("kind: azure-key-vault\nendpoint: https://x.vault.azure.net\nsign_in: { method: workload_identity, token_url: 'https://login.example.com/t', client_id: a, client_secret_secret: env:S }", "`client_secret_secret`")]
    [InlineData("kind: azure-key-vault\nendpoint: https://x.vault.azure.net\nsign_in: { method: workload_identity, client_id: a }", "needs `token_url`")]
    [InlineData("kind: openbao\nvault: { zone: main }\nsign_in: { method: client_certificate }", "needs an `endpoint`")]
    [InlineData("kind: openbao\nendpoint: https://vault.example.com\nvault: { zone: main, cache: 30d }\nsign_in: { method: client_certificate }", "`cache` is `30d`")]
    [InlineData("kind: http\nendpoint: https://api.example.com\nvault: { mount: kv }", "`vault` belongs to the kinds")]
    public void A_vault_connection_that_breaks_a_rule_is_refused_naming_it(string body, string words)
    {
        var load = ConnectionDefinitionLoader.LoadConnectionOfAnyKind("schema: connection/2\nname: corp\n" + body, "connections/corp.yml");
        Assert.False(load.Ok);
        Assert.Contains(load.Diagnostics, d => d.ToString().Contains(words, StringComparison.Ordinal));
    }

    [Fact]
    public void Plain_http_to_the_loopback_address_is_taken()
    {
        var load = Load("schema: connection/2\nkind: openbao\nname: corp\nendpoint: http://127.0.0.1:8200\nvault:\n  zone: main\nsign_in:\n  method: client_certificate\n");
        Assert.True(load.Ok, string.Join("\n", load.Diagnostics));
    }
}
