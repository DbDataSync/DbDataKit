using System.Data.Common;
using System.Text.Json;

namespace DbDataKit.State;

/// <summary>
/// One default of the runner that an administrator may loosen (plan 28 section 5): its name as stored in <c>posture_choice</c>, what it is today, what changes and why it matters. The suite does not
/// block these choices; it makes each one explicit and records who made it.
/// </summary>
public sealed record PostureSetting(string Name, string Default, string Effect)
{
    /// <summary>Run a task inside the runner's own process instead of a process of its own.</summary>
    public static readonly PostureSetting RunInProcess = new("run_in_process", "a task runs in its own process",
        "The task runs inside the runner's own process: a crash, a memory leak or malicious code in it takes the runner and every other task down with it, and the process limits do not apply to it.");

    /// <summary>Time and memory limits larger than the runner's defaults.</summary>
    public static readonly PostureSetting LongerLimits = new("longer_limits", "a task runs within the runner's default time and memory limits",
        "The package may ask for more time and memory than the runner's defaults: one task can hold the machine's memory or a worker for hours, and other tasks on the runner may starve.");

    /// <summary>A more privileged account than the runner's low-privilege service account.</summary>
    public static readonly PostureSetting PrivilegedAccount = new("privileged_account", "a task runs under the runner's low-privilege service account",
        "The task runs under an account with more rights than the runner's service account: whatever that account can read or change on the machine and the network, the package's code can too.");

    /// <summary>Recompile a package's source on the instance that runs it.</summary>
    public static readonly PostureSetting RecompileOnInstance = new("recompile_on_instance", "a package runs from the build artifact that was prepared and checked once",
        "The instance compiles the package's source itself instead of running the checked artifact: the compiler and its package sources run on the runner, and what is built there is not what was reviewed.");

    /// <summary>A separate account per package.</summary>
    public static readonly PostureSetting PerPackageAccount = new("per_package_account", "every task runs under the one account of the runner",
        "Each package runs under its own configured account: it isolates packages from each other, but the runner must be able to switch to those accounts (and hold their credentials), which widens what the runner itself can do.");

    /// <summary>A non-production release channel of a slot that sends or writes (a delivery channel, plan 27a IX17) uses a connection that production uses. The scope of a choice is <c>bindings/&lt;section&gt;/&lt;slot&gt;/&lt;release channel&gt;</c>.</summary>
    public static readonly PostureSetting ProductionBindingOnNonProduction = new("production_binding_on_non_production", "a non-production release channel uses a connection of its own (a sandbox) or has none",
        "The release channel uses a connection that production uses: a message or a write sent from it reaches production's far side (its Slack, its mail server, its system), so a test or a preview can notify or change what production notifies or changes.");

    /// <summary>
    /// A version of author code that is not written for hosted connections runs in a process of its own, outside the sandbox. The scope of a choice is one version, <c>&lt;package&gt;@&lt;version&gt;</c>
    /// (<see cref="VersionScope"/>): a new version is refused until an administrator allows that version too.
    /// </summary>
    public static readonly PostureSetting Unsandboxed = new("unsandboxed", "author code runs in the sandbox and reaches outside systems only through hosted connections",
        "This version runs in a process of its own outside the sandbox: it opens its own connections with the bound logins in its process, and it can reach the network and every file the Runner's account can. Its runs are labelled Unsandboxed (allowed) and audited.");

    /// <summary>Every setting that can be loosened.</summary>
    public static IReadOnlyList<PostureSetting> All { get; } =
        [RunInProcess, LongerLimits, PrivilegedAccount, RecompileOnInstance, PerPackageAccount, ProductionBindingOnNonProduction, Unsandboxed];

    /// <summary>The scope of a choice of <see cref="Unsandboxed"/>: one version of one package, <c>orders@4</c>.</summary>
    public static string VersionScope(string package, string version) => package + "@" + version;

    public static PostureSetting? Find(string name) => All.FirstOrDefault(s => s.Name == name);

    public override string ToString() => Name;
}

/// <summary>A loosened default was used without an administrator's recorded choice (or a choice was made without confirmation).</summary>
public sealed class PostureRefusedException(PostureSetting setting, string package, string message) : InvalidOperationException(message)
{
    public PostureSetting Setting { get; } = setting;
    public string Package { get; } = package;
}

