namespace DbDataKit.Sandbox;

/// <summary>What a service does with author code when no container platform runs its sandbox: the setting <c>sandbox.missing</c>.</summary>
public enum SandboxMissing
{
    /// <summary>The run fails, and its message names the setting.</summary>
    Refuse,

    /// <summary>The work runs as code ran before the sandbox, labelled Unsandboxed (allowed), and each run is audited.</summary>
    Allow,
}

/// <summary>How a run of author code ran, as the console and the audit show it.</summary>
public enum SandboxRunLabel
{
    /// <summary>In a container the sandbox launcher started.</summary>
    Sandboxed,

    /// <summary>Without a sandbox, because the machine has no container platform and <c>sandbox.missing</c> is <c>allow</c>.</summary>
    UnsandboxedAllowed,
}

/// <summary>Reads the setting <c>sandbox.missing</c> and decides what a run does when the sandbox is unavailable.</summary>
public static class SandboxMissingSetting
{
    /// <summary>The setting's name in a service's settings file.</summary>
    public const string Name = "sandbox.missing";

    /// <summary>
    /// The setting's value: <c>refuse</c> or <c>allow</c>; <c>null</c> when <paramref name="value"/> is null (the file has no such line). Any
    /// other value fails, naming the file, the setting and the values it takes.
    /// </summary>
    public static SandboxMissing? Parse(string? value, string file) => value switch
    {
        null => null,
        "refuse" => SandboxMissing.Refuse,
        "allow" => SandboxMissing.Allow,
        _ => throw new FormatException($"{file}: '{Name}: {value}' is not a value of the setting; it takes 'refuse' or 'allow'."),
    };

    /// <summary>
    /// The message of a run refused because the sandbox is unavailable, naming the service, why and the setting. Example: "This Runner has no
    /// container platform for its sandbox (neither Docker nor Podman answers). To run author code without a sandbox, set `sandbox.missing: allow`."
    /// </summary>
    public static string RefusalMessage(string service, string? detail = null) =>
        $"This {service} has no container platform for its sandbox (neither Docker nor Podman answers). To run author code without a sandbox, set `{Name}: allow`."
        + (detail is null ? "" : " " + detail);

    /// <summary>
    /// What a service does with a launcher's result: a result whose sandbox was unavailable is refused at <see cref="SandboxMissing.Refuse"/>
    /// (the returned message names the setting) and runs unsandboxed at <see cref="SandboxMissing.Allow"/>; every other result was sandboxed.
    /// </summary>
    public static (SandboxRunLabel? Label, string? Refusal) Decide(SandboxResult result, SandboxMissing setting, string service) =>
        result.Unavailable is null ? (SandboxRunLabel.Sandboxed, null)
        : setting == SandboxMissing.Allow ? (SandboxRunLabel.UnsandboxedAllowed, null)
        : (null, RefusalMessage(service, result.Unavailable));
}
