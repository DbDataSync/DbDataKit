using System.Reflection;
using DbDataKit.Jobs;

namespace DbDataKit.Runner.EngineHost;

/// <summary>Finds the job class that declares a task (<c>[RunnerTask("name")]</c>) among the classes of some assemblies.</summary>
public static class TaskJobs
{
    /// <summary>The job classes of <paramref name="assembly"/>: concrete classes deriving from <see cref="RunnerJobBase"/> with a <see cref="RunnerTaskAttribute"/>. A type that cannot be loaded is skipped while others load.</summary>
    public static IReadOnlyList<Type> Of(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = [.. ex.Types.Where(t => t is not null)!];
            if (types.Length == 0) throw;
        }

        return [.. types.Where(t => t is { IsClass: true, IsAbstract: false } && typeof(RunnerJobBase).IsAssignableFrom(t) && t.GetCustomAttribute<RunnerTaskAttribute>(inherit: false) is not null)];
    }

    /// <summary>
    /// The one class of <paramref name="jobs"/> that declares <paramref name="taskName"/>; null when none does. More than one is an <see cref="InvalidOperationException"/> naming them, because a task has one job.
    /// </summary>
    public static Type? Find(IEnumerable<Type> jobs, string taskName, string where)
    {
        var found = jobs.Where(t => t.GetCustomAttribute<RunnerTaskAttribute>(inherit: false)?.Name == taskName).Distinct().ToList();
        return found.Count switch
        {
            0 => null,
            1 => found[0],
            _ => throw new InvalidOperationException($"{where} has {found.Count} job classes with [RunnerTask(\"{taskName}\")] ({string.Join(", ", found.Select(t => t.FullName))}); a task has one."),
        };
    }
}
