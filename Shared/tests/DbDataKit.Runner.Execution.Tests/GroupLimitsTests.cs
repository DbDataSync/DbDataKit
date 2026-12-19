namespace DbDataKit.Runner.Execution.Tests;

/// <summary>What a task gets of its ask under the group's default and ceiling, and what the run's log says when an ask is lowered.</summary>
public sealed class GroupLimitsTests
{
    private static readonly LimitValues BuiltIn = GroupLimits.BuiltIn;

    private static GroupLimits Limits(LimitValues? byDefault = null, LimitValues? ceiling = null, Dictionary<string, LimitValues>? packages = null) =>
        new(byDefault ?? LimitValues.None, ceiling ?? LimitValues.None, packages ?? new Dictionary<string, LimitValues>(StringComparer.Ordinal));

    [Fact]
    public void With_nothing_set_a_task_gets_the_built_in_defaults_and_they_are_its_ceiling()
    {
        var (silent, none) = GroupLimits.None.Apply("orders", LimitValues.None, BuiltIn);
        Assert.Equal(new LimitValues(TimeSpan.FromHours(1), 2048), silent);
        Assert.Empty(none);

        var (asked, notes) = GroupLimits.None.Apply("orders", new LimitValues(TimeSpan.FromMinutes(10), 8192, 4), BuiltIn);
        Assert.Equal(new LimitValues(TimeSpan.FromMinutes(10), 2048, 4), asked);
        var note = Assert.Single(notes);
        Assert.Equal("The task's memory limit in MiB of 8192 is over the group's ceiling of 2048 (limits.ceiling.memory_mb in runner.yaml, or limits.packages.orders.memory_mb for this package alone), so the task runs with 2048.", note);
    }

    [Fact]
    public void A_task_gets_the_lower_of_its_ask_and_the_ceiling_and_the_groups_default_when_it_asks_nothing()
    {
        var limits = Limits(new LimitValues(TimeSpan.FromMinutes(30), 1024, 1), new LimitValues(TimeSpan.FromHours(4), 4096, 2));

        Assert.Equal(new LimitValues(TimeSpan.FromMinutes(30), 1024, 1), limits.Apply("orders", LimitValues.None, BuiltIn).Limits);
        Assert.Equal(new LimitValues(TimeSpan.FromHours(3), 4096, 2), limits.Apply("orders", new LimitValues(TimeSpan.FromHours(3), 4096, 2), BuiltIn).Limits);

        var (lowered, notes) = limits.Apply("orders", new LimitValues(TimeSpan.FromHours(6), 8192, 8), BuiltIn);
        Assert.Equal(new LimitValues(TimeSpan.FromHours(4), 4096, 2), lowered);
        Assert.Equal(3, notes.Count);
        Assert.Contains(notes, n => n.StartsWith("The task's time limit of 6h is over the group's ceiling of 4h (limits.ceiling.timeout in runner.yaml", StringComparison.Ordinal));
        Assert.Contains(notes, n => n.StartsWith("The task's CPU limit of 8 is over the group's ceiling of 2 (limits.ceiling.cpu", StringComparison.Ordinal));
    }

    [Fact]
    public void A_packages_own_entry_is_its_ceiling_and_its_note_names_that_entry()
    {
        var limits = Limits(ceiling: new LimitValues(MemoryMb: 4096), packages: new(StringComparer.Ordinal) { ["nightly-load"] = new LimitValues(MemoryMb: 8192) });

        Assert.Equal(8192, limits.Apply("nightly-load", new LimitValues(MemoryMb: 8192), BuiltIn).Limits.MemoryMb);
        Assert.Equal(4096, limits.Apply("orders", new LimitValues(MemoryMb: 8192), BuiltIn).Limits.MemoryMb);

        var (lowered, notes) = limits.Apply("nightly-load", new LimitValues(MemoryMb: 16384), BuiltIn);
        Assert.Equal(8192, lowered.MemoryMb);
        Assert.Contains("(limits.packages.nightly-load.memory_mb in runner.yaml)", Assert.Single(notes), StringComparison.Ordinal);
    }

    [Fact]
    public void A_limit_with_no_default_and_no_ceiling_is_what_the_task_asks()
    {
        var (cpu, notes) = Limits().Apply("orders", new LimitValues(Cpu: 16), BuiltIn);
        Assert.Equal(16, cpu.Cpu);
        Assert.Empty(notes);
        Assert.Null(Limits().Apply("orders", LimitValues.None, BuiltIn).Limits.Cpu);
    }
}
