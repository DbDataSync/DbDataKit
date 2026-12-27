using DbDataKit.Config.Yaml;
using DbDataKit.Connections;
using DbDataKit.Connections.Bindings;
using DbDataKit.Dialect;
using DbDataKit.Knowledge;
using System.Text.Json;
using DbDataKit.State;

namespace DbDataKit.Server;

/// <summary>The connections of the console as the bindings' checker finds them: the files of <see cref="ConsoleConnections"/> that read.</summary>
public sealed class ConsoleBindingTargets(ConsoleConnections connections) : IBindingTargets
{
    public BindingTarget? Find(string connection) => connections.Find(connection) is { } d ? BindingTarget.From(d) : null;

    public IEnumerable<BindingTarget> All => connections.Read().Where(r => r.Result.Definition is not null).Select(r => BindingTarget.From(r.Result.Definition!));
}

/// <summary>A binding that needs the administrator's confirmed choice (plan 27a IX17): a non-production release channel of a slot that sends or writes uses a connection that production uses.</summary>
public sealed record UnconfirmedBinding(string Scope, string Section, string Slot, string Release, string Connection, string Effect);

/// <summary>What a save did: whether the file was written, what the reader and checker said, and the choices that must be confirmed first.</summary>
public sealed record BindingsSaveOutcome(bool Saved, IReadOnlyList<DiagnosticView> Diagnostics, IReadOnlyList<UnconfirmedBinding> NeedsConfirmation);

/// <summary>
/// The bindings of the console (plan 27a IX23, <c>docs/channel-bindings.md</c>): <c>bindings.yml</c> in the console's directory, which connection each model slot and each delivery channel uses in each release channel, read by the one strict reader
/// (<see cref="BindingsLoader"/>) and written by the one writer. <see cref="ConsoleModels"/> and <see cref="ConsoleDelivery"/> read their slots from here and no place else; the screens edit through <see cref="SetSlot"/>, <see cref="RemoveSlot"/> and <see cref="Save"/>.
/// <b>A production connection in a non-production release channel of a slot that sends or writes (a delivery channel) is an explicit, confirmed, recorded choice</b> (the posture setting <see cref="PostureSetting.ProductionBindingOnNonProduction"/>, scoped to the slot and release channel):
/// a save that would make one is refused until it is confirmed, and the confirmation is written into the release channel's entry in the file (<c>production_confirmed</c>: who, when, a note) and audited.
/// The runner's own package slots are not here; the screens read them from the runner.
/// Design: docs/channel-bindings.md#productions-connection-in-a-non-production-release-channel-ix17
/// </summary>
public sealed class ConsoleBindings : DbDataKit.Delivery.IProductionBindingChoices
{
    private readonly string _directory;
    private readonly ConsoleConnections _connections;
    private readonly object _lock = new();
    private string _stamp = "\0";
    private (string Yaml, BindingsResult Result) _read = ("", new BindingsResult(BindingSet.Empty, []));

    private readonly AuditLog _audit;
    private readonly TimeProvider _clock;

    /// <summary>The git repository each change of <c>bindings.yml</c> is committed to, naming who made it; none in a test that keeps no history.</summary>
    public ConsoleConfigRepository? Config { get; init; }

    /// <summary>The install's channels list, which says which release channels are production; the default list in a test that gives none.</summary>
    public ConsoleChannels? Channels { get; init; }

    /// <summary>The install's channels list as it is now.</summary>
    public ReleaseChannelList ReleaseChannels => Channels?.Current ?? ReleaseChannelList.Default;

    public ConsoleBindings(ConsoleSettings settings, ConsoleConnections connections, AuditLog audit, TimeProvider? clock = null)
    {
        _directory = settings.Volume;
        _connections = connections;
        _audit = audit;
        _clock = clock ?? TimeProvider.System;
        Targets = new ConsoleBindingTargets(connections);
    }

    public string File => Path.Combine(_directory, BindingsLoader.FileName);

    /// <summary>The place of the earlier model slots (<c>model-slots/1</c>), refused when it is still there.</summary>
    public string EarlierModelSlotsFile => Path.Combine(_directory, "models", "_slots.yml");

    public IBindingTargets Targets { get; }

