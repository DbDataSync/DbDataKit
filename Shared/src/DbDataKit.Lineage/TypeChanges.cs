namespace DbDataKit.Lineage;

/// <summary>
/// When a column's or a member's type counts as changed. Types are compared without spaces and case (<c>DECIMAL(18, 2)</c> is <c>decimal(18,2)</c>). A change from one type to another that <see cref="Compatible"/> lists
/// keeps every reader working, so the compatibility check finds no reader of it and a release's list of changes does not raise the major number for it. The list is empty: every other type is a change that may break a reader.
/// Design: docs/lineage.md#the-compatibility-check
/// </summary>
public static class TypeChanges
{
    /// <summary>The changes of type that keep a reader working, each as its two types written as <see cref="Normal"/> gives them (<c>("int", "bigint")</c>).</summary>
    public static IReadOnlySet<(string Before, string After)> Compatible { get; } = new HashSet<(string, string)>();

    /// <summary>The type as the comparison reads it: no white space, lower case.</summary>
    public static string Normal(string type) => string.Concat(type.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();

    /// <summary>Whether the two are one type.</summary>
    public static bool Same(string before, string after) => string.Equals(Normal(before), Normal(after), StringComparison.Ordinal);

    /// <summary>Whether a reader of the type <paramref name="before"/> keeps working with <paramref name="after"/>: the same type, or a change <see cref="Compatible"/> lists.</summary>
    public static bool KeepsReaders(string before, string after) => Same(before, after) || Compatible.Contains((Normal(before), Normal(after)));
}