/// <summary>
/// Plan 28 section 5 over <see cref="PostureChoices"/>: a default never needs a choice; loosening one is refused until an administrator has confirmed it, and every choice and revoke is audited
/// (<c>runner.posture.choose</c>, <c>runner.posture.revoke</c>; the target is the setting). The audit entry is written in the same transaction as the choice when the <c>runner</c> and <c>audit</c>
/// modules are in one store, and immediately after when they are not (a SQLite file of their own).
/// </summary>
public sealed class PostureGuard(StateDatabase database, string serviceId, string module = RunnerModule.Name)
{
    public const string ChooseVerb = "runner.posture.choose";
    public const string RevokeVerb = "runner.posture.revoke";
    public const string SettingKind = "posture_setting";

    private readonly AuditLog _audit = new(database, serviceId);

    /// <summary>The recorded choices.</summary>
    public PostureChoices Choices { get; } = new(database, module);

    /// <summary>True when a choice applies to the package (its own or the install-wide one).</summary>
    public bool IsAllowed(PostureSetting setting, string package) => Choices.IsChosen(package, setting.Name);

    /// <summary>Returns when the package may use the loosened <paramref name="setting"/>; otherwise says what it would change and how an administrator confirms it.</summary>
    public void Require(PostureSetting setting, string package)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentException.ThrowIfNullOrWhiteSpace(package);
        if (Choices.IsChosen(package, setting.Name)) return;
        throw new PostureRefusedException(setting, package,
            $"Package '{package}' asks for '{setting.Name}', which loosens a default (today: {setting.Default}). {setting.Effect} " +
            $"An administrator confirms it by choosing '{setting.Name}' for this package, or for all packages ('{RunnerModule.AllPackages}'), in the console's runner settings, confirming the effect above; " +
            "the choice is recorded in the audit with who chose it and when.");
    }

    /// <summary>
    /// Records the choice and audits it. Refused (<see cref="PostureRefusedException"/>) unless <paramref name="confirmed"/> is true: the caller shows the setting's effect and asks.
    /// <paramref name="package"/> is a package name or <see cref="RunnerModule.AllPackages"/>.
    /// </summary>
    public PostureChoice Choose(PostureSetting setting, string package, string actor, string? note, bool confirmed)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentException.ThrowIfNullOrWhiteSpace(package);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        if (!confirmed)
            throw new PostureRefusedException(setting, package,
                $"'{setting.Name}' for '{package}' was not confirmed, so nothing changed. {setting.Effect} Choose it again with the confirmation set to say that you accept this.");
        Write(setting, package, actor, ChooseVerb, note, (connection, tx) =>
        {
            Choices.Record(connection, tx, package, setting.Name, actor, note);
            return true;
        });
        return Choices.List(package).First(c => c.Setting == setting.Name);
    }

    /// <summary>Takes a choice back so the default applies again; false when there was none. Audited when something was revoked.</summary>
    public bool Revoke(PostureSetting setting, string package, string actor, string? note = null)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentException.ThrowIfNullOrWhiteSpace(package);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        return Write(setting, package, actor, RevokeVerb, note, (connection, tx) => Choices.Revoke(connection, tx, package, setting.Name));
    }

    private bool SameStore() =>
        database.Layout is not { } layout || string.Equals(layout.Namespace(module).File, layout.Namespace(AuditModule.Name).File, StringComparison.Ordinal);

    /// <summary>Runs the change and audits it when it changed something; returns what the change returned.</summary>
    private bool Write(PostureSetting setting, string package, string actor, string verb, string? note, Func<DbConnection, DbTransaction?, bool> change)
    {
        var entry = new AuditEvent("person", actor, verb, TargetKind: SettingKind, TargetId: setting.Name,
            Detail: JsonSerializer.Serialize(new { package, setting = setting.Name, note }));
        if (SameStore())
        {
            return database.Retry(() =>
            {
                using var connection = database.OpenConnection();
                using var transaction = database.BeginTransaction(connection, module);
                var changed = change(connection, transaction);
                if (changed) AuditLog.Record(database, connection, transaction, serviceId, entry);
                transaction.Commit();
                return changed;
            });
        }

        var done = database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            return change(connection, null);
        });
        if (done) _audit.Record(entry);
        return done;
    }
}
