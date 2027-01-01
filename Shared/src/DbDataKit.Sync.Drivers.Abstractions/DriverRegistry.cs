using System.Diagnostics.CodeAnalysis;
using System.Linq;
using DbDataKit.Sync.Core.Config;

namespace DbDataKit.Sync.Drivers.Abstractions;

/// <summary>
/// Enumerates registered drivers so config validation and the UI's task builder can only offer
/// reader/cache/writer combinations a driver actually supports.
/// </summary>
public sealed class DriverRegistry
{
    private readonly Dictionary<string, IDriver> _drivers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<IChangeReader>> _hostReaders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _unavailable = new(StringComparer.Ordinal);

    /// <summary>Keeps why a driver that is installed could not be loaded, so that <see cref="Get"/> can say it.</summary>
    public void RegisterUnavailable(string driverType, string reason) => _unavailable[driverType] = reason;

    /// <param name="hostReaders">
    /// Readers the *host* supplies for this driver rather than the driver supplying itself — the
    /// <c>ScriptedQuery</c>, which needs the script host and so cannot be constructed inside a driver
    /// project without dragging Roslyn in with it. Composed here because this is the composition root's
    /// job; from every caller's point of view it is simply a reader this driver has.
    /// <para>
    /// **Additive across calls**, not a replacement — a second call would otherwise silently drop
    /// whatever the first one added. Register the same driver instance twice with the same reader and
    /// it appears twice; nothing here de-duplicates, because nothing today has a reason to call this
    /// more than once per driver with the same list.
    /// </para>
    /// </param>
    public void Register(IDriver driver, IReadOnlyList<IChangeReader>? hostReaders = null)
    {
        _drivers[driver.DriverType] = driver;
        if (hostReaders is { Count: > 0 })
        {
            _hostReaders[driver.DriverType] = _hostReaders.TryGetValue(driver.DriverType, out var existing)
                ? [.. existing, .. hostReaders]
                : hostReaders;
        }
    }

    /// <summary>Every registered driver, for a caller that lists what is available rather than
    /// asking <see cref="Get"/> for an id it already knows.</summary>
    public IReadOnlyCollection<IDriver> All => _drivers.Values;

    /// <summary>Every reader available for this engine — the driver's own plus any the host supplied.
    /// The one place to ask, so a host-supplied reader is not visible to the pipeline but invisible to
    /// the capability endpoint, or the other way round.</summary>
    public IReadOnlyList<IChangeReader> Readers(string driverType) =>
        TryGet(driverType, out var driver)
            ? [.. driver!.Readers, .. _hostReaders.TryGetValue(driverType, out var extra) ? extra : []]
            : [];

    public IChangeReader? FindReader(string driverType, string kind) =>
        Readers(driverType).FirstOrDefault(r => r.Kind == kind);

    public IDriver Get(string driverType) =>
        _drivers.TryGetValue(driverType, out var driver)
            ? driver
            : throw new InvalidOperationException($"No driver registered for '{driverType}'." +
                (_unavailable.TryGetValue(driverType, out var reason) ? " " + reason : ""));

    public bool TryGet(string driverType, [NotNullWhen(true)] out IDriver? driver) =>
        _drivers.TryGetValue(driverType, out driver);

    public bool SupportsReader(string driverType, string kind) =>
        FindReader(driverType, kind) is not null;

    public bool SupportsStagingProvider(string driverType, string kind) =>
        TryGet(driverType, out var driver) && driver!.StagingProviders.Any(p => p.Kind == kind);

    public bool SupportsWriter(string driverType, string kind) =>
        TryGet(driverType, out var driver) && driver!.Writers.Any(w => w.Kind == kind);

    /// <summary>Whether the named reader can expand an <see cref="AutoSegment"/> into concrete ranges
    /// — an interface check, so a reader gains the capability by implementing it, not by being added
    /// to a list here.</summary>
    public bool SupportsSegmentation(string driverType, string readerKind) =>
        FindReader(driverType, readerKind) is ISegmentExpandingReader;

    /// <summary>Whether the named writer removes target rows absent from the change set within the
    /// scope it was given (see <see cref="IChangeWriter.SupportsReconciliation"/>).</summary>
    public bool SupportsReconciliation(string driverType, string writerKind) =>
        TryGet(driverType, out var driver)
        && driver!.Writers.FirstOrDefault(w => w.Kind == writerKind) is { SupportsReconciliation: true };

    /// <summary>Everything a caller needs to offer valid reader/cache/writer choices for this engine,
    /// or null when no driver is registered for it.</summary>
    public DriverCapabilities? Describe(string driverType) =>
        TryGet(driverType, out var driver)
            ? new DriverCapabilities(
                driverType,
                Readers(driverType)
                    .Select(r => new ReaderCapability(
                        r.Kind, r is ISegmentExpandingReader, r.DetectsDeletes, r.Parameters,
                        r is IReadIntentDeclaring declaring
                            ? declaring.SupportedIntents.OrderBy(i => i).ToList()
                            : [],
                        r.DetectsKeyChanges,
                        r.NeedsKey))
                    .ToList(),
                driver.StagingProviders.Select(p => new StagingCapability(p.Kind, p.Parameters)).ToList(),
                driver.Writers.Select(w => new WriterCapability(w.Kind, w.SupportsReconciliation, w.Parameters, w.NeedsKey, w.NeedsPrivileges)).ToList(),
                driver is IConnectionTester,
                driver is IProvisioner provisioner ? provisioner.SupportedActions : [],
                // Hide "Validate library" the same way SupportsConnectionTest already
                // hides "Test" — a driver with no RequiredLibraryId (descriptor-driven, resolved by
                // name through DbProviderFactories) or no staging provider/writer of its own (DuckDb)
                // has nothing this action could ever exercise.
                driver.RequiredLibraryId is not null && driver.StagingProviders.Count > 0 && driver.Writers.Count > 0,
                driver is IConnectionTester tester ? tester.DefaultTestQuery : null,
                driver is IDialectProvider dialectProvider && dialectProvider.Dialect.SupportsTieSafeRowLimit,
                TrackingResolution.TargetWriterEngines.Contains(driverType))
            : null;
}
