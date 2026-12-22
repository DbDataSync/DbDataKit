namespace DbDataKit.VmKeeper.Tests;

/// <summary>
/// The seed's record in the guest as the host in its container keeps it: a pending release taken once, an upgrade that keeps the release of before for
/// a rollback, a failure that keeps the release, a rollback and a kept upgrade that leave no way back; and the guest's report of the last seed.
/// </summary>
public sealed class GuestSeedTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("vm-guest-seed-").FullName;

    public GuestSeedTests() => Directory.CreateDirectory(root + GuestLayout.SeedFolder);

    public void Dispose() => Directory.Delete(root, recursive: true);

    private GuestSeed Seed => new(root);

    [Fact]
    public void A_pending_release_is_taken_once_and_an_upgrade_keeps_the_release_of_before_for_a_rollback()
    {
        File.WriteAllText(root + GuestLayout.SeedVersionFile, "1.0.0\n");
        File.WriteAllText(root + GuestLayout.SeedPendingFile, "2.0.0\n");
        Assert.True(Seed.InVm);
        Assert.Equal("2.0.0", Seed.Pending);

        Seed.Take("2.0.0");
        Assert.Null(Seed.Pending);
        Assert.False(Seed.Report().Settled);
        Assert.Equal("applying", Seed.Report().Outcome);

        Seed.Say("upgraded the services");
        Seed.Upgraded("2.0.0");
        var report = Seed.Report();
        Assert.Equal(("upgraded", "2.0.0", "1.0.0"), (report.Outcome, report.Release, report.Previous));
        Assert.True(report.Settled);
        Assert.Contains("upgraded the services", report.Log);

        Seed.RolledBack();
        report = Seed.Report();
        Assert.Equal(("rolled-back", "1.0.0", null), (report.Outcome, report.Release, report.Previous));
    }

    [Fact]
    public void A_failed_upgrade_keeps_the_release_and_a_kept_upgrade_drops_the_way_back()
    {
        File.WriteAllText(root + GuestLayout.SeedVersionFile, "1.0.0\n");
        Seed.Failed("2.0.0");
        Assert.Equal(("failed", "1.0.0"), (Seed.Report().Outcome, Seed.Report().Release));

        Seed.Upgraded("2.0.0");
        Seed.Finished();
        Assert.Null(Seed.Report().Previous);
        // with no way back, a rollback changes nothing in the seed's record
        Seed.RolledBack();
        Assert.Equal("2.0.0", Seed.Report().Release);
    }

    [Fact]
    public void A_machine_without_the_seeds_folder_is_not_a_vm_the_keeper_keeps() =>
        Assert.False(new GuestSeed(Path.Combine(root, "elsewhere")).InVm);

    [Fact]
    public void The_report_reads_back_and_anything_else_is_refused()
    {
        var report = new SeedReport("upgraded", "2.0.0", "1.0.0", "log\n", "0123456789abcdef0123456789abcdef");
        Assert.Equal(report, SeedReport.Parse(report.ToJson()));
        Assert.Contains("not its report", Assert.Throws<VmKeeperException>(() => SeedReport.Parse("nope")).Message);
    }
}
