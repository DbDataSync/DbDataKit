namespace DbDataKit.Cli;

/// <summary>How a step is approved: ask every time, ask once per session, or do not ask.</summary>
public enum Prompting
{
    Ask,
    AskOnce,
    DoNotAsk,
}

/// <summary>The person's answer to one step an agent asked to take.</summary>
public sealed record ApprovalDecision(bool Approved, string? Note = null);

/// <summary>How a step is approved when nothing else says, from its traits.</summary>
public static class TraitPrompting
{
    /// <summary>
    /// The strictest of the step's traits wins: reads definitions and reads data do not ask; writes definitions or files ask once per conversation; writes data, changes structure, deletes,
    /// outward and elevated ask every time.
    /// </summary>
    public static Prompting Default(Traits traits) =>
        (traits & (Traits.WritesData | Traits.ChangesStructure | Traits.Deletes | Traits.Outward | Traits.Elevated)) != Traits.None ? Prompting.Ask
        : traits.HasFlag(Traits.WritesDefinitions) ? Prompting.AskOnce
        : Prompting.DoNotAsk;
}
