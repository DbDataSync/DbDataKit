namespace DbDataKit.Sandbox;

/// <summary>
/// What the launcher's administrator sets: the launcher's folders, the runtimes a request may name and their images, the account runs use, the
/// ceilings of the limits, the accounts the launcher serves and the container platform's runtime. A request can change none of these.
/// </summary>
/// <param name="Root">The launcher's folder: <c>runs</c> holds each run's folder, <c>shared</c> the folders runs may read.</param>
/// <param name="Runtimes">Each runtime a request may name, and the image it runs in.</param>
public sealed record SandboxLauncherSettings(string Root, IReadOnlyDictionary<string, string> Runtimes)
{
    /// <summary>The account and group a run's process has inside its container, <c>uid:gid</c>; never root, never a service's account.</summary>
    public string SandboxAccount { get; init; } = "65534:65534";

    /// <summary>The ceiling of a request's memory limit, in megabytes.</summary>
    public int MaxMemoryMb { get; init; } = 2048;

    /// <summary>The ceiling of a request's CPU limit.</summary>
    public double MaxCpus { get; init; } = 2;

    /// <summary>The ceiling of a request's process limit.</summary>
    public int MaxProcesses { get; init; } = 256;

    /// <summary>The ceiling of a request's time limit, in seconds.</summary>
    public int MaxTimeoutSeconds { get; init; } = 600;

    /// <summary>The most variables a request may set.</summary>
    public int MaxVariables { get; init; } = 64;

    /// <summary>The most bytes of names and values a request's variables may hold together.</summary>
    public int MaxVariableBytes { get; init; } = 65536;

    /// <summary>The most bytes the launcher keeps of each of a run's two output streams; the rest is cut and the result says so.</summary>
    public int MaxOutputBytes { get; init; } = 1024 * 1024;

    /// <summary>
    /// The accounts (uids) the launcher answers on its socket, read from the caller's peer credentials. A caller whose account is not listed is
    /// refused, whatever the mode of the socket file.
    /// </summary>
    public IReadOnlySet<long> ServedAccounts { get; init; } = new HashSet<long>();

    /// <summary>
    /// The container platform's runtime: <c>runc</c>, or <c>runsc</c> for gVisor where the administrator registered it with the platform. The
    /// launcher sets it on every container; a request cannot name one.
    /// </summary>
    public string ContainerRuntime { get; init; } = "runc";

    /// <summary>The size of the in-memory <c>/tmp</c> of each run, in megabytes; it counts against the run's memory.</summary>
    public int TmpMb { get; init; } = 64;

    // the container platform reads Linux paths, so the parts are joined with / whatever the machine that builds the request
    internal string RunsFolder => Root.TrimEnd('/') + "/runs";

    internal string SharedFolder => Root.TrimEnd('/') + "/shared";
}