    /// <summary>Raised after the file was written: the slots' readers use the new bindings with the next call.</summary>
    public event Action? Changed;

    /// <summary>The words about files of an earlier form still lying around (they are not read), or null.</summary>
    public string? Earlier => System.IO.File.Exists(EarlierModelSlotsFile)
        ? $"{EarlierModelSlotsFile} is the earlier form of the model slots (`model-slots: 1`) and is not read any more. Move each slot into {BindingsLoader.FileName} under `models:` (`provider:` is `connection:`), then delete that file."
        : null;

    /// <summary>A change to the file or to a connection is seen by the next read; the stamp says when to read again.</summary>
    public string Stamp() => System.IO.File.Exists(File) ? $"{System.IO.File.GetLastWriteTimeUtc(File).Ticks}:{new FileInfo(File).Length}" : "";

    public (string Yaml, BindingsResult Result) Read()
    {
        lock (_lock)
        {
            var stamp = Stamp();
            if (stamp == _stamp) return _read;
            var yaml = System.IO.File.Exists(File) ? System.IO.File.ReadAllText(File) : "";
            _read = (yaml, BindingsLoader.Load(yaml, BindingsLoader.FileName, ReleaseChannels));
            _stamp = stamp;
            return _read;
        }
    }

    /// <summary>The bindings as the file says them; nothing is bound when the file does not read (the screen shows why).</summary>
    public BindingSet Current => Read().Result.Bindings ?? BindingSet.Empty;

    /// <summary>Every problem of the file as it is: the reader's, and what names a connection that is not there or does not fit.</summary>
    public IReadOnlyList<DiagnosticView> Diagnostics()
    {
        var (_, result) = Read();
        var list = result.Diagnostics.Select(DiagnosticView.Of).ToList();
        if (result.Bindings is { } set) list.AddRange(BindingsLoader.Check(set, Targets, BindingsLoader.FileName).Select(DiagnosticView.Of));
        return list;
    }

    public (BindingsResult Result, IReadOnlyList<DiagnosticView> Diagnostics) Check(string yaml)
    {
        var result = BindingsLoader.Load(yaml, BindingsLoader.FileName, ReleaseChannels);
        var diagnostics = result.Diagnostics.Select(DiagnosticView.Of).ToList();
        if (result.Bindings is { } set) diagnostics.AddRange(BindingsLoader.Check(set, Targets, BindingsLoader.FileName).Select(DiagnosticView.Of));
        return (result, diagnostics);
    }

    /// <summary>The kind of slot a section and name make: <c>delivery</c> channels, <c>models</c> by the slot's name.</summary>
    public static SlotKind? KindOf(string section, string name) => section switch
    {
        "delivery" => SlotKind.Delivery,
        "models" => BindingsLoader.ModelKindOf(name),
        _ => null,
    };

    public static string SectionOf(SlotKind kind) => kind == SlotKind.Delivery ? "delivery" : "models";

    /// <summary>A slot that sends or writes: a production connection in another release channel is a recorded choice. A model slot only reads (a prompt goes out, nothing in the world changes; what may leave is the agent policy's rule).</summary>
    public static bool SendsOrWrites(SlotKind kind) => kind is SlotKind.Delivery or SlotKind.Runner;

    public static string ScopeOf(SlotKind kind, string slot, string release) => $"bindings/{SectionOf(kind)}/{slot}/{release}";

    /// <summary>
    /// The bindings of a set that make a production connection serve a non-production release channel, for a slot that sends or writes. A connection is production's when any production
    /// channel of the install's list uses it. A <c>*</c> entry serves every release channel without its own, so it counts for the release channels it covers.
    /// </summary>
    public IReadOnlyList<UnconfirmedBinding> Unconfirmed(BindingSet set)
    {
        var channels = ReleaseChannels;
        var list = new List<UnconfirmedBinding>();
        foreach (var slot in set.Slots.Where(s => SendsOrWrites(s.Kind)))
        {
            var prodConnections = channels.ProductionChannels.Select(slot.Resolve).Where(p => p.IsBound).SelectMany(p => p.Entries).Select(e => e.Connection).ToHashSet(StringComparer.Ordinal);
            if (prodConnections.Count == 0) continue;
            foreach (var (release, entries) in slot.PerChannel)
            {
                if (channels.IsProduction(release)) continue;
                var shared = entries.FirstOrDefault(e => prodConnections.Contains(e.Connection));
                if (shared is null) continue;
                var where = release == BindingSet.AnyReleaseChannel ? "every release channel without an entry of its own" : $"the release channel '{release}'";
                list.Add(new UnconfirmedBinding(ScopeOf(slot.Kind, slot.Name, release), SectionOf(slot.Kind), slot.Name, release, shared.Connection,
                    $"The {SlotBinding.Describe(slot.Kind)} '{slot.Name}' would use '{shared.Connection}', which production uses, for {where}: what is sent there reaches production's far side. {PostureSetting.ProductionBindingOnNonProduction.Effect}"));
            }
        }

        return list;
    }

