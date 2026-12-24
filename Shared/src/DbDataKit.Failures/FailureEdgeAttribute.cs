namespace DbDataKit.Failures;

/// <summary>
/// Marks a member as an edge: the last point before an exception would end a request, a run, a step or a background loop, or reach a person. Here
/// a catch may log the exception and build the words a person sees, through <see cref="FailureLog"/>; everywhere else a catch hands the exception on
/// or says, in a comment that starts <c>recovery:</c> or <c>retry:</c>, why it carries on. The analyzer of this library holds every project to it.
/// Design: docs/error-handling.md#exceptions-are-handled-at-the-edges
/// </summary>
/// <param name="guards">What the edge stands in front of, in a few words ("a request of the console's API", "one pass of the sweep loop").</param>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Property, Inherited = false)]
public sealed class FailureEdgeAttribute(string guards) : Attribute
{
    /// <summary>What the edge stands in front of.</summary>
    public string Guards { get; } = guards;
}
