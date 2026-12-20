using DbDataKit.Delivery;

namespace DbDataKit.Server;

/// <summary>
/// The console's alert rules: <c>alerts.yml</c> in its configuration repository (<see cref="AlertRulesFile"/>). Read each time it is needed, so a rule edited by hand applies from the alert
/// service's next pass; a file that cannot be read stops each pass with its problem (the Delivery page shows it) and never turns the alerts off silently. A save edits the kind's entry in place,
/// keeps the file's comments and is committed naming the person.
/// Design: docs/configuration.md#what-a-state-database-keeps
/// </summary>
public sealed class ConsoleAlertRules(string directory) : IAlertRules
{
    private readonly object _lock = new();

    /// <summary>The git repository each saved rule is committed to; none in a test that keeps no history.</summary>
    public ConsoleConfigRepository? Config { get; init; }

    public string File => Path.Combine(directory, AlertRulesFile.FileName);

    /// <summary>The rules as the file says now, or its problem. The file is small and read each time, so a hand edit applies at once.</summary>
    public AlertRulesResult Read()
    {
        lock (_lock) return AlertRulesFile.Load(System.IO.File.Exists(File) ? System.IO.File.ReadAllText(File) : null, File);
    }

    /// <summary>Why the file cannot be read, or null.</summary>
    public string? Problem => Read().Problem;

    /// <inheritdoc />
    public IReadOnlyList<AlertRule> Rules() => Read() is var read && read is { Ok: true, Rules: { } rules } ? rules : throw new InvalidOperationException($"The alert rules cannot be read: {read.Problem}");

    /// <summary>
    /// Sets one rule. False when the rule changed since <paramref name="expectedVersion"/> was read (0 for a kind with no entry). Throws <see cref="ArgumentException"/> for a value the file
    /// cannot hold and <see cref="InvalidOperationException"/> when the file as it is now cannot be read.
    /// </summary>
    public bool Set(AlertRule rule, long expectedVersion)
    {
        lock (_lock)
        {
            var text = System.IO.File.Exists(File) ? System.IO.File.ReadAllText(File) : null;
            var now = AlertRulesFile.Load(text, File);
            if (!now.Ok) throw new InvalidOperationException($"The alert rules cannot be saved until the file reads again: {now.Problem}");
            if (now.Rules!.Single(r => r.Kind == rule.Kind).Version != expectedVersion) return false;
            var written = AlertRulesFile.With(text, rule, File);
            Directory.CreateDirectory(directory);
            System.IO.File.WriteAllText(File, written);
            Config?.Commit([File], $"Set the alert rule of {rule.Kind} ({(rule.Enabled ? "on" : "off")})");
            return true;
        }
    }
}
