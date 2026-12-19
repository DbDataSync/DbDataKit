using System.Globalization;

namespace DbDataKit.Runner.Execution;

/// <summary>A time, memory and CPU limit, each one optional: a missing one is the next rule's.</summary>
public sealed record LimitValues(TimeSpan? Timeout = null, int? MemoryMb = null, decimal? Cpu = null)
{
    public static LimitValues None { get; } = new();

    /// <summary>True when no limit is set.</summary>
    public bool IsEmpty => Timeout is null && MemoryMb is null && Cpu is null;
}

/// <summary>
/// The limits a Runner group gives its tasks, from the <c>limits:</c> section of its <c>runner.yaml</c>: the default a task gets when its manifest asks for
/// nothing, the ceiling no ask goes over, and, for one package, a ceiling of its own. A task's manifest asks; it gets the lower of its ask and its ceiling,
/// and the run's log says when an ask was lowered and which setting raises it. The sandbox launcher's own ceiling is applied after this one, as the machine's
/// hard limit.
/// <para>
/// A limit the section does not set is the executor's built-in default (one hour, 2048 MiB, no CPU limit), and a ceiling it does not set is the default:
/// a task that asks for more than the default gets the default until an administrator raises the ceiling, for the group or for that package.
/// </para>
/// Design: DbDataRunner/README.md#the-limits-of-a-task
/// </summary>
public sealed record GroupLimits(LimitValues Default, LimitValues Ceiling, IReadOnlyDictionary<string, LimitValues> Packages)
{
    /// <summary>The file and section the limits are set in, as a note names them.</summary>
    public const string Source = "runner.yaml";

    /// <summary>The limits a task gets when neither its manifest nor its group sets one: one hour and 2048 MiB, and no CPU limit.</summary>
    public static LimitValues BuiltIn { get; } = new(TimeSpan.FromHours(1), 2048);

    /// <summary>No limit set: every task gets the built-in defaults, and they are its ceiling.</summary>
    public static GroupLimits None { get; } = new(LimitValues.None, LimitValues.None, new Dictionary<string, LimitValues>(StringComparer.Ordinal));

    /// <summary>
    /// The time, memory and CPU limit a task of <paramref name="package"/> runs with, given its ask and the built-in defaults, and one note for each ask that
    /// was lowered, naming the setting that raises it.
    /// </summary>
    public (LimitValues Limits, IReadOnlyList<string> Notes) Apply(string package, LimitValues asked, LimitValues builtIn)
    {
        ArgumentNullException.ThrowIfNull(asked);
        ArgumentNullException.ThrowIfNull(builtIn);
        var own = Packages.GetValueOrDefault(package);
        var notes = new List<string>();

        T? Pick<T>(string key, string what, T? ask, T? groupDefault, T? builtInDefault, T? ceiling, T? packageCeiling, Func<T, string> show) where T : struct, IComparable<T>
        {
            var byDefault = groupDefault ?? builtInDefault;
            var most = packageCeiling ?? ceiling ?? byDefault;
            var granted = ask ?? byDefault;
            if (most is not { } limit || (granted is { } g && g.CompareTo(limit) <= 0)) return granted;
            if (ask is { } asking)
            {
                var raise = packageCeiling is not null
                    ? $"limits.packages.{package}.{key} in {Source}"
                    : $"limits.ceiling.{key} in {Source}, or limits.packages.{package}.{key} for this package alone";
                notes.Add($"The task's {what} of {show(asking)} is over the group's ceiling of {show(limit)} ({raise}), so the task runs with {show(limit)}.");
            }
            return limit;
        }

        static string Whole(int value) => value.ToString(CultureInfo.InvariantCulture);
        static string Cores(decimal value) => value.ToString(CultureInfo.InvariantCulture);
        var timeout = Pick("timeout", "time limit", asked.Timeout, Default.Timeout, builtIn.Timeout, Ceiling.Timeout, own?.Timeout, DbDataKit.Runner.PackageManifestWriter.Duration);
        var memory = Pick("memory_mb", "memory limit in MiB", asked.MemoryMb, Default.MemoryMb, builtIn.MemoryMb, Ceiling.MemoryMb, own?.MemoryMb, Whole);
        var cpu = Pick("cpu", "CPU limit", asked.Cpu, Default.Cpu, builtIn.Cpu, Ceiling.Cpu, own?.Cpu, Cores);
        return (new LimitValues(timeout, memory, cpu), notes);
    }
}
