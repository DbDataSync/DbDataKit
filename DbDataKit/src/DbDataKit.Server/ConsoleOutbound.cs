using DbDataKit.Config.Git;
using DbDataKit.Outbound;
using DbDataKit.Operations;
using DbDataKit.State;
using DbDataKit.Web;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>
/// The console's outbound list: <c>outbound.yml</c> (format <c>console-outbound/1</c>) of its configuration repository, kept in git beside the other services' lists in
/// <c>servers/</c>. The console registers one <see cref="OutboundGate"/> over it for the connections of its own process: its calls to the servers it manages, its calls to the
/// identity home people sign in through, the model providers its agents call, the delivery channels' mail servers and webhooks, and the telemetry export. A destination that
/// is not listed is refused before anything connects, and the refusal is written to the console's audit (<c>outbound.refused</c>). Every server the console manages is on the
/// list without being listed (<see cref="OutboundReasons.ManagedServer"/>), and so is the identity home's address.
/// <code>
/// schema: console-outbound/1
/// outbound:
///   - https://api.openai.com
///   - tcp://smtp.example.com:587
/// </code>
/// Design: DbDataKit/README.md#where-the-console-connects
/// </summary>
public static class ConsoleOutbound
{
    /// <summary>The service a refusal names, and the host's name for the console's container.</summary>
    public const string Service = "console";

    /// <summary>The file's path in the configuration repository.</summary>
    public static string FileName => OutboundListFile.Console.FileName;

    /// <summary>Where an administrator edits the list, for a refusal of an <c>outbound:</c> line left in <c>settings.yaml</c>.</summary>
    public const string WhereEdited = "in outbound.yml of the console's configuration repository (the Outbound list card of the console's Trust policy page, or the console's operation `outbound set`)";

    /// <summary>A call to a server the console manages.</summary>
    public const string ServerCallOperation = "server.call";

    /// <summary>A call to the identity home people sign in through.</summary>
    public const string IdentityHomeOperation = "identity.home";

    /// <summary>A call to a model provider.</summary>
    public const string ModelOperation = "model.call";

    /// <summary>A message sent through a delivery channel's mail server or webhook.</summary>
    public const string DeliveryOperation = DbDataKit.Delivery.DeliveryService.OutboundOperation;

    /// <summary>The addition of the identity home's address.</summary>
    public const string IdentityHomeReason = "the identity home people sign in through";

    /// <summary>
    /// The console's gate over <c>outbound.yml</c> of <paramref name="directory"/>, read once now. A change is committed to the repository by <paramref name="record"/> (the file's
    /// path, the message, the author). Refusals go to <see cref="ConsoleOutboundParts.Audit"/>'s target, set once the console's audit exists. A file that does not read fails with
    /// <see cref="GroupConfigException"/> or <see cref="OutboundSettingsException"/> naming the file, the line and the entry.
    /// </summary>
    public static ConsoleOutboundParts Create(string directory, Action<string, string, GitAuthor> record, Microsoft.Extensions.Logging.ILogger? logger = null)
    {
        var store = new GroupOutboundList(new GroupConfigFile(directory, FileName, OutboundListFile.Console.Format, OutboundListFile.Keys, record, OutboundListFile.Console.Check));
        var text = store.Text();
        var audit = new OutboundAuditLater();
        var gate = new OutboundGate(GroupOutboundList.Read(text), Service, audit, logger);
        var refresh = new GroupOutboundRefresh(store, gate, OutboundSettings.DefaultRefresh, log: logger);
        refresh.Saw(text);
        return new ConsoleOutboundParts(gate, store, refresh, audit);
    }

    /// <summary>Puts every server <paramref name="instances"/> lists, at the address of each instance of its group, on the gate as a server the console manages, in place of the ones it had (a forgotten server leaves the list).</summary>
    public static void KeepManaged(OutboundGate gate, IEnumerable<RegisteredInstance> instances) =>
        gate.Reset(OutboundReasons.ManagedServer, instances.SelectMany(i => i.Addresses).Select(OutboundDestination.FromUri).OfType<OutboundDestination>());

}

/// <summary>The console's gate, the stored list it reads, the refresh that applies a change made by hand or by an undo, and where its refusals are audited.</summary>
public sealed record ConsoleOutboundParts(OutboundGate Gate, GroupOutboundList Store, GroupOutboundRefresh Refresh, OutboundAuditLater Audit);

/// <summary>
/// The console's outbound list as operations, for the Outbound list card of the Trust policy page and for agents: <c>outbound show|check|set</c>. A change is committed to the
/// repository in the name of the person the call runs for. The console has no connections of its own to check against the list, so nothing is cut off.
/// </summary>
/// <param name="parts">The console's gate and list; null only to describe the operations with no console running.</param>
public sealed class ConsoleOutboundOperations(ConsoleOutboundParts? parts)
{
    private readonly OutboundOperations _operations = new(parts?.Gate!, new OutboundOperationsOptions
    {
        Server = "the console",
        Save = (caller, entries) =>
        {
            var saved = parts!.Store.Save(entries, (ConsoleConfigRepository.Current ?? new ConfigActor(caller.Person, caller.Person)).Author);
            parts.Refresh.Saw(parts.Store.Text());
            return saved;
        },
    });

    public Operation<OutboundShowInput, OutboundShown> Show => _operations.Show;

    public Operation<OutboundCheckInput, OutboundCutOff> Check => _operations.Check;

    public Operation<OutboundSetInput, OutboundShown> Set => _operations.Set;

    public IReadOnlyList<Operation> All => _operations.All;
}