    /// <summary>
    /// Writes the file given as text (the person's own, comments kept): refused when it does not read or names a connection that does not fit, and until every production-in-non-production
    /// choice it makes is confirmed, in the file or by <paramref name="confirmed"/>. A confirmation given here is written into the entry it confirms.
    /// </summary>
    public BindingsSaveOutcome Save(string yaml, IReadOnlyCollection<string>? confirmed, string actor, string? note)
    {
        var (result, diagnostics) = Check(yaml);
        if (diagnostics.Any(d => d.Severity == "error") || result.Bindings is not { } set) return new(false, diagnostics, []);
        var needs = NeedingConfirmation(set);
        if (needs.Any(u => confirmed?.Contains(u.Scope, StringComparer.Ordinal) != true))
            return new(false, diagnostics, [.. needs.Where(u => confirmed?.Contains(u.Scope, StringComparer.Ordinal) != true)]);
        var text = yaml;
        foreach (var u in needs) text = WithConfirmation(text, set, u, Confirmation(actor, note, u));
        var reread = BindingsLoader.Load(text, BindingsLoader.FileName, ReleaseChannels);
        if (reread.Bindings is not { } written) return new(false, [.. reread.Diagnostics.Select(DiagnosticView.Of)], []);
        return Write(text, written, diagnostics, actor, note);
    }

    /// <summary>Binds one slot: <paramref name="perChannel"/> is its release channels and, for each, its ordered choices (nothing at all removes the slot). The file is written again from what it holds (its comments are not kept).</summary>
    public BindingsSaveOutcome SetSlot(string section, string name, IReadOnlyDictionary<string, IReadOnlyList<BindingEntry>> perChannel, IReadOnlyCollection<string>? confirmed, string actor, string? note)
    {
        if (KindOf(section, name) is not { } kind) return Refused($"There is no section '{section}'. Sections: models, delivery.");
        var (_, read) = Read();
        if (read.Bindings is not { } current) return new(false, [.. read.Diagnostics.Select(DiagnosticView.Of)], []);
        var channels = new Dictionary<string, IReadOnlyList<BindingEntry>>(perChannel.Where(c => c.Value.Count > 0), StringComparer.Ordinal);
        // a confirmation stays with an entry that keeps its connection; an entry moved to another connection is confirmed again when it needs to be
        var before = current.Find(kind, name);
        var kept = new Dictionary<string, ProductionConfirmation>(StringComparer.Ordinal);
        foreach (var (release, entries) in channels)
            if (before?.ConfirmationOf(release) is { } held && before.PerChannel.TryGetValue(release, out var was) && was.Count > 0 && entries.Count > 0 && was[0].Connection == entries[0].Connection)
                kept[release] = held;
        var slot = new SlotBinding(kind, name, channels, Confirmed: kept);
        var unconfirmed = Unconfirmed(current.With(slot)).Where(u => u.Slot == name && u.Section == SectionOf(kind) && !kept.ContainsKey(u.Release)).ToList();
        if (unconfirmed.Any(u => confirmed?.Contains(u.Scope, StringComparer.Ordinal) != true))
        {
            var (_, early) = Check(BindingsWriter.Write(current.With(slot)));
            return new(false, early, [.. unconfirmed.Where(u => confirmed?.Contains(u.Scope, StringComparer.Ordinal) != true)]);
        }
        foreach (var u in unconfirmed) kept[u.Release] = Confirmation(actor, note, u);
        // a confirmation of an entry that no longer uses production's connection says nothing, so it goes
        var needed = Unconfirmed(current.With(slot)).Where(u => u.Slot == name && u.Section == SectionOf(kind)).Select(u => u.Release).ToHashSet(StringComparer.Ordinal);
        foreach (var release in kept.Keys.Where(r => !needed.Contains(r)).ToList()) kept.Remove(release);
        slot = slot with { Confirmed = kept.Count == 0 ? null : kept };
        var set = current.With(slot);
        var text = BindingsWriter.Write(set);
        var reread = BindingsLoader.Load(text, BindingsLoader.FileName, ReleaseChannels);
        var diagnostics = reread.Diagnostics.Select(DiagnosticView.Of).ToList();
        if (reread.Bindings is { } checkedSet) diagnostics.AddRange(BindingsLoader.Check(checkedSet, Targets, BindingsLoader.FileName).Select(DiagnosticView.Of));
        if (diagnostics.Any(d => d.Severity == "error") || reread.Bindings is null) return new(false, diagnostics, []);
        return Write(text, reread.Bindings, diagnostics, actor, note);
    }

