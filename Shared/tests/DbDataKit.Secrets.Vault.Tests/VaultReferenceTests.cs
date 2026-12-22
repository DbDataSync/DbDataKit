using DbDataKit.Connections;

namespace DbDataKit.Secrets.Vault.Tests;

public sealed class VaultReferenceTests
{
    [Theory]
    [InlineData("vault:corp/db/orders#password", "corp", "db/orders", "password")]
    [InlineData("vault:suite/app", "suite", "app", null)]
    [InlineData("VAULT:azure/orders-password/0123abcd", "azure", "orders-password/0123abcd", null)]
    public void A_reference_names_the_connection_the_path_and_the_field(string text, string connection, string path, string? field)
    {
        var parsed = SecretRef.Parse(text);
        Assert.Equal(SecretRefKind.Vault, parsed.Kind);
        Assert.Equal(new VaultReference(connection, path, field), VaultReference.Parse(parsed.Target));
    }

    [Theory]
    [InlineData("vault:corp", "<connection>/<path>")]
    [InlineData("vault:corp/../etc#x", "no '.' or '..' segment")]
    [InlineData("vault:corp/a b", "segments of letters")]
    [InlineData("vault:9corp/app", "not a connection name")]
    [InlineData("vault:corp/app#", "The field")]
    public void A_malformed_reference_is_refused_naming_what_is_wrong(string text, string words)
    {
        Assert.False(SecretRef.TryParse(text, out _, out var error));
        Assert.Contains(words, error);
    }

    private static ConnectionLoadResult Load(string yaml) => ConnectionDefinitionLoader.LoadVaultConnection(yaml, "vaults/corp.yaml");

    [Fact]
    public void A_vault_connection_loads_and_is_refused_by_a_program_that_keeps_databases()
    {
        const string yaml = "schema: connection/2\nkind: openbao\nname: corp\nendpoint: https://vault.example.com:8200\nvault:\n  mount: kv\nsign_in:\n  method: token\n  key_secret: secret:dbdatakit:runner:vault:corp:token\n";
        var load = Load(yaml);
        Assert.True(load.Ok, string.Join("\n", load.Diagnostics));
        Assert.Equal("kv", load.Definition!.Vault!.MountName);
        Assert.False(ConnectionDefinitionLoader.LoadDatabaseConnection(yaml, "connections/corp.yaml").Ok);
        Assert.True(ConnectionDefinitionLoader.LoadConnectionOfAnyKind(yaml, "connections/corp.yml").Ok);
    }

    [Theory]
    [InlineData("kind: openbao\nendpoint: http://vault.example.com:8200\nsign_in: { method: token, key_secret: env:T }", "Plain http is taken only")]
    [InlineData("kind: openbao\nendpoint: https://vault.example.com\nsign_in: { method: token, key_secret: 'vault:other/token#t' }", "not read from a vault")]
    [InlineData("kind: openbao\nendpoint: https://vault.example.com\nsign_in: { method: basic, user: a, password_secret: env:P }", "signs in with `client_certificate`")]
    [InlineData("kind: azure-key-vault\nendpoint: https://x.vault.azure.net\nvault: { mount: kv }\nsign_in: { method: integrated }", "`mount` belongs to the kinds `openbao`")]
    [InlineData("kind: azure-key-vault\nendpoint: https://x.vault.azure.net\nsign_in: { method: token, key_secret: env:T }", "`token` signs in to the kinds")]
    [InlineData("kind: openbao\nendpoint: https://vault.example.com\nsign_in: { method: workload_identity, token_url: 'https://login.example.com/t', client_id: a }", "`workload_identity` signs in to the kind `azure-key-vault`")]
    [InlineData("kind: azure-key-vault\nendpoint: https://x.vault.azure.net\nsign_in: { method: workload_identity, token_url: 'https://login.example.com/t', client_id: a, client_secret_secret: env:S }", "`client_secret_secret`")]
    [InlineData("kind: azure-key-vault\nendpoint: https://x.vault.azure.net\nsign_in: { method: workload_identity, client_id: a }", "needs `token_url`")]
    [InlineData("kind: openbao\nsign_in: { method: token, key_secret: env:T }", "needs an `endpoint`")]
    [InlineData("kind: openbao\nendpoint: https://vault.example.com\nvault: { cache: 30d }\nsign_in: { method: token, key_secret: env:T }", "`cache` is `30d`")]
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
        var load = Load("schema: connection/2\nkind: openbao\nname: corp\nendpoint: http://127.0.0.1:8200\nsign_in:\n  method: approle\n  client_id: r\n  client_secret_secret: env:S\n");
        Assert.True(load.Ok, string.Join("\n", load.Diagnostics));
    }
}
