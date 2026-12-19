namespace DbDataKit.State;

/// <summary>
/// A default a binding may loosen on purpose, recorded as a field of the binding in the configuration (who, when, a note): its name, what it is today and
/// what changes. There are two: production's connection used by a non-production release channel, and a version of author code allowed to run outside
/// the sandbox in a channel. Each is kept by the server that holds the binding, which enforces it from its own copy.
/// Design: docs/channel-bindings.md#productions-connection-in-a-non-production-release-channel-ix17
/// </summary>
public sealed record PostureSetting(string Name, string Default, string Effect)
{
    /// <summary>The target kind of the audit entries that record a confirmation given or taken back.</summary>
    public const string AuditTargetKind = "posture_setting";

    /// <summary>A non-production release channel of a slot that sends or writes (a delivery channel, a runner slot) uses a connection that production uses. The scope of a confirmation is <c>bindings/&lt;section&gt;/&lt;slot&gt;/&lt;release channel&gt;</c>.</summary>
    public static readonly PostureSetting ProductionBindingOnNonProduction = new("production_binding_on_non_production", "a non-production release channel uses a connection of its own (a sandbox) or has none",
        "The release channel uses a connection that production uses: a message or a write sent from it reaches production's far side (its Slack, its mail server, its system), so a test or a preview can notify or change what production notifies or changes.");

    /// <summary>
    /// A version of author code that is not written for hosted connections runs in a process of its own, outside the sandbox. The scope is one version in one channel, <c>&lt;package&gt;@&lt;version&gt;:&lt;channel&gt;</c>:
    /// a new version is refused until an administrator allows that version too.
    /// </summary>
    public static readonly PostureSetting Unsandboxed = new("unsandboxed", "author code runs in the sandbox and reaches outside systems only through hosted connections",
        "This version runs in a process of its own outside the sandbox: it opens its own connections with the bound logins in its process, and it can reach the network and every file the Runner's account can. Its runs are labelled Unsandboxed (allowed) and audited.");

    /// <summary>Both settings.</summary>
    public static IReadOnlyList<PostureSetting> All { get; } = [ProductionBindingOnNonProduction, Unsandboxed];

    public static PostureSetting? Find(string name) => All.FirstOrDefault(s => s.Name == name);

    public override string ToString() => Name;
}
