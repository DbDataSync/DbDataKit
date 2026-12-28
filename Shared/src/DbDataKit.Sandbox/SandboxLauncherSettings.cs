namespace DbDataKit.Sandbox;

/// <summary>
/// What the launcher's administrator sets: the launcher's folders, the runtimes a request may name and their images, the account runs use, the
/// ceilings of the limits, the accounts the launcher serves and the container platform's runtime. A request can change none of these.
/// </summary>
/// <param name="Root">The launcher's folder: <c>runs</c> holds each run's folder, <c>shared</c> the folders runs may read.</param>
/// <param name="Runtimes">Each runtime a request may name, and the image it runs in.</param>
public sealed record SandboxLauncherSettings(string Root, IReadOnlyDictionary<string, string> Runtimes)
{
    /// <summary>
    /// The account (uid) a run's process has inside its container; never root, never a service's account. Its group is the caller's, so it reaches
    /// the run's folder (<see cref="SandboxFolders"/>).
    /// </summary>
    public int SandboxUid { get; init; } = 65534;

    /// <summary>The ceiling of a request's memory limit, in megabytes.</summary>
    public int MaxMemoryMb { get; init; } = 2048;

    /// <summary>The ceiling of a request's CPU limit.</summary>
    public double MaxCpus { get; init; } = 2;

    /// <summary>The ceiling of a container's process limit: the run's own, plus <see cref="GvisorProcessAllowance"/> under gVisor.</summary>
    public int MaxProcesses { get; init; } = 512;

    /// <summary>
    /// What the launcher adds to a run's process limit under <c>runsc</c>, where the container's limit also counts gVisor's own processes and
    /// threads, so a run's limit means the same under runc and gVisor.
    /// </summary>
    public int GvisorProcessAllowance { get; init; } = 256;

    /// <summary>
    /// The ceiling of a request's time limit, in seconds: one hour, the Runner's default time limit of a task, so a task that names no limit runs
    /// under any launcher left at its defaults.
    /// </summary>
    public int MaxTimeoutSeconds { get; init; } = 3600;

    /// <summary>The most variables a request may set.</summary>
    public int MaxVariables { get; init; } = 64;

    /// <summary>The most bytes of names and values a request's variables may hold together.</summary>
    public int MaxVariableBytes { get; init; } = 65536;

    /// <summary>The most bytes the launcher keeps of each of a run's two output streams; the rest is cut and the result says so.</summary>
    public int MaxOutputBytes { get; init; } = 1024 * 1024;

    /// <summary>The most bytes of one message the launcher reads from a caller.</summary>
    public int MaxRequestBytes { get; init; } = 1024 * 1024;

    /// <summary>The command of the probe run at the launcher's start, in the image of the first runtime.</summary>
    public IReadOnlyList<string> ProbeCommand { get; init; } = ["true"];

    /// <summary>The probe run's memory limit, in megabytes.</summary>
    public int ProbeMemoryMb { get; init; } = 64;

    /// <summary>The probe run's process limit.</summary>
    public int ProbeProcesses { get; init; } = 16;

    /// <summary>The probe run's time limit, in seconds; the first pull of the image is not counted.</summary>
    public int ProbeTimeoutSeconds { get; init; } = 60;

    /// <summary>
    /// The accounts (uids) the launcher answers on its socket, read from the caller's peer credentials. A caller whose account is not listed is
    /// refused, whatever the mode of the socket file.
    /// </summary>
    public IReadOnlySet<long> ServedAccounts { get; init; } = new HashSet<long>();

    /// <summary>
    /// The accounts (SIDs) the launcher answers on its named pipe on Windows, read from the token of the pipe's client. The pipe's access list
    /// names the same accounts, so the list is checked twice.
    /// </summary>
    public IReadOnlySet<string> ServedSids { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The container platform's own runtime.</summary>
    public const string RuncRuntime = "runc";

    /// <summary>gVisor's runtime, as <c>install-gvisor.sh</c> registers it with Docker.</summary>
    public const string GvisorRuntime = "runsc";

    /// <summary>
    /// The container platform's runtime: <c>runc</c>, or <c>runsc</c> for gVisor where the administrator registered it with the platform. The
    /// launcher sets it on every container; a request cannot name one.
    /// </summary>
    public string ContainerRuntime { get; init; } = RuncRuntime;

    /// <summary>What a container's process limit gets beside a run's own: <see cref="GvisorProcessAllowance"/> under gVisor, otherwise 0.</summary>
    public int ProcessAllowance => ContainerRuntime == GvisorRuntime ? GvisorProcessAllowance : 0;

    /// <summary>
    /// The security options of a run's container: <c>no-new-privileges</c> always, and under gVisor also <c>label=disable</c>, since
    /// <c>runsc</c> refuses to start a container that has an SELinux label ("SELinux is not supported"), which the platform gives every container
    /// on a machine that enforces SELinux (Fedora CoreOS, the keeper's VM). Where SELinux is off, the platform ignores the option.
    /// Design: docs/sandbox.md#selinux-and-gvisor
    /// </summary>
    public IReadOnlyList<string> SecurityOptions => ContainerRuntime == GvisorRuntime ? [NoNewPrivileges, SelinuxLabelOff] : [NoNewPrivileges];

    /// <summary>The security option that keeps a container's processes from gaining privileges (setuid programs, file capabilities).</summary>
    public const string NoNewPrivileges = "no-new-privileges";

    /// <summary>The security option that starts a container with no SELinux label.</summary>
    public const string SelinuxLabelOff = "label=disable";

    /// <summary>The size of the in-memory <c>/tmp</c> of each run, in megabytes; it counts against the run's memory.</summary>
    public int TmpMb { get; init; } = 64;

    /// <summary>
    /// On Windows, the folder that holds the relay program (<see cref="SandboxRelay.ProgramFile"/>), shared read-only into a run that asks for a relay
    /// (<see cref="SandboxRequest.Relay"/>). Null on Linux, where a request that asks for one is refused.
    /// </summary>
    public string? RelayProgram { get; init; }

    /// <summary>How long the launcher waits for a run's relay to listen before it fails the run, in seconds.</summary>
    public int RelayStartSeconds { get; init; } = 30;

    // the container platform reads Linux paths, so the parts are joined with / whatever the machine that builds the request
    internal string RunsFolder => Root.TrimEnd('/') + "/runs";

    internal string SharedFolder => Root.TrimEnd('/') + "/shared";
}
