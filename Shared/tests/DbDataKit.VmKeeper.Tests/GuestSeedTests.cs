namespace DbDataKit.VmKeeper.Tests;

/// <summary>
/// What a rollback of the host's release in the VM does, from the program of before the seed keeps, the way back its upgrade kept and the way back the
/// host keeps now; and the guest's report of the last seed.
/// </summary>
public sealed class GuestSeedTests
{
    [Fact]
    public void With_the_seeds_upgrade_still_pending_the_services_roll_back_and_the_program_of_before_comes_back() =>
        Assert.Equal(new SeedRollbackPlan(true, true, false, null), GuestSeed.Plan("1.0.0", "abc", "abc"));

    [Fact]
    public void An_upgrade_that_changed_no_image_puts_only_the_program_of_before_back() =>
        Assert.Equal(new SeedRollbackPlan(false, true, false, null), GuestSeed.Plan("1.0.0", null, null));

    [Fact]
    public void A_way_back_of_a_later_upgrade_is_rolled_back_and_the_program_of_before_is_dropped() =>
        Assert.Equal(new SeedRollbackPlan(true, false, true, null), GuestSeed.Plan("1.0.0", "abc", "def"));

    [Fact]
    public void A_kept_upgrade_is_not_rolled_back_and_the_refusal_names_the_release()
    {
        var plan = GuestSeed.Plan("1.0.0", "abc", null);
        Assert.False(plan.RollBackServices || plan.RestoreProgram || plan.DropCopy);
        Assert.Contains("from release 1.0.0", plan.Refusal);
    }

    [Fact]
    public void Without_a_copy_only_the_hosts_way_back_is_rolled_back_and_with_neither_nothing_is()
    {
        Assert.Equal(new SeedRollbackPlan(true, false, false, null), GuestSeed.Plan(null, null, "abc"));
        Assert.Contains("no upgrade to roll back", GuestSeed.Plan(null, null, null).Refusal);
    }

    [Fact]
    public void The_report_reads_back_from_its_json_and_anything_else_is_refused()
    {
        var report = new SeedReport("upgraded", "2.0.0", "1.0.0", "log\n");
        Assert.Equal(report, SeedReport.Parse(report.ToJson()));
        Assert.Contains("not its report", Assert.Throws<VmKeeperException>(() => SeedReport.Parse("nope")).Message);
    }
}
