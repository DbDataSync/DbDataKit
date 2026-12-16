using System.Data.Common;
using System.Text.Json;
using DbDataKit.Web.Trust;

namespace DbDataKit.State.Api;

/// <summary>
/// A service's management audit in its state database, on the shared <c>audit</c> module: one entry per change made through the management API, an operation, a command or the state endpoints (who,
/// which console, what, the outcome; never a value). The module's own columns carry what every service says in common (the person, the console it came through, the verb, the target, the outcome) and
/// the whole <see cref="AuditEntry"/> is kept as the detail, so reading it back gives exactly what was written. Every service writes through this one class: the console, the Gateway, the Runner, the
/// Workspace and the identity home.
/// <para>
/// Two kinds of entry are kept apart by their verb. <see cref="Management"/> writes <c>management.&lt;command&gt;</c> (a change on a screen, an operation's call, an outbound refusal) and
/// <see cref="Maintenance"/> writes the state endpoints' own <c>state.maintenance</c>; each reads back only its own kind.
/// </para>
/// <para>
/// A management entry that cannot be written because the state cannot be reached is kept in memory, in order, and written before the next entry that can be (or by <see cref="Flush"/>), so a short
/// outage loses nothing. At most <see cref="MaxPending"/> are kept; past that the oldest is dropped and the failure callback is told. A maintenance entry is written at once or its error is thrown,
/// because the state endpoints undo a maintenance switch whose entry cannot be written.
/// </para>
/// Design: docs/configuration.md#where-each-part-keeps-its-audit
/// </summary>
public sealed class StateAuditLog : IAuditLog
{
    /// <summary>The file earlier versions of every service wrote their management audit to, in their data folder; <see cref="ImportFile"/> reads it into the state once.</summary>
    public const string LegacyFileName = "management-audit.log";

    /// <summary>How many entries are kept in memory while the state cannot be reached.</summary>
    public const int MaxPending = 10_000;

    private const string ManagementPrefix = "management.";
    private const string MaintenancePrefix = "state.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly StateDatabase _state;
    private readonly AuditLog _audit;
    private readonly string _serviceId;
    private readonly bool _maintenance;
    private readonly Action<string, Exception?>? _failed;
    private readonly Queue<AuditEvent> _pending = new();
    private readonly Lock _gate = new();

