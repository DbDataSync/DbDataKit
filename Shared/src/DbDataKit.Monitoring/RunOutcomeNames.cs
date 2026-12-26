namespace DbDataKit.Monitoring;

/// <summary>
/// The words of <see cref="RunOutcome"/>, the one place they are spelt: what a Runner's API, its command line and its operations answer for a run's
/// outcome and take as a filter, and what a package manifest's after-run trigger lists in <c>on</c>. A word is the outcome's name in lower case with
/// an underscore between its words (<c>completed_with_failures</c>).
/// </summary>
public static class RunOutcomeNames
{
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string CompletedWithFailures = "completed_with_failures";
    public const string Failed = "failed";
    public const string Stopped = "stopped";
    public const string Interrupted = "interrupted";

    private static readonly Dictionary<RunOutcome, string> Words = new()
    {
        [RunOutcome.Running] = Running,
        [RunOutcome.Succeeded] = Succeeded,
        [RunOutcome.CompletedWithFailures] = CompletedWithFailures,
        [RunOutcome.Failed] = Failed,
        [RunOutcome.Stopped] = Stopped,
        [RunOutcome.Interrupted] = Interrupted,
    };

    /// <summary>The word of <paramref name="outcome"/>.</summary>
    public static string Of(RunOutcome outcome) => Words.TryGetValue(outcome, out var word) ? word : throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Not an outcome.");

    /// <summary>Every outcome's word, in the order of <see cref="RunOutcome"/>.</summary>
    public static IReadOnlyList<string> All { get; } = [.. Enum.GetValues<RunOutcome>().Select(Of)];

    /// <summary>
    /// The outcome <paramref name="text"/> names: its word, or the outcome's name in any case (<c>CompletedWithFailures</c>,
    /// <c>completedwithfailures</c>), which the Runner's API answered before the words had underscores.
    /// </summary>
    public static bool TryParse(string? text, out RunOutcome outcome)
    {
        foreach (var (one, word) in Words)
            if (string.Equals(text, word, StringComparison.Ordinal) || string.Equals(text, one.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                outcome = one;
                return true;
            }
        outcome = default;
        return false;
    }

    /// <summary>The message for a <paramref name="text"/> that names no outcome, listing the words.</summary>
    public static string NotAnOutcome(string text) => $"'{text}' is not an outcome ({string.Join(", ", All)}).";
}
