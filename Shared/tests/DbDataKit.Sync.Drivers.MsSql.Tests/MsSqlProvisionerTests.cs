using DbDataKit.Schema.Planning;
using DbDataKit.Sync.Drivers.Abstractions;

namespace DbDataKit.Sync.Drivers.MsSql.Tests;

/// <summary>
/// <see cref="MsSqlProvisioner.BuildEnableChangeCaptureSteps"/> in isolation, against plain booleans
/// rather than a live server: the plan's shape for each combination of faked catalog results.
/// </summary>
public sealed class MsSqlProvisionerTests
{
    private const string Database = "Sales";
    private const string QualifiedTable = "[dbo].[Orders]";

    private static ProvisioningPlan Plan(
        bool hasPrimaryKey = true,
        bool databaseLevel = false,
        bool tableLevel = false,
        bool snapshotRequested = false,
        bool? snapshotEnabled = null,
        int retentionDays = 7) =>
        MsSqlProvisioner.BuildEnableChangeCaptureSteps(
            Database, QualifiedTable, hasPrimaryKey, databaseLevel, tableLevel, snapshotRequested, snapshotEnabled, retentionDays);

    [Fact]
    public void NoPrimaryKey_PlansUnsupported_NamingTheTable()
    {
        var plan = Plan(hasPrimaryKey: false);

        Assert.Equal(ProvisioningState.Unsupported, plan.State);
        Assert.Empty(plan.Steps);
        Assert.Contains(plan.Warnings, w => w.Contains(QualifiedTable));
    }

    [Fact]
    public void AlreadyEnabledAtBothLevels_IsSatisfiedWithZeroSteps()
    {
        var plan = Plan(databaseLevel: true, tableLevel: true);

        Assert.Equal(ProvisioningState.Satisfied, plan.State);
        Assert.Empty(plan.Steps);
    }

    [Fact]
    public void DatabaseOnTableOff_PlansExactlyOneAlterTableStep()
    {
        var plan = Plan(databaseLevel: true, tableLevel: false);

        Assert.Equal(ProvisioningState.Missing, plan.State);
        var step = Assert.Single(plan.Steps);
        Assert.Equal(ProvisioningStepScope.Table, step.Scope);
        Assert.Contains("ENABLE CHANGE_TRACKING", step.Step.Text);
        Assert.Contains(QualifiedTable, step.Step.Text);
    }

    [Fact]
    public void DatabaseOffTableOff_PlansTheDatabaseStepBeforeTheTableStep()
    {
        var plan = Plan(databaseLevel: false, tableLevel: false);

        Assert.Equal(ProvisioningState.Missing, plan.State);
        Assert.Equal(2, plan.Steps.Count);
        Assert.Equal(ProvisioningStepScope.Database, plan.Steps[0].Scope);
        Assert.Contains($"ALTER DATABASE [{Database}] SET CHANGE_TRACKING = ON", plan.Steps[0].Step.Text);
        Assert.Contains("CHANGE_RETENTION = 7 DAYS", plan.Steps[0].Step.Text);
        Assert.Equal(ProvisioningStepScope.Table, plan.Steps[1].Scope);
    }

    /// <summary>
    /// Turning on change tracking changes the source database, which the applications that write to it share: both steps are risky, each with the
    /// reason first and then why the step is there, and each names what it changes.
    /// </summary>
    [Fact]
    public void TurningOnChangeTracking_IsRisky_WithItsReason()
    {
        var plan = Plan(databaseLevel: false, tableLevel: false);

        Assert.All(plan.Steps, s => Assert.Equal(RiskClass.Risky, s.Step.Risk));
        Assert.All(plan.Steps, s => Assert.Equal(ProvisioningStep.SourceReason, s.Step.Reasons[0]));
        Assert.Equal([Database, QualifiedTable], plan.Steps.Select(s => s.Step.Object));
        Assert.Contains("shared by every mapping", plan.Steps[0].Step.Reasons[1]);
        Assert.All(plan.Steps, s => Assert.False(s.Step.IsTrack));
        Assert.All(plan.Steps, s => Assert.Null(s.Step.HashAfter ?? s.Step.ShapeSource ?? s.Step.Expect));
    }

