namespace DbDataKit.Dialect;

/// <summary>
/// The scheme of a lineage id of the suite's own objects (<c>dbdatakit://&lt;deployment&gt;/&lt;kind&gt;/...</c>) and the retired one it replaced
/// (<c>suite://&lt;instance&gt;/&lt;kind&gt;/&lt;name&gt;</c>). They live in this library, which has no dependencies, because the lineage library, the state
/// library (stored quality results), the quality library (<c>check/1</c>) and the knowledge library all refuse an id of the retired scheme and none of
/// them may bring in another.
/// Design: docs/lineage.md#identity
/// </summary>
public static class LineageSchemes
{
    /// <summary>The scheme of an object of the suite: a node of the dependency graph, a deployment node, a served object.</summary>
    public const string Suite = "dbdatakit://";

    /// <summary>The scheme the suite's objects had before the key named a deployment. An id with it is refused wherever it is read.</summary>
    public const string Retired = "suite://";

    /// <summary>Whether <paramref name="id"/> is an id of the retired scheme.</summary>
    public static bool IsRetired(string? id) => id is not null && id.TrimStart().StartsWith(Retired, StringComparison.Ordinal);

    /// <summary>The words of a refusal of such an id, for the file or record <paramref name="where"/> names.</summary>
    public static string RetiredRefusal(string where, string id) =>
        $"{where} holds the lineage id `{id}`, of the retired scheme `{Retired}`. Ids of the suite's objects are `{Suite}<deployment>/<kind>/...` now; write it again, or build it again with this version.";
}