    public BindingsSaveOutcome RemoveSlot(string section, string name, string actor)
    {
        if (KindOf(section, name) is null) return Refused($"There is no section '{section}'. Sections: models, delivery.");
        return SetSlot(section, name, new Dictionary<string, IReadOnlyList<BindingEntry>>(), null, actor, null);
    }

    private static BindingsSaveOutcome Refused(string message) => new(false, [new DiagnosticView(BindingsLoader.BadValue, "error", BindingsLoader.FileName, 0, 0, message, null)], []);

    private BindingsSaveOutcome Write(string text, BindingSet set, IReadOnlyList<DiagnosticView> diagnostics, string actor, string? note)
    {
        lock (_lock)
        {
            var before = Confirmations(Current);
            Directory.CreateDirectory(_directory);
            System.IO.File.WriteAllText(File, text);
            var now = Confirmations(set);
            var given = now.Where(n => !before.Any(b => b.Scope == n.Scope && b.ChosenAt == n.ChosenAt && b.ChosenBy == n.ChosenBy)).ToList();
            var taken = before.Where(b => now.All(n => n.Scope != b.Scope)).ToList();
            var message = string.IsNullOrWhiteSpace(note) ? "Change the bindings" : $"Change the bindings: {note.Trim()}";
            if (given.Count > 0) message += $" (production's connection confirmed for {string.Join(", ", given.Select(g => g.Scope))})";
            Config?.Commit([File], message);
            _stamp = "\0";
            foreach (var g in given) Audit("bindings.posture.choose", actor, g.Scope, g.Note);
            foreach (var t in taken) Audit("bindings.posture.revoke", actor, t.Scope, "the binding no longer shares production's connection");
        }

        Changed?.Invoke();
        return new(true, diagnostics, []);
    }

    /// <summary>A recorded production-in-non-production choice: who, when, why.</summary>
    public sealed record Choice(string Scope, string ChosenBy, DateTimeOffset ChosenAt, string? Note);

    /// <summary>The file in which an earlier release kept these choices; it is not read, and the console does not start while it is there.</summary>
    public const string EarlierChoicesFileName = "bindings-posture.json";

    /// <summary>
    /// Stops the console's start, naming the file, when the volume in <paramref name="directory"/> still holds <see cref="EarlierChoicesFileName"/>: the confirmations it held are not
    /// carried over, so an administrator confirms each again (or writes <c>production_confirmed</c> into <c>bindings.yml</c>) and deletes the file.
    /// </summary>
    public static void RefuseEarlierChoicesFile(string directory)
    {
        var path = Path.Combine(directory, EarlierChoicesFileName);
        if (!System.IO.File.Exists(path)) return;
        string listed;
        try
        {
            var earlier = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(System.IO.File.ReadAllText(path));
            listed = earlier is { Count: > 0 } ? $" It names: {string.Join(", ", earlier.Keys.Order(StringComparer.Ordinal))}." : "";
        }
        catch (JsonException ex) { listed = $" It does not read ({ex.Message})."; }
        throw new InvalidOperationException(
            $"{path} is where an earlier release kept the confirmations of delivery channels that use production's connection in another release channel, and it is not read.{listed} " +
            $"A confirmation is the field `{BindingsLoader.ConfirmationKey}` of the release channel's entry in {BindingsLoader.FileName} now: confirm each again on the Bindings page once the console runs (a message that needs one is refused until then), and delete {path} to start the console.");
    }

