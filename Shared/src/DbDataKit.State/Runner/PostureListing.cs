namespace DbDataKit.State;

/// <summary>A confirmation a binding records: the setting it loosens, its scope, who gave it, when, and the note.</summary>
public sealed record PostureChoice(string Scope, string Setting, string ChosenBy, DateTimeOffset ChosenAt, string? Note);

/// <summary>A confirmation and the server whose bindings hold it: <c>console</c> for its <c>bindings.yml</c>, a server's name for the <c>bindings.yaml</c> of its configuration folder.</summary>
public sealed record PostureHolding(string Holder, PostureChoice Choice);

/// <summary>One line of the combined list of posture choices: the choice once, whichever tables hold it, with every holder named.</summary>
public sealed record PostureEntry(string Setting, string Scope, string ChosenBy, DateTimeOffset ChosenAt, string? Note, IReadOnlyList<string> HeldBy, string? Default, string? Effect);

/// <summary>
/// The combined, read-only list of the confirmations the bindings record: the console's <c>bindings.yml</c> and the <c>bindings.yaml</c> of each server's configuration folder in the
/// configuration repository. Enforcement stays with the server that holds the binding: this only reads. A confirmation appears <b>once</b> for a setting and scope, whichever file
/// holds it, and names the holders; when several hold it the earliest is the one shown (who and when are the first record), the others are only named.
/// Design: docs/channel-bindings.md#the-combined-list
/// </summary>
public static class PostureListing
{
    /// <summary>The choices, one entry per setting and scope, ordered by scope and setting.</summary>
    public static IReadOnlyList<PostureEntry> Merge(IEnumerable<PostureHolding> holdings) =>
        [.. holdings.GroupBy(h => (h.Choice.Setting, h.Choice.Scope))
            .Select(g =>
            {
                var first = g.OrderBy(h => h.Choice.ChosenAt).ThenBy(h => h.Holder, StringComparer.Ordinal).First().Choice;
                var setting = PostureSetting.Find(first.Setting);
                return new PostureEntry(first.Setting, first.Scope, first.ChosenBy, first.ChosenAt, first.Note, [.. g.Select(h => h.Holder).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)], setting?.Default, setting?.Effect);
            })
            .OrderBy(e => e.Scope, StringComparer.Ordinal).ThenBy(e => e.Setting, StringComparer.Ordinal)];

    /// <summary>
    /// The confirmations a server's <c>bindings.yaml</c> records, as choices: each production connection confirmed in a channel (scope
    /// <c>bindings/runner/&lt;package&gt;/&lt;slot&gt;/&lt;channel&gt;</c> for a Runner's package, <c>bindings/&lt;kind&gt;/&lt;name&gt;/&lt;slot&gt;/&lt;channel&gt;</c> for another kind),
    /// and each version allowed outside the sandbox in a channel (<c>&lt;name&gt;@&lt;version&gt;:&lt;channel&gt;</c>).
    /// </summary>
    public static IEnumerable<PostureChoice> FromBindings(IEnumerable<ChannelBindings> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        foreach (var entry in entries)
        {
            var section = entry.Kind == DefinitionKindNames.Integration ? "runner" : entry.Kind;
            foreach (var (slot, grant) in entry.ProductionConfirmed.OrderBy(g => g.Key, StringComparer.Ordinal))
                yield return new PostureChoice($"bindings/{section}/{entry.Name}/{slot}/{entry.Channel}", PostureSetting.ProductionBindingOnNonProduction.Name, grant.By, grant.At, grant.Note);
            foreach (var (version, grant) in entry.RunWithoutSandbox.OrderBy(g => g.Key, StringComparer.Ordinal))
                yield return new PostureChoice($"{entry.Name}@{version}:{entry.Channel}", PostureSetting.Unsandboxed.Name, grant.By, grant.At, grant.Note);
        }
    }
}
