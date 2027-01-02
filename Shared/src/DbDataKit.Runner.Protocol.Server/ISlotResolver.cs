using DbDataKit.Jobs;

namespace DbDataKit.Runner.Protocol.Server;

/// <summary>A connection slot has no binding in the channel, or a binding the runner cannot turn into a login. The message names the slot and the channel.</summary>
public class SlotResolutionException(string message, Exception? inner = null) : InvalidOperationException(message, inner)
{
    /// <summary>True when the fault is the connection the slot is bound to (the runner does not have it or cannot read it), not the connection's login.</summary>
    public bool AboutConnection { get; init; }
}

/// <summary>
/// How the runner turns a connection slot into a login (plan 28c section 6, E02). The host that owns the bindings and the secret store implements it; the protocol host only asks. Three questions: which connection does
/// each slot of a task name in its channel (<see cref="Handles"/>, answered when a task starts, so an unbound slot stops the run before a process is made), what environment does the task get for the slots that ask for injection
/// (<see cref="EnvironmentAsync(IReadOnlyDictionary{string, string}, IReadOnlyList{ConnectionSlot}, IReadOnlyCollection{string}, CancellationToken)"/>), and what does a task get when it asks for a slot (<see cref="ResolveAsync"/>).
/// </summary>
public interface ISlotResolver
{
    /// <summary>Slot to the name of the connection the channel binds it to, for the slots the task declares. Throws <see cref="SlotResolutionException"/> naming the slot and the channel when one is not bound.</summary>
    IReadOnlyDictionary<string, string> Handles(TaskRef task, IReadOnlyList<ConnectionSlot> slots);

    /// <summary>The variables to put in the task's environment for the slots that declare an injection form (<see cref="ConnectionSlot.Env"/>); empty when none does. The values are secrets: the caller registers them with the redactor.</summary>
    Task<IReadOnlyDictionary<string, string>> EnvironmentAsync(IReadOnlyDictionary<string, string> handles, IReadOnlyList<ConnectionSlot> slots, CancellationToken ct);

    /// <summary>
    /// The read slots of a task that its channel leaves unbound and that use the binding of the production channel the channel reads from: slot to that production channel. A run gives each of them its read login only, never
    /// a write or run login, because a read slot is read access and the connection is production's. Empty when there are none (and for a resolver that has no channels).
    /// </summary>
    IReadOnlyDictionary<string, string> ReadLoginOnly(TaskRef task, IReadOnlyList<ConnectionSlot> slots) => new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// <see cref="EnvironmentAsync(IReadOnlyDictionary{string, string}, IReadOnlyList{ConnectionSlot}, CancellationToken)"/> with the slots of <paramref name="readLoginOnly"/> given their read login only (<see cref="ReadLoginOnly"/>).
    /// A resolver that cannot hold a slot to its read login refuses the run rather than give it more.
    /// </summary>
    Task<IReadOnlyDictionary<string, string>> EnvironmentAsync(IReadOnlyDictionary<string, string> handles, IReadOnlyList<ConnectionSlot> slots, IReadOnlyCollection<string> readLoginOnly, CancellationToken ct) =>
        readLoginOnly.Count == 0 || !slots.Any(s => s.Env is not null && readLoginOnly.Contains(s.Name)) ? EnvironmentAsync(handles, slots, ct)
            : throw new SlotResolutionException($"The slots {string.Join(", ", readLoginOnly.Select(s => $"'{s}'"))} are to get their read login only, and this runner's resolver cannot limit a login put in the environment.");

    /// <summary>
    /// The name of the connection the channel of <paramref name="task"/> binds <paramref name="slot"/> of the task's package to, or null when it binds none: a name only, never an address or a login, for a run that
    /// compares its own binding with another package's (<c>SlotBinding</c>). A binding the run could not be given (a production connection not confirmed for the channel) is still the binding, and is answered.
    /// </summary>
    string? BindingOf(TaskRef task, string slot)
    {
        try { return Handles(task, [new ConnectionSlot(slot, "database")]).GetValueOrDefault(slot); }
        catch (SlotResolutionException)
        {
            // recovery: the slot has no binding the run could be given in the channel, which the caller is told as no binding
            return null;
        }
    }

    /// <summary>The connection and login for one slot of a started run; <paramref name="role"/> is <c>default</c>, <c>read</c> or <c>write</c>.</summary>
    Task<ConnectionGrant> ResolveAsync(string slot, string connection, string role, CancellationToken ct);

    /// <summary>
    /// The domain ticket a task's process signs in with, when its connections name a Kerberos account (a ticket cache, never a keytab), or null when none does.
    /// Connections that name two accounts are refused with <see cref="SlotResolutionException"/>, naming both: a process signs in as one account.
    /// </summary>
    Task<IRunCredential?> CredentialAsync(TaskRef task, IReadOnlyDictionary<string, string> handles, CancellationToken ct) => Task.FromResult<IRunCredential?>(null);
}

/// <summary>What a task's process is started with to sign in to a domain: its variables, renewed while it runs, removed when the run ends.</summary>
public interface IRunCredential : IDisposable
{
    /// <summary>The variables the process gets (the ticket cache and krb5.conf).</summary>
    IReadOnlyDictionary<string, string> Environment { get; }

    /// <summary>How often <see cref="RefreshAsync"/> is called while the process runs.</summary>
    TimeSpan RefreshEvery { get; }

    /// <summary>Puts a new ticket in the place of the old one.</summary>
    Task RefreshAsync(CancellationToken ct);
}