    /// <summary>Every confirmation the file records, as the combined list reads them.</summary>
    public IReadOnlyList<PostureChoice> AllChoices() => Confirmations(Current);

    /// <summary>Whether the production-in-non-production choice of a scope is recorded in the file.</summary>
    public bool Confirmed(string scope) => ChoiceOf(scope) is not null;

    /// <summary>Whether the delivery channel's entry (a release channel, or <c>*</c>) was confirmed to use production's connection: what the sender asks before each message.</summary>
    public bool Confirmed(string channel, string entry) => Confirmed(ScopeOf(SlotKind.Delivery, channel, entry));

    public Choice? ChoiceOf(string scope) =>
        AllChoices().FirstOrDefault(c => c.Scope == scope) is { } c ? new Choice(c.Scope, c.ChosenBy, c.ChosenAt, c.Note) : null;

    /// <summary>The bindings of a set that use production's connection in a non-production release channel and whose entry records no confirmation.</summary>
    public IReadOnlyList<UnconfirmedBinding> NeedingConfirmation(BindingSet set) => [.. Unconfirmed(set).Where(u => !IsConfirmed(set, u))];

    private static bool IsConfirmed(BindingSet set, UnconfirmedBinding u) =>
        set.Slots.FirstOrDefault(s => SectionOf(s.Kind) == u.Section && s.Name == u.Slot)?.ConfirmationOf(u.Release) is not null;

    private static IReadOnlyList<PostureChoice> Confirmations(BindingSet set) =>
        [.. set.Slots.Where(s => s.Confirmed is not null).SelectMany(s => s.Confirmed!.Select(c =>
            new PostureChoice(ScopeOf(s.Kind, s.Name, c.Key), PostureSetting.ProductionBindingOnNonProduction.Name, c.Value.By, c.Value.At, c.Value.Note)))
            .OrderBy(c => c.Scope, StringComparer.Ordinal)];

    private ProductionConfirmation Confirmation(string actor, string? note, UnconfirmedBinding u) =>
        new(actor, _clock.GetUtcNow(), string.IsNullOrWhiteSpace(note) ? $"{u.Slot} ({u.Release}) uses {u.Connection}" : note.Trim());

    /// <summary>
    /// The person's text with a confirmation written into the entry it confirms, keeping the rest of the text and its comments. When the entry is written in a form that cannot be
    /// changed in place, the file is written again from what it holds (its comments are not kept).
    /// </summary>
    private string WithConfirmation(string text, BindingSet set, UnconfirmedBinding u, ProductionConfirmation confirmation)
    {
        var path = $"{u.Section}.{u.Slot}.{u.Release}";
        var value = DbDataKit.Config.Yaml.YamlValue.Raw($"{{ connection: \"{u.Connection}\", {BindingsLoader.ConfirmationKey}: {BindingsWriter.Confirmation(confirmation)} }}");
        var edit = DbDataKit.Config.Yaml.YamlEditor.Set(text, path, value, BindingsLoader.FileName);
        if (edit.Text is { } edited && BindingsLoader.Load(edited, BindingsLoader.FileName, ReleaseChannels).Bindings is { } read && IsConfirmed(read, u)) return edited;
        var slot = set.Slots.First(s => SectionOf(s.Kind) == u.Section && s.Name == u.Slot);
        var confirmed = new Dictionary<string, ProductionConfirmation>(slot.Confirmed ?? new Dictionary<string, ProductionConfirmation>(), StringComparer.Ordinal) { [u.Release] = confirmation };
        return BindingsWriter.Write(set.With(slot with { Confirmed = confirmed }));
    }

    private void Audit(string verb, string actor, string scope, string? note) =>
        _audit.Record(new AuditEvent("person", actor, verb, ViaKind: "console", TargetKind: PostureSetting.AuditTargetKind, TargetId: PostureSetting.ProductionBindingOnNonProduction.Name, Detail: JsonSerializer.Serialize(new { scope, note })));
}
