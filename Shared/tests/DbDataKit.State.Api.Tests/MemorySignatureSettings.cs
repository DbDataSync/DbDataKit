using DbDataKit.State.Api;

namespace DbDataKit.State.Api.Tests;

/// <summary>A group's signature settings held in memory, for a test that sets them through the policy.</summary>
internal sealed class MemorySignatureSettings : ISignatureSettings
{
    private readonly Dictionary<string, string> _kinds = new(StringComparer.Ordinal);

    public string? Of(string kind) => _kinds.GetValueOrDefault(kind);

    public bool TestGroup { get; private set; }

    public void Set(string kind, bool required, DefinitionsCaller? caller) => _kinds[kind] = required ? "required" : "optional";

    public void SetTestGroup(bool test, DefinitionsCaller? caller) => TestGroup = test;
}
