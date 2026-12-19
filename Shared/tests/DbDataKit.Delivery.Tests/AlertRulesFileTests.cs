namespace DbDataKit.Delivery.Tests;

/// <summary>The alert rules as the file <c>alerts.yml</c>: read strictly, written in place keeping comments, and refused naming the line.</summary>
public sealed class AlertRulesFileTests
{
    private const string File = "alerts.yml";

    [Fact]
    public void No_file_and_an_empty_one_set_every_kind_off()
    {
        foreach (var text in new string?[] { null, "", "alerts: 1\n", "alerts: 1\nrules: {}\n" })
        {
            var read = AlertRulesFile.Load(text, File);
            Assert.True(read.Ok, read.Problem);
            Assert.Equal(AlertKinds.All, read.Rules!.Select(r => r.Kind));
            Assert.All(read.Rules!, r => Assert.Equal((false, false, 0L), (r.Enabled, r.Written, r.Version)));
        }
    }

    [Fact]
    public void A_rule_is_set_in_place_keeping_the_comments_and_its_version_follows_its_values()
    {
        const string text = "# who is told\nalerts: 1\nrules:\n  late-data: { enabled: false }   # quiet for now\n  failed-run:\n    enabled: true\n    channel: ops\n";
        var first = AlertRulesFile.Load(text, File).Rules!.Single(r => r.Kind == AlertKinds.FailedRun);
        Assert.Equal((true, "ops", AlertRule.DefaultCooldownMinutes, true), (first.Enabled, first.Channel, first.CooldownMinutes, first.Written));
        Assert.NotEqual(0L, first.Version);

        var edited = AlertRulesFile.With(text, new AlertRule(AlertKinds.FailedRun, true, "ops", ["ana@example.com"], 30, "test"), File);
        Assert.Contains("# who is told", edited);
        Assert.Contains("# quiet for now", edited);
        var again = AlertRulesFile.Load(edited, File).Rules!.Single(r => r.Kind == AlertKinds.FailedRun);
        Assert.Equal((true, "ops", 30, "test"), (again.Enabled, again.Channel, again.CooldownMinutes, again.ReleaseChannel));
        Assert.Equal(["ana@example.com"], again.Recipients);
        Assert.NotEqual(first.Version, again.Version);

        var added = AlertRulesFile.With(null, new AlertRule(AlertKinds.ApprovalsWaiting, true, null, [], 120, null), File);
        Assert.StartsWith("#", added);
        Assert.Equal(120, AlertRulesFile.Load(added, File).Rules!.Single(r => r.Kind == AlertKinds.ApprovalsWaiting).CooldownMinutes);
    }

    [Theory]
    [InlineData("alerts: 2\n", "line 1", "format 2")]
    [InlineData("rules: {}\n", "alerts.yml", "starts with `alerts: 1`")]
    [InlineData("alerts: 1\nrules:\n  mood: { enabled: true }\n", "line 3", "'mood' is not a kind of alert")]
    [InlineData("alerts: 1\nrules:\n  failed-run: { enabled: yes }\n", "line 3", "enabled is true or false")]
    [InlineData("alerts: 1\nrules:\n  failed-run: { enabled: true, recipients: [ana@example.com] }\n", "line 3", "recipients and no channel")]
    [InlineData("alerts: 1\nrules:\n  failed-run:\n    enabled: true\n    channel: ops\n    recipients: [nobody]\n", "line 6", "'nobody' is not an email address")]
    [InlineData("alerts: 1\nrules:\n  failed-run:\n    enabled: true\n    cooldown_minutes: 0\n", "line 5", "from 1 to 10080")]
    [InlineData("alerts: 1\nrules:\n  failed-run:\n    enabled: true\n    every: 5\n", "line 5", "'every' is not a setting of an alert rule")]
    [InlineData("alerts: 1\nchannels: []\n", "line 2", "'channels' is not a setting of the alerts")]
    public void A_file_that_does_not_read_fails_naming_the_file_and_the_line(string text, string where, string what)
    {
        var read = AlertRulesFile.Load(text, File);
        Assert.False(read.Ok);
        Assert.Null(read.Rules);
        Assert.Contains(File, read.Problem);
        Assert.Contains(where, read.Problem);
        Assert.Contains(what, read.Problem);
    }

    [Fact]
    public void A_rule_the_file_cannot_hold_is_refused_and_an_unreadable_file_is_not_overwritten()
    {
        Assert.Throws<ArgumentException>(() => AlertRulesFile.With(null, new AlertRule("mood", true, null, [], 60, null), File));
        Assert.Throws<ArgumentException>(() => AlertRulesFile.With(null, new AlertRule(AlertKinds.FailedRun, true, null, [], 0, null), File));
        Assert.Throws<InvalidOperationException>(() => AlertRulesFile.With("alerts: 1\nrules: [\n", new AlertRule(AlertKinds.FailedRun, true, null, [], 60, null), File));
    }
}
