using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Sql;

namespace DbDataKit.Sync.Drivers.Abstractions;

/// <summary>What one registered driver can actually do, derived entirely from the declarative
/// properties its readers/staging providers/writers expose — never from string-matching Kind values.
/// This is what lets a UI build its Kind pickers (and show which choices support segmentation or
/// reconciliation) against whatever drivers happen to be registered, instead of hardcoding a list
/// that silently goes stale the moment a second driver exists.</summary>
public sealed record DriverCapabilities(
    string DriverType,
    IReadOnlyList<ReaderCapability> Readers,
    IReadOnlyList<StagingCapability> StagingProviders,
    IReadOnlyList<WriterCapability> Writers,
    /// <summary>Whether this driver can prove a connection reaches its engine
    /// (<see cref="IConnectionTester"/>). False is not a defect — a driver reaching an arbitrary
    /// engine may have no probe it can name — so a UI hides the affordance rather than offering one
    /// that could never work.</summary>
    bool SupportsConnectionTest,
    /// <summary>Which provisioning actions (<see cref="ProvisioningActions"/>) this driver can plan
    /// (<see cref="IProvisioner"/>). Empty for a driver that implements no provisioning at all.</summary>
    IReadOnlyList<string> SupportedProvisioningActions,
    /// <summary>Whether checking the driver's library against a connection
    /// (<c>dbdatasync library validate &lt;id&gt; --connection &lt;name&gt;</c>) could ever do
    /// anything for this driver — it has a <see cref="IDriver.RequiredLibraryId"/> *and* a real staging
    /// provider/writer to drive (true for <c>MsSql</c>, <c>Postgres</c>, <c>MySql</c> and <c>Oracle</c>; false for <c>DuckDb</c>,
    /// which has neither registered, and for every descriptor-driven driver, which has no
    /// <see cref="IDriver.RequiredLibraryId"/> at all). Same "hide an action that could never work"
    /// posture as <see cref="SupportsConnectionTest"/>.</summary>
    bool SupportsLibraryValidation = false,
    /// <summary>This driver's own <see cref="IConnectionTester.DefaultTestQuery"/> — what a new
    /// connection's test-query field pre-fills from, before an operator overrides it. Null for a driver
    /// with no sample query of its own (including one that isn't an <see cref="IConnectionTester"/> at
    /// all).</summary>
    string? DefaultTestQuery = null,
    /// <summary>Whether this driver's own <see cref="SqlDialect.RenderTieSafeRowLimit"/> can actually
    /// guarantee no row sharing the boundary value is ever split across a bounded read's passes — see
    /// that method's own doc comment. False for a driver that names no dialect at all (<see
    /// cref="IDialectProvider"/>) — the same "hide an affordance that could never work" posture as
    /// <see cref="SupportsConnectionTest"/> — or whose dialect admits the gap itself (<c>MySqlDialect</c>).
    /// A UI offering <c>BoundedRead</c>'s <c>maxRowsPerRead</c> option uses this to warn, rather than
    /// silently letting an operator configure a cap that can quietly skip rows.</summary>
    bool SupportsTieSafeRowLimit = false,
    /// <summary>Whether a target of this driver keeps the replication's state table (the position log, <c>tracking: target</c> or
    /// <c>both</c>), by the same rule the save-time check applies (<see cref="TrackingResolution.TargetWriterEngines"/>). False for every
    /// other driver, a driver a project carries among them, so a UI disables those modes rather than offering one the check refuses.</summary>
    bool KeepsStateTable = false);
// Connection parameters are not a field here: what a connection takes depends on what it has been
// given so far — Host is not a setting once the operator picks connection-string addressing — and an
// answer that depends on values cannot live in a record that carries none. They come from
// IDriver.ConnectionParameters(values).
//
// That also keeps this record cacheable. The Kind pickers read it and nothing about a reader's
// options changes when somebody edits a host field.

/// <param name="Parameters">
/// The settings this Kind reads out of its options bag. Declared so the SPA can offer them instead of
/// an operator having to know the key by heart and type it into a free-form table — which is what
/// choosing a Kind used to mean.
/// </param>
/// <param name="SupportedIntents">
/// What <see cref="IReadIntentDeclaring.SupportedIntents"/> says, or empty for a reader that does not
/// implement the interface at all (a reader with no incremental mode, like batch reload).
/// **Never includes <see cref="ReadIntent.InitialLoad"/>**, for the same reason the interface
/// itself never does: every reader can be asked for one regardless of what it declares here, so a UI
/// offering intents from this list adds <c>InitialLoad</c> itself rather than expecting it in this set.
/// </param>
/// <param name="NeedsKey">The key the reader reports rows by (<see cref="IChangeReader.NeedsKey"/>).</param>
public sealed record ReaderCapability(
    string Kind, bool SupportsSegmentation, bool DetectsDeletes, IReadOnlyList<ParameterDescriptor> Parameters,
    IReadOnlyList<ReadIntent> SupportedIntents, bool DetectsKeyChanges = true, KeyNeed NeedsKey = KeyNeed.None);

public sealed record StagingCapability(string Kind, IReadOnlyList<ParameterDescriptor> Parameters);

/// <param name="NeedsKey">The key the writer matches rows on (<see cref="IChangeWriter.NeedsKey"/>).</param>
/// <param name="NeedsPrivileges">The changes the writer makes to the target table (<see cref="IChangeWriter.NeedsPrivileges"/>).</param>
public sealed record WriterCapability(
    string Kind, bool SupportsReconciliation, IReadOnlyList<ParameterDescriptor> Parameters, KeyNeed NeedsKey = KeyNeed.None,
    WritePrivileges NeedsPrivileges = WritePrivileges.All);