    [Fact]
    public void RetentionDays_FlowsIntoTheGeneratedStatement()
    {
        var plan = Plan(databaseLevel: false, retentionDays: 3);

        Assert.Contains("CHANGE_RETENTION = 3 DAYS", plan.Steps[0].Step.Text);
    }

    [Fact]
    public void SnapshotIsolationNotRequested_NeverPlansTheAllowSnapshotIsolationStep()
    {
        var plan = Plan(databaseLevel: true, tableLevel: true, snapshotRequested: false, snapshotEnabled: false);

        Assert.DoesNotContain(plan.Steps, s => s.Step.Text.Contains("ALLOW_SNAPSHOT_ISOLATION"));
    }

    [Fact]
    public void SnapshotIsolationRequestedAndAlreadyOn_DoesNotRepeatTheStep()
    {
        var plan = Plan(databaseLevel: true, tableLevel: true, snapshotRequested: true, snapshotEnabled: true);

        Assert.Empty(plan.Steps);
        Assert.Equal(ProvisioningState.Satisfied, plan.State);
    }

    [Fact]
    public void SnapshotIsolationRequestedAndOff_PlansTheAllowSnapshotIsolationStep()
    {
        var plan = Plan(databaseLevel: true, tableLevel: true, snapshotRequested: true, snapshotEnabled: false);

        var step = Assert.Single(plan.Steps);
        Assert.Equal(ProvisioningStepScope.Database, step.Scope);
        Assert.Contains($"ALTER DATABASE [{Database}] SET ALLOW_SNAPSHOT_ISOLATION ON", step.Step.Text);
    }

    [Fact]
    public void EverythingMissing_PlansAllThreeStepsInOrder()
    {
        var plan = Plan(databaseLevel: false, tableLevel: false, snapshotRequested: true, snapshotEnabled: false);

        Assert.Equal(3, plan.Steps.Count);
        Assert.Contains("CHANGE_TRACKING = ON", plan.Steps[0].Step.Text);
        Assert.Contains("ALLOW_SNAPSHOT_ISOLATION", plan.Steps[1].Step.Text);
        Assert.Contains("ENABLE CHANGE_TRACKING", plan.Steps[2].Step.Text);
    }

    [Theory]
    [InlineData(DbDataKit.Sync.Drivers.Generic.GenericDriverKinds.Watermark)]
    [InlineData(DbDataKit.Sync.Drivers.Generic.GenericDriverKinds.BatchReload)]
    [InlineData(MsSqlDriverKinds.BatchReload)]
    public async Task AReaderKindNeedingNoSourceCooperation_IsSatisfiedWithoutTouchingTheConnection(string readerKind)
    {
        // No connection is passed — if this reached a catalog query it would NullReferenceException,
        // which is exactly what proves the early return never gets there.
        var plan = await MsSqlProvisioner.PlanAsync(
            connection: null!,
            new ProvisioningRequest(
                ProvisioningActions.EnableSourceChangeCapture, Table(), readerKind, new Dictionary<string, string>(), []),
            CancellationToken.None);

        Assert.Equal(ProvisioningState.Satisfied, plan.State);
        Assert.Empty(plan.Steps);
    }

    [Fact]
    public async Task AnUnknownAction_ReportsUnknownRatherThanThrowing()
    {
        var plan = await MsSqlProvisioner.PlanAsync(
            connection: null!,
            new ProvisioningRequest("somethingElse", Table(), null, new Dictionary<string, string>(), []),
            CancellationToken.None);

        Assert.Equal(ProvisioningState.Unknown, plan.State);
        Assert.NotEmpty(plan.Warnings);
    }

    private static DbDataKit.Sync.Core.Config.TableRef Table() =>
        new() { ConnectionName = "c", Database = Database, Schema = "dbo", Table = "Orders" };
}
