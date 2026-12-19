using DbDataKit.Delivery;

namespace DbDataKit.Server.Tests;

/// <summary>The console's alert rules are <c>alerts.yml</c> of its configuration repository: a save is a commit naming the person, a stale save is refused, and a file that does not read stops the alerts loudly.</summary>
public sealed class ConsoleAlertRulesTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-alerts-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        TestFolders.Delete(directory);
    }

    [Fact]
    public void A_saved_rule_is_a_commit_of_alerts_yml_and_a_save_against_a_changed_rule_is_refused()
    {
        var config = new ConsoleConfigRepository(directory);
        Assert.True(config.Available);                                                                              // the repository starts before the first save
        var rules = new ConsoleAlertRules(directory) { Config = config };
        Assert.All(rules.Rules(), r => Assert.False(r.Enabled));                                                    // no file: every kind is off

        ConsoleConfigRepository.Current = new ConfigActor("u1", "Ana");
        try
        {
            Assert.True(rules.Set(new AlertRule(AlertKinds.FailedRun, true, "ops", ["ana@example.com"], 30, null), 0));
        }
        finally
        {
            ConsoleConfigRepository.Current = null;
        }

        Assert.Contains("failed-run:", File.ReadAllText(rules.File));
        var last = config.History().First();
        Assert.Equal(("Set the alert rule of failed-run (on)", "Ana"), (last.Message, last.AuthorName));
        var read = rules.Rules().Single(r => r.Kind == AlertKinds.FailedRun);
        Assert.Equal((true, "ops", 30), (read.Enabled, read.Channel, read.CooldownMinutes));

        Assert.False(rules.Set(read with { Enabled = false }, 0));                                                   // read before the first save: stale
        File.WriteAllText(rules.File, File.ReadAllText(rules.File).Replace("cooldown_minutes: 30", "cooldown_minutes: 45", StringComparison.Ordinal));
        Assert.False(rules.Set(read with { Enabled = false }, read.Version));                                         // changed by hand since it was read
        var now = rules.Rules().Single(r => r.Kind == AlertKinds.FailedRun);
        Assert.Equal(45, now.CooldownMinutes);
        Assert.True(rules.Set(now with { Enabled = false }, now.Version));
        Assert.False(rules.Rules().Single(r => r.Kind == AlertKinds.FailedRun).Enabled);
    }

    [Fact]
    public void A_file_that_does_not_read_stops_the_alerts_and_the_saves_naming_the_line()
    {
        Directory.CreateDirectory(directory);
        var rules = new ConsoleAlertRules(directory);
        File.WriteAllText(rules.File, "alerts: 1\nrules:\n  failed-run: { enabled: maybe }\n");
        Assert.Contains("line 3", rules.Problem);
        var stop = Assert.Throws<InvalidOperationException>(() => rules.Rules());
        Assert.Contains("enabled is true or false", stop.Message);
        Assert.Throws<InvalidOperationException>(() => rules.Set(AlertRule.Default(AlertKinds.FailedRun), 0));
        Assert.Contains("maybe", File.ReadAllText(rules.File));                                                      // the file is left as the person wrote it
    }
}
