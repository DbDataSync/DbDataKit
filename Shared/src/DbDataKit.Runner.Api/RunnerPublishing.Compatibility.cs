using DbDataKit.Lineage;
using DbDataKit.Runner.Deployments;
using DbDataKit.State;

namespace DbDataKit.Runner.Api;

/// <summary>A move held because it removes or retypes a column another definition reads (409, code <see cref="RunnerRefusalCodes.Compatibility"/>): the same move with <c>confirm_compatibility</c> goes ahead.</summary>
public sealed class RunnerCompatibilityException(string message, IReadOnlyList<CompatibilityFinding> findings) : RunnerPublishException(409, message)
{
    public IReadOnlyList<CompatibilityFinding> Findings { get; } = findings;
}

public sealed partial class RunnerPublishing
{
    /// <summary>The audit verb of a move that went ahead after the administrator or publisher confirmed its compatibility warning.</summary>
    public const string CompatibilityConfirmedVerb = "runner.package.compatibility";

    /// <summary>
    /// The runner's connection of a name (its catalog), which names a package's tables by the connection each channel binds to their slot, so the compatibility check compares the tables the runs touch; null names them by the slot.
    /// </summary>
    public Func<string, DbDataKit.Connections.ConnectionDefinition?>? ConnectionOf { get; init; }

    private string GroupInstance => RunnerIdentity.InstanceId(_state);

    /// <summary>The check of a stored <paramref name="version"/> of <paramref name="name"/> serving in <paramref name="channel"/>, against the nodes of every channel the group serves.</summary>
    public CompatibilityAnswer CompatibilityOf(string name, string channel, int version) =>
        RunnerCompatibility.CheckVersion(_state, Publisher, GroupInstance, name, channel, version, ConnectionOf);

    /// <summary>The check of a version that is not stored yet (a publish): its manifest and files, of which <see cref="PackageLineage.Path"/> is the node description. A file the runner does not hold yet is not read, and nothing is checked.</summary>
    public CompatibilityAnswer CompatibilityOf(string name, string channel, string manifest, IReadOnlyList<ArtifactRef> files)
    {
        if (files.FirstOrDefault(f => f.Path == PackageLineage.Path) is not { } file) return CompatibilityAnswer.Nothing;
        if ((file.PayloadId ?? Find(file.Sha256.ToLowerInvariant())) is not { } payload) return CompatibilityAnswer.Nothing;
        string text;
        using (var reader = new StreamReader(_payloads.OpenRead(payload))) text = reader.ReadToEnd();
        return RunnerCompatibility.Check(_state, Publisher, GroupInstance, name, channel, manifest, text, "as published", ConnectionOf);
    }

    /// <summary>
    /// What a move does with the check's answer: nothing when it found nothing; a <see cref="RunnerCompatibilityException"/> with the warning when it found something and <paramref name="confirmed"/> is false; and when it is true, the
    /// confirmation recorded in the audit (<see cref="CompatibilityConfirmedVerb"/>, with each finding) and returned as the words the move keeps in its note.
    /// </summary>
    internal string? Compatible(string name, string channel, string move, CompatibilityAnswer answer, bool confirmed, RunnerActor actor)
    {
        if (CompatibilityCheck.Warning(move, answer.Findings) is not { } warning) return null;
        if (!confirmed)
            throw new RunnerCompatibilityException($"{warning} To go ahead anyway, send the same call again with confirm_compatibility: true; the runner keeps your confirmation in its audit and in the note of the move.", answer.Findings)
                { Code = RunnerRefusalCodes.Compatibility };
        Record(CompatibilityConfirmedVerb, actor, "package", $"{name}/{channel}", DbDataKit.State.AuditEvent.Ok,
            new { kind = Kind, name, channel, move, findings = answer.Findings.Select(f => new { f.Reader, f.Table, f.Column, f.Change, f.TypeBefore, f.TypeAfter, f.WholeTable }).ToArray() });
        return $"compatibility warning confirmed by {actor.Id}: {warning}";
    }
}
