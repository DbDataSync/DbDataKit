using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace DbDataKit.Host.Tests;

/// <summary>
/// A root token of a zone's OpenBao cluster, made the way a person makes one: from the recovery key the host of the zone's first node keeps, with
/// OpenBao's one-time-password flow (<c>sys/generate-root</c>). The Docker tests use it for what a node's sign-in may not do: mounting an engine,
/// writing and reading secrets, reading the Raft configuration and restoring a snapshot.
/// Design: docs/vaults.md#what-a-node-may-do-when-it-signs-in
/// </summary>
internal static class VaultRootToken
{
    /// <summary>A root token made at the node <paramref name="http"/> reaches, which needs no token, with the recovery key of <paramref name="zone"/>.</summary>
    public static async Task<string> MakeAsync(HttpClient http, HostVaultSecrets secrets, string zone, CancellationToken cancel)
    {
        var recovery = secrets.RecoveryKey(zone) ?? throw new InvalidOperationException($"the host keeps no recovery key of the zone '{zone}'");
        try
        {
            using var started = await http.PutAsJsonAsync("v1/sys/generate-root/attempt", new { }, cancel);
            var attempt = JsonNode.Parse(await started.Content.ReadAsStringAsync(cancel))!;
            Assert.True(started.IsSuccessStatusCode, attempt.ToJsonString());
            using var updated = await http.PutAsJsonAsync("v1/sys/generate-root/update", new { key = Convert.ToBase64String(recovery), nonce = (string)attempt["nonce"]! }, cancel);
            var update = JsonNode.Parse(await updated.Content.ReadAsStringAsync(cancel))!;
            Assert.True(updated.IsSuccessStatusCode, update.ToJsonString());
            return HostVaultSetUp.DecodeRoot((string)update["encoded_token"]!, (string)attempt["otp"]!);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(recovery);
        }
    }
}
