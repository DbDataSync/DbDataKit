using DbDataKit.Sandbox;
using DbDataKit.State;

namespace DbDataKit.Runner.Execution;

/// <summary>
/// How a Runner runs author code (<see cref="TaskRunRequest.Code"/> <see cref="RunCode.Author"/>): a task written for hosted connections runs in a container of the sandbox launcher, with the task host inside it,
/// no network, no login and only its own folders; any other task runs in a process of its own only when an administrator allowed its version. When no sandbox answers, <see cref="Missing"/> decides.
/// Design: docs/integrations.md#how-a-package-runs
/// </summary>
public sealed class AuthorCodePolicy
{
    /// <summary>What runs the sandboxed tasks: the sandbox launcher, or the host service when it started this Runner's container (the service's <c>sandbox:</c> section).</summary>
    public required ISandboxClient Launcher { get; init; }

    /// <summary>What a run of a task written for hosted connections does when no sandbox answers (<c>sandbox.missing</c>).</summary>
    public SandboxMissing Missing { get; init; } = SandboxMissing.Refuse;

    /// <summary>
    /// The administrator's allowance for a version to run unsandboxed in a channel, written into the channel's binding of the package (<c>run_without_sandbox</c> of the group's
    /// <c>bindings.yaml</c>), or null when there is none. Called with the package, the channel and the version.
    /// </summary>
    public required Func<string, string, string, BindingGrant?> Allowance { get; init; }

    /// <summary>The service the audit rows of unsandboxed runs are written under (<c>dbdatakit-runner</c>).</summary>
    public string AuditService { get; init; } = "dbdatakit-runner";

    /// <summary>The runtime of the launcher's settings file a sandboxed task runs in: an image with the .NET runtime the task host needs.</summary>
    public string Runtime { get; init; } = "dotnet";

    /// <summary>The most processes and threads a sandboxed task may have at once; lowered to the launcher's ceiling when it is over.</summary>
    public int Processes { get; init; } = 256;

    /// <summary>The CPUs a sandboxed task may use when its manifest names none; lowered to the launcher's ceiling when it is over.</summary>
    public double Cpus { get; init; } = 1;

    /// <summary>The service's name in a refusal ("This Runner has no container platform for its sandbox ...").</summary>
    public string Service { get; init; } = "Runner";

    /// <summary>The audit verb of a run of author code outside the sandbox (an allowed version, or no sandbox at <c>sandbox.missing: allow</c>).</summary>
    public const string UnsandboxedRunVerb = "runner.run.unsandboxed";

    /// <summary>The folder under the launcher's <c>shared</c> folder that holds the task host, one folder per hash of its files.</summary>
    public const string TaskHostShares = "runner/taskhost";

    /// <summary>The folder under the launcher's <c>shared</c> folder that holds package versions, one folder per hash of their files.</summary>
    public const string PackageShares = "runner/packages";

    /// <summary>The name of the socket in a sandboxed run's folder that leads to the Runner's protocol socket.</summary>
    public const string RelaySocket = "runner.sock";

    /// <summary>
    /// The refusal of a version that is not written for hosted connections and that no administrator allowed. Example: "Version 4 of 'supplier-orders' is not written for hosted connections (its task 'pull' does
    /// not declare the capability `hosted-connections`), and no administrator has allowed it to run unsandboxed. An administrator allows this version on the Runner's Packages screen."
    /// </summary>
    public static string NotAllowedMessage(string package, string channel, string version, string task) =>
        $"Version {version} of '{package}' is not written for hosted connections (its task '{task}' does not declare the capability `{TaskCapabilities.HostedConnections}`), and no administrator has allowed it to run unsandboxed in the channel '{channel}'. " +
        $"An administrator allows this version in this channel on the Runner's Packages screen (or PUT /api/v1/run-without-sandbox with the package '{package}', the channel '{channel}' and the version {version}); " +
        "the allowance is written into the channel's binding of the package with who allowed it and when, and every run of the version is labelled Unsandboxed (allowed) and audited.";

    /// <summary>The note on a run of an allowed version: who allowed it and when.</summary>
    public static string AllowedNote(BindingGrant grant) =>
        $"allowed by {grant.By} on {grant.At.UtcDateTime:yyyy-MM-dd}";

    /// <summary>The note on a run of a task written for hosted connections that ran without a sandbox, because none answered and <c>sandbox.missing</c> is <c>allow</c>.</summary>
    public static string NoSandboxNote(string why) => $"no sandbox answered and {SandboxMissingSetting.Name} is allow ({why})";
}
