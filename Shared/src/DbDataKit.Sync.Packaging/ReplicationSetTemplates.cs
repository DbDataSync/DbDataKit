using System.Reflection;
using DbDataKit.Runner;

namespace DbDataKit.Sync.Packaging;

/// <summary>
/// The tasks every replication set's package declares, as the jobs of Sync's engine declare them: the drain a replication becomes, and the set's own tasks a person starts by hand (its database setup, its preflight,
/// the rows and trials a screen waits for, the test of a script, the shape of a connection). They are read from <see cref="ResourceName"/>, a <c>package/1</c> manifest embedded in this library, so a package is made
/// without the engine's assembly and its drivers; the engine's tests generate the same text from the jobs and fail, naming the file, when it differs.
/// Each template has every part a package gives it but the connections (and, for the drain, its name, schedule and replication), which the set fills.
/// </summary>
public static class ReplicationSetTemplates
{
    /// <summary>The embedded manifest's resource name, and its file name beside this library's source.</summary>
    public const string ResourceName = "replication-set-tasks.yaml";

    /// <summary>The name of the drain's template in the manifest; a replication's task takes the replication's name.</summary>
    public const string DrainName = "drain";

    /// <summary>The embedded manifest as it is stored.</summary>
    public static string Text { get; } = ReadText();

    private static readonly Lazy<PackageManifest> Manifest = new(() => PackageManifestReader.Read(Text, ResourceName));

    /// <summary>The drain a replication becomes, with its inputs, progress, limits and retries; its name, schedule, <c>replication</c> input and connections are the replication's.</summary>
    public static PackageTask Drain => Manifest.Value.Tasks.Single(t => t.Name == DrainName);

    /// <summary>The set's own tasks in the order a package lists them after its replications, with no connections yet.</summary>
    public static IReadOnlyList<PackageTask> SetTasks => [.. Manifest.Value.Tasks.Where(t => t.Name != DrainName)];

    private static string ReadText()
    {
        using var stream = typeof(ReplicationSetTemplates).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The resource {ResourceName} is not in {typeof(ReplicationSetTemplates).Assembly.GetName().Name}; the library was built without it.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
