using System.Runtime.CompilerServices;
using DbDataKit.Secrets;

namespace DbDataKit.Testing;

/// <summary>A secret store in memory, as a service's store answers: names listed, values read through the provider. The tests of Kerberos accounts keep them here.</summary>
public sealed class MemorySecrets : ISecretStore, ISecretProvider
{
    public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

    public string Name => "memory";

    public bool CanHandle(SecretRef reference) => reference.Kind == SecretRefKind.Secret;

    public ValueTask<SecretValue?> TryResolveAsync(SecretRef reference, CancellationToken ct = default) =>
        ValueTask.FromResult(Values.TryGetValue(reference.Target, out var v) ? SecretValue.From(v) : null);

    public Task SetAsync(SecretName name, SecretValue value, CancellationToken ct = default)
    {
        Values[name.ToString()] = value.RevealString();
        return Task.CompletedTask;
    }

    public Task DeleteAsync(SecretName name, CancellationToken ct = default)
    {
        Values.Remove(name.ToString());
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<SecretName> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.CompletedTask;
        foreach (var key in Values.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList()) yield return SecretName.Parse(key);
    }
}
