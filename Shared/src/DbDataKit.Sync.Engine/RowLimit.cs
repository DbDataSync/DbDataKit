using System.Runtime.CompilerServices;
using DbDataKit.Sync.Drivers.Abstractions;

namespace DbDataKit.Sync.Engine;

/// <summary>Caps the rows a pass hands to its stage: the stream ends after the given number, whatever the reader would read next.</summary>
public static class RowLimit
{
    /// <summary>
    /// The first <paramref name="limit"/> rows of <paramref name="rows"/>. The reader is not asked for a row past the limit, and its enumerator is disposed when the stream ends, so the reader's command ends with it.
    /// A decorator over the stream, as <see cref="ReaderTiming.WithTiming"/> is, so every reader is held to the limit the same way.
    /// </summary>
    public static async IAsyncEnumerable<ChangeRow> AtMost(
        this IAsyncEnumerable<ChangeRow> rows,
        long limit,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (limit <= 0) yield break;
        var taken = 0L;
        await using var enumerator = rows.GetAsyncEnumerator(cancellationToken);
        while (await enumerator.MoveNextAsync())
        {
            yield return enumerator.Current;
            if (++taken >= limit) yield break;
        }
    }
}
