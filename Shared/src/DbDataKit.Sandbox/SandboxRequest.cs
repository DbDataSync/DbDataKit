using System.Text.Json;
using System.Text.Json.Serialization;

namespace DbDataKit.Sandbox;

/// <summary>
/// One run a service asks the sandbox launcher for: the run's name, a runtime from the launcher's list, the command, folders under the launcher's
/// <c>shared</c> folder the run may read, the variables to set, and the limits. Nothing else can be asked: the launcher fills in every other option
/// of the container itself, and a request that names another field is refused.
/// </summary>
/// <param name="Run">The run's name, which is also its folder under <c>runs</c>: 1 to 64 lower-case letters, digits and hyphens.</param>
/// <param name="Runtime">A runtime from the launcher's list; the launcher maps it to an image, so a request never names an image.</param>
/// <param name="Command">The program and its arguments, run in the image with <c>/work</c> as the working folder.</param>
/// <param name="ReadOnly">Folders relative to the launcher's <c>shared</c> folder, each bound read-only at <c>/input/&lt;path&gt;</c>.</param>
/// <param name="Variables">The environment of the run, which is otherwise empty apart from what the image sets.</param>
/// <param name="MemoryMb">Memory, in megabytes, swap included.</param>
/// <param name="Cpus">CPUs, a fraction allowed.</param>
/// <param name="Processes">The most processes and threads the run may have at once.</param>
/// <param name="TimeoutSeconds">Wall time; the run is killed and removed when it passes.</param>
public sealed record SandboxRequest(
    string Run,
    string Runtime,
    IReadOnlyList<string> Command,
    IReadOnlyList<string>? ReadOnly,
    IReadOnlyDictionary<string, string>? Variables,
    int MemoryMb,
    double Cpus,
    int Processes,
    int TimeoutSeconds)
{
    /// <summary>
    /// On Windows, the name of a Unix socket the caller listens on in the run's folder: the launcher carries the run's connections to it through a
    /// relay, since a socket in a folder shared into a wslc container does not reach Windows. The run connects to it at
    /// <see cref="SandboxRelay.InsidePath"/>. A launcher on Linux refuses the field: there the run reaches the socket at <c>/work/&lt;name&gt;</c>.
    /// </summary>
    public string? Relay { get; init; }

    /// <summary>The fields a request may hold, by their names in JSON. Every other field is refused by name.</summary>
    public static IReadOnlyList<string> Fields { get; } =
        ["run", "runtime", "command", "readOnly", "variables", "memoryMb", "cpus", "processes", "timeoutSeconds", "relay"];

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The request as the launcher reads it.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Json);
}

/// <summary>
/// What the launcher answers. At most one of <see cref="Refused"/> (the request failed a check, and the container platform was not called),
/// <see cref="Unavailable"/> (no container platform answered) and <see cref="Failure"/> (the platform failed the run) is set; when none is, the
/// run ended with <see cref="ExitCode"/>, or was killed at its time limit (<see cref="TimedOut"/>).
/// </summary>
public sealed record SandboxResult(int ExitCode, string Stdout, string Stderr, bool TimedOut)
{
    /// <summary>Why the request was refused, naming the field or the folder.</summary>
    public string? Refused { get; init; }

    /// <summary>Why no container platform could run it: the launcher, Docker or Podman did not answer.</summary>
    public string? Unavailable { get; init; }

    /// <summary>The container platform's error, when it answered but could not run the container.</summary>
    public string? Failure { get; init; }

    /// <summary>True when the output was longer than the launcher keeps and was cut.</summary>
    public bool OutputTruncated { get; init; }

    internal static SandboxResult Refuse(string why) => new(-1, "", "", false) { Refused = why };

    internal static SandboxResult NoPlatform(string why) => new(-1, "", "", false) { Unavailable = why };

    internal static SandboxResult Failed(string why) => new(-1, "", "", false) { Failure = why };
}

/// <summary>
/// The ceilings of a request, as the launcher answers <c>{"limits":true}</c>: a request whose limit is over one of them is refused naming the
/// field. <see cref="Processes"/> is what a request may ask for, the allowance for gVisor's own processes already taken off. <see cref="Machine"/> is
/// the machine the answering program runs on, for a caller's messages; a caller in a container cannot learn it otherwise.
/// </summary>
public sealed record SandboxLimits(int MemoryMb, double Cpus, int Processes, int TimeoutSeconds, string? Machine = null)
{
    internal static SandboxLimits Of(SandboxLauncherSettings settings) => new(settings.MaxMemoryMb, settings.MaxCpus,
        settings.MaxProcesses - (settings.ContainerRuntime == "runsc" ? settings.GvisorProcessAllowance : 0), settings.MaxTimeoutSeconds, Environment.MachineName);
}

/// <summary>
/// Where a run on wslc finds the relay that carries its connections to the caller (<see cref="SandboxRequest.Relay"/>), and where the relay program is
/// inside the container. The relay listens in the container's own <c>/tmp</c>, since a socket made in <c>/work</c>, a folder shared from Windows,
/// does not work.
/// Design: docs/sandbox.md#the-runs-one-channel-on-windows
/// </summary>
public static class SandboxRelay
{
    /// <summary>The folder in the container the relay listens in.</summary>
    public const string InsideFolder = "/tmp/dbdatakit-relay";

    /// <summary>The folder in the container the launcher shares its relay program into, read-only.</summary>
    public const string ProgramInside = "/sandbox/relay";

    /// <summary>The relay program's file, run by the image's <c>dotnet</c>.</summary>
    public const string ProgramFile = "dbdatakit-sandbox-relay.dll";

    /// <summary>The path in the container a run connects to for the relay named <paramref name="name"/>.</summary>
    public static string InsidePath(string name) => InsideFolder + "/" + name;
}