    private StateAuditLog(StateDatabase state, string serviceId, bool maintenance, Action<string, Exception?>? failed)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceId);
        (_state, _serviceId, _maintenance, _failed) = (state, serviceId, maintenance, failed);
        _audit = new AuditLog(state, serviceId);
    }

    /// <summary>The management entries of the service <paramref name="serviceId"/>: verb <c>management.&lt;command&gt;</c>, through the console that made the token, or <c>command</c> when none did.</summary>
    /// <param name="state">The service's state database, with the <c>audit</c> module.</param>
    /// <param name="serviceId">The service's name, recorded on every entry.</param>
    /// <param name="failed">Told, with the sentence to log and the error, when an entry could not be written and is kept, or was dropped.</param>
    public static StateAuditLog Management(StateDatabase state, string serviceId, Action<string, Exception?>? failed = null) => new(state, serviceId, maintenance: false, failed);

    /// <summary>The state endpoints' entries (<c>state.maintenance</c>) of the service <paramref name="serviceId"/>, the verb kept as the command names it; written at once, or the error is thrown.</summary>
    public static StateAuditLog Maintenance(StateDatabase state, string serviceId) => new(state, serviceId, maintenance: true, failed: null);

    /// <summary>How many entries wait for the state.</summary>
    public int Pending
    {
        get { lock (_gate) return _pending.Count; }
    }

    public void Append(AuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var record = EventOf(entry);
        if (_maintenance)
        {
            // the maintenance switch is undone when its entry cannot be written, so the error goes to the caller and nothing is kept
            _state.Retry(() => _audit.Record(record));
            return;
        }
        lock (_gate)
        {
            _pending.Enqueue(record);
            if (_pending.Count > MaxPending)
            {
                _pending.Dequeue();
                _failed?.Invoke($"The management audit of {_serviceId} kept {MaxPending} entries while its state could not be reached; the oldest was dropped.", null);
            }
            WritePending();
        }
    }

    /// <summary>Writes the entries kept while the state could not be reached; true when none is left.</summary>
    public bool Flush()
    {
        lock (_gate) return WritePending();
    }

    public IReadOnlyList<AuditEntry> Read(int limit = 100)
    {
        Flush();
        var newest = new List<AuditEntry>();
        foreach (var record in _audit.Read(new AuditQuery(ServiceId: _serviceId, VerbPrefix: _maintenance ? MaintenancePrefix : ManagementPrefix, Limit: limit)))
            if (record.Entry.Detail is { } detail && JsonSerializer.Deserialize<AuditEntry>(detail, Json) is { } entry) newest.Add(entry);
        newest.Reverse();
        return newest;
    }

    /// <summary>Takes the entries of <see cref="LegacyFileName"/> in <paramref name="directory"/> into the state, once, and renames the file to <c>.imported</c>; the number read, 0 when there is no file.</summary>
    public int ImportFile(string directory)
    {
        var path = Path.Combine(directory, LegacyFileName);
        if (!File.Exists(path)) return 0;
        var count = 0;
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length == 0) continue;
            AuditEntry? entry;
            try { entry = JsonSerializer.Deserialize<AuditEntry>(line, Json); }
            catch (JsonException) { continue; }   // a line cut short when the file's writer stopped: the rest of the file is still read
            if (entry is null) continue;
            Append(entry);
            count++;
        }
        File.Move(path, path + ".imported", overwrite: true);
        return count;
    }

    // called under the gate: writes the oldest first and stops at the first that fails, so the order is kept
    private bool WritePending()
    {
        while (_pending.TryPeek(out var next))
        {
            try
            {
                _state.Retry(() => _audit.Record(next));
            }
            catch (ArgumentException)
            {
                // an entry the audit refuses would hold every later one back: it leaves the queue and its error goes to the caller
                _pending.Dequeue();
                throw;
            }
            catch (Exception ex) when (ex is DbException or TimeoutException or InvalidOperationException)
            {
                _failed?.Invoke($"The management audit of {_serviceId} could not be written to its state; {_pending.Count} entries are kept until it can be.", ex);
                return false;
            }
            _pending.Dequeue();
        }
        return true;
    }

    private AuditEvent EventOf(AuditEntry entry) => _maintenance
        ? new AuditEvent("person", entry.UserId, Verb(entry.Command), Word(entry.Outcome),
            ViaKind: entry.ConsoleId == "session" ? "console" : "api", ViaId: entry.ConsoleId, TargetKind: entry.Target is null ? null : "state", TargetId: entry.Target,
            Detail: JsonSerializer.Serialize(entry, Json))
        : new AuditEvent(BySystem(entry) ? "system" : "person", ActorOf(entry), ManagementPrefix + Word(entry.Command), Word(entry.Outcome),
            ViaKind: ViaOf(entry), ViaId: entry.ConsoleId.Length == 0 ? null : entry.ConsoleId,
            TargetKind: entry.Target is null ? null : "management", TargetId: entry.Target,
            Detail: JsonSerializer.Serialize(entry, Json));

    /// <summary>The console id an entry the server makes on its own carries (an outbound refusal of its own code).</summary>
    public const string ServerItself = "server";

    // what an entry came through: a console's token, the server's own code, or a command on the machine (no console)
    private static string ViaOf(AuditEntry entry) => entry.ConsoleId.Length == 0 ? "command" : entry.ConsoleId == ServerItself ? "server" : "console";

    // an entry of the server's own code, or one no person is known for, is the system's
    private static bool BySystem(AuditEntry entry) => entry.ConsoleId == ServerItself || string.IsNullOrWhiteSpace(entry.UserId);

    private string ActorOf(AuditEntry entry) => string.IsNullOrWhiteSpace(entry.UserId) ? _serviceId : entry.UserId;

    // the audit's verb is noun.verb in lower case; a command that is not is made one
    private static string Verb(string command) => string.Join('.', command.Split('.').Select(Word));

    /// <summary>A command or outcome as the audit's lower-case word: anything that is not a letter or digit becomes an underscore.</summary>
    private static string Word(string text)
    {
        var word = new string([.. text.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_')]).Trim('_');
        return word.Length == 0 || !char.IsAsciiLetter(word[0]) ? "x" + word : word;
    }
}
