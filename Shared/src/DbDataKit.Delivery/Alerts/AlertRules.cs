using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DbDataKit.Config.Yaml;

namespace DbDataKit.Delivery;

/// <summary>The fixed set of alert kinds: what the suite can tell people about by itself.</summary>
public static class AlertKinds
{
    /// <summary>A job's last run failed, was interrupted or finished with failures.</summary>
    public const string FailedRun = "failed-run";

    /// <summary>A job or dataset is overdue, behind its source or its data check failed.</summary>
    public const string LateData = "late-data";

    /// <summary>A change waits for somebody's approval.</summary>
    public const string ApprovalsWaiting = "approvals-waiting";

    /// <summary>A preview is about to expire.</summary>
    public const string ExpiringPreview = "expiring-preview";

    /// <summary>A server's link to the console is failing or near its deadline.</summary>
    public const string StaleLink = "stale-link";

    /// <summary>A managed server does not answer the console.</summary>
    public const string ServerDown = "server-down";

    /// <summary>A Runner or Gateway group has no partner group.</summary>
    public const string UnlinkedGroup = "unlinked-group";

    /// <summary>A server's certificate ends within the rule's days.</summary>
    public const string CertificateExpiry = "certificate-expiry";

    /// <summary>A server's last state backup is older than the rule's days, or did not succeed.</summary>
    public const string OldBackup = "old-backup";

    public static IReadOnlyList<string> All { get; } = [FailedRun, LateData, ApprovalsWaiting, ExpiringPreview, StaleLink, ServerDown, UnlinkedGroup, CertificateExpiry, OldBackup];

    /// <summary>Whether a kind's rule takes a number of days.</summary>
    public static bool TakesDays(string kind) => kind is CertificateExpiry or OldBackup;

    /// <summary>
    /// The number of days a rule uses when it gives none; null for a kind that takes none, and for <see cref="OldBackup"/>, whose limit is twice the backup interval of each server.
    /// A suite certificate is late for renewal with <see cref="DbDataKit.Trust.SuiteCredential.RenewBeforeDays"/> days left, so two days less means renewal has been failing.
    /// </summary>
    public static int? DefaultDays(string kind) => kind == CertificateExpiry ? DbDataKit.Trust.SuiteCredential.RenewBeforeDays - 2 : null;

    /// <summary>The words a person reads for a kind.</summary>
    public static string Title(string kind) => kind switch
    {
        FailedRun => "Failed runs",
        LateData => "Late data",
        ApprovalsWaiting => "Approvals waiting",
        ExpiringPreview => "Expiring previews",
        StaleLink => "Stale links",
        ServerDown => "Servers that do not answer",
        UnlinkedGroup => "Unlinked groups",
        CertificateExpiry => "Certificates near expiry",
        OldBackup => "Old backups",
        _ => kind,
    };
}

/// <summary>
/// One alert rule: whether a kind is on, where it goes and how often one source may alert. <see cref="Written"/> says the file has an entry for the kind; a kind with no entry is <see cref="Default"/>, off.
/// <see cref="Version"/> is what an editor read: 0 for a kind with no entry, otherwise a number made from the rule's values, so a save against a rule that changed since it was read is refused.
/// </summary>
public sealed record AlertRule(string Kind, bool Enabled, string? Channel, IReadOnlyList<string> Recipients, int CooldownMinutes, string? ReleaseChannel)
{
    public const int DefaultCooldownMinutes = 60;
    public const int MinimumCooldownMinutes = 1;
    public const int MaximumCooldownMinutes = 7 * 24 * 60;

    public const int MaximumDays = 365;

    /// <summary>For a kind that takes a number of days (<see cref="AlertKinds.TakesDays"/>): the rule's own; null uses the kind's default.</summary>
    public int? Days { get; init; }

    /// <summary>The number of days the rule works with; null when it has none of its own and its kind has no fixed default.</summary>
    public int? EffectiveDays => Days ?? AlertKinds.DefaultDays(Kind);

    /// <summary>Whether the file has an entry for this kind.</summary>
    public bool Written { get; init; }

    /// <summary>The rule of a kind nobody has set: off, feed only.</summary>
    public static AlertRule Default(string kind) => new(kind, false, null, [], DefaultCooldownMinutes, null);

    public long Version => Written ? Hash() : 0;

    private long Hash()
    {
        var text = string.Join("\n", Kind, Enabled ? "1" : "0", Channel ?? "", string.Join(",", Recipients), CooldownMinutes.ToString(CultureInfo.InvariantCulture), ReleaseChannel ?? "");
        if (Days is { } days) text += "\n" + days.ToString(CultureInfo.InvariantCulture);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Math.Max(1, BitConverter.ToInt64(bytes, 0) & 0x001F_FFFF_FFFF_FFFF);   // positive and exact in a JavaScript number
    }
}

/// <summary>Where the alert service reads the rules on each pass: the console's <c>alerts.yml</c>, or a fixed list in a test.</summary>
public interface IAlertRules
{
    /// <summary>The rule of every kind of <see cref="AlertKinds.All"/>; a kind nobody set is off.</summary>
    IReadOnlyList<AlertRule> Rules();
}

/// <summary>What reading <c>alerts.yml</c> gave: the rule of every kind, or the problem that stops it being read (the file, the line and what is wrong).</summary>
public sealed record AlertRulesResult(IReadOnlyList<AlertRule>? Rules, string? Problem)
{
    public bool Ok => Problem is null;
}

/// <summary>
/// The strict reader and the writer of <c>alerts/1</c>, the console's <c>alerts.yml</c> in its configuration repository: the rule of each alert kind.
/// <code>
/// alerts: 1
/// rules:
///   failed-run:
///     enabled: true
///     channel: ops-mail                     # a delivery channel; left out: the notification feed only
///     recipients: [ana@example.com]         # needs a channel; a webhook channel ignores them
///     cooldown_minutes: 30                  # 1 to 10080; 60 when left out
///     release_channel: test                 # the release channel the message is written in; prod when left out
///   late-data: { enabled: false }
/// </code>
/// A kind with no entry is off. An unknown key or kind, a recipient that is not an address, recipients without a channel and a cool-down out of range fail naming the file and the line.
/// </summary>
public static class AlertRulesFile
{
    public const string Kind = "alerts";
    public const int Version = 1;
    public const string FileName = "alerts.yml";

    private static readonly string[] RuleKeys = ["enabled", "channel", "recipients", "cooldown_minutes", "release_channel", "days"];

    /// <summary>Reads the file's text; an empty file, or none (null), sets no rule: every kind is off.</summary>
    public static AlertRulesResult Load(string? text, string file)
    {
        if (string.IsNullOrWhiteSpace(text)) return new(Complete([]), null);
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(text.TrimStart('\uFEFF'), file, diagnostics);
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error) return new(null, $"{file}, line {error.Line}: the file is not valid YAML ({error.Message}).");
        if (root is null) return new(Complete([]), null);
        if (root is not YamlMapping map) return new(null, $"{file}: the file is a set of settings (alerts, rules).");
        if (map.GetEntry(Kind) is not { Value: YamlScalar { Value: var number } } format) return new(null, $"{file}: the file starts with `{Kind}: {Version}`, the number of its format.");
        if (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version != Version)
            return new(null, $"{file}, line {format.Key.Line}: the file is in format {number} of {Kind}, and this program reads format {Version}{(version > Version ? "; upgrade this program, the file was written by a newer version" : "")}.");
        var rules = new List<AlertRule>();
        foreach (var entry in map.Entries)
        {
            if (entry.Key.Value == Kind) continue;
            if (entry.Key.Value != "rules") return new(null, $"{file}, line {entry.Key.Line}: '{entry.Key.Value}' is not a setting of the alerts (alerts, rules).");
            if (entry.Value is YamlScalar { Value.Length: 0, Quoted: false }) continue;
            if (entry.Value is not YamlMapping kinds) return new(null, $"{file}, line {entry.Key.Line}: rules is a set of alert kinds ({string.Join(", ", AlertKinds.All)}).");
            foreach (var k in kinds.Entries)
            {
                var (rule, problem) = Rule(k, file);
                if (problem is not null) return new(null, problem);
                rules.Add(rule!);
            }
        }

        return new(Complete(rules), null);
    }

    private static IReadOnlyList<AlertRule> Complete(IReadOnlyList<AlertRule> written) =>
        [.. AlertKinds.All.Select(k => written.FirstOrDefault(r => r.Kind == k) ?? AlertRule.Default(k))];

    private static (AlertRule? Rule, string? Problem) Rule(YamlEntry entry, string file)
    {
        var kind = entry.Key.Value;
        var at = $"{file}, line {entry.Key.Line}";
        if (!AlertKinds.All.Contains(kind)) return (null, $"{at}: '{kind}' is not a kind of alert ({string.Join(", ", AlertKinds.All)}).");
        if (entry.Value is not YamlMapping map) return (null, $"{at}: the rule of {kind} is a set of settings ({string.Join(", ", RuleKeys)}).");
        bool enabled = false;
        string? channel = null, release = null;
        var recipients = new List<string>();
        var cooldown = AlertRule.DefaultCooldownMinutes;
        int? days = null;
        foreach (var e in map.Entries)
        {
            var line = $"{file}, line {e.Key.Line}";
            switch (e.Key.Value)
            {
                case "enabled":
                    if (e.Value is not YamlScalar { Quoted: false, Value: "true" or "false" } b) return (null, $"{line}: enabled is true or false.");
                    enabled = b.Value == "true";
                    break;
                case "channel":
                    if (e.Value is not YamlScalar { Value.Length: > 0 } c) return (null, $"{line}: channel is the name of a delivery channel.");
                    channel = c.Value;
                    break;
                case "release_channel":
                    if (e.Value is not YamlScalar { Value.Length: > 0 } r) return (null, $"{line}: release_channel is the name of a release channel (prod, test, dev).");
                    release = r.Value;
                    break;
                case "recipients":
                    if (e.Value is not YamlSequence items) return (null, $"{line}: recipients is a list of email addresses.");
                    foreach (var item in items.Items)
                    {
                        if (item is not YamlScalar { Value: var address } || !IsAddress(address)) return (null, $"{line}: '{(item as YamlScalar)?.Value}' is not an email address.");
                        if (!recipients.Contains(address, StringComparer.OrdinalIgnoreCase)) recipients.Add(address);
                    }

                    break;
                case "cooldown_minutes":
                    if (e.Value is not YamlScalar { Value: var text } || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out cooldown)
                        || cooldown is < AlertRule.MinimumCooldownMinutes or > AlertRule.MaximumCooldownMinutes)
                        return (null, $"{line}: cooldown_minutes is a whole number of minutes, from {AlertRule.MinimumCooldownMinutes} to {AlertRule.MaximumCooldownMinutes} (7 days).");
                    break;
                case "days":
                    if (!AlertKinds.TakesDays(kind)) return (null, $"{line}: days is a setting of {string.Join(" and ", AlertKinds.All.Where(AlertKinds.TakesDays))}.");
                    if (e.Value is not YamlScalar { Value: var count } || !int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed is < 1 or > AlertRule.MaximumDays)
                        return (null, $"{line}: days is a whole number of days, from 1 to {AlertRule.MaximumDays}.");
                    days = parsed;
                    break;
                default:
                    return (null, $"{line}: '{e.Key.Value}' is not a setting of an alert rule ({string.Join(", ", RuleKeys)}).");
            }
        }

        if (recipients.Count > 0 && channel is null) return (null, $"{at}: the rule of {kind} has recipients and no channel; with no channel the alert is shown in the notification feed only.");
        return (new AlertRule(kind, enabled, channel, recipients, cooldown, release) { Written = true, Days = days }, null);
    }

    /// <summary>Whether a recipient is an email address.</summary>
    public static bool IsAddress(string text) => text.Contains('@', StringComparison.Ordinal) && !text.Any(char.IsWhiteSpace) && System.Net.Mail.MailAddress.TryCreate(text, out _);

    /// <summary>The file for these rules, the kinds with an entry only.</summary>
    public static string Write(IEnumerable<AlertRule> rules)
    {
        var text = new StringBuilder();
        text.Append("# The alerts the console sends by itself: each kind on or off, the delivery channel and recipients, the cool-down and the release channel.\n");
        text.Append("# A kind with no entry is off. The console's Delivery page, Alerts, edits this file.\n");
        text.Append(CultureInfo.InvariantCulture, $"{Kind}: {Version}\n");
        var written = rules.Where(r => r.Written).ToList();
        if (written.Count == 0) return text.Append("rules: {}\n").ToString();
        text.Append("rules:\n");
        foreach (var rule in written) text.Append("  ").Append(YamlText.Scalar(rule.Kind)).Append(": ").Append(Flow(rule)).Append('\n');
        return text.ToString();
    }

    /// <summary>A rule as one flow mapping, the values it does not leave to their defaults.</summary>
    public static string Flow(AlertRule rule)
    {
        var parts = new List<string> { $"enabled: {(rule.Enabled ? "true" : "false")}" };
        if (rule.Channel is not null) parts.Add("channel: " + YamlText.FlowScalar(rule.Channel));
        if (rule.Recipients.Count > 0) parts.Add("recipients: [" + string.Join(", ", rule.Recipients.Select(YamlText.FlowScalar)) + "]");
        parts.Add(string.Create(CultureInfo.InvariantCulture, $"cooldown_minutes: {rule.CooldownMinutes}"));
        if (rule.ReleaseChannel is not null) parts.Add("release_channel: " + YamlText.FlowScalar(rule.ReleaseChannel));
        if (rule.Days is { } days) parts.Add(string.Create(CultureInfo.InvariantCulture, $"days: {days}"));
        return "{ " + string.Join(", ", parts) + " }";
    }

    /// <summary>
    /// The file's text with one rule set: the kind's entry is replaced in place, so the other entries and the comments stay; a file that cannot be edited in place is written whole.
    /// Throws <see cref="ArgumentException"/> for a rule the reader would refuse.
    /// </summary>
    public static string With(string? text, AlertRule rule, string file)
    {
        if (!AlertKinds.All.Contains(rule.Kind)) throw new ArgumentException($"'{rule.Kind}' is not a kind of alert ({string.Join(", ", AlertKinds.All)}).", nameof(rule));
        if (rule.CooldownMinutes is < AlertRule.MinimumCooldownMinutes or > AlertRule.MaximumCooldownMinutes)
            throw new ArgumentException($"The cool-down is from {AlertRule.MinimumCooldownMinutes} minute to 7 days.", nameof(rule));
        if (rule.Days is not null && (!AlertKinds.TakesDays(rule.Kind) || rule.Days is < 1 or > AlertRule.MaximumDays))
            throw new ArgumentException($"A number of days, from 1 to {AlertRule.MaximumDays}, is a setting of {string.Join(" and ", AlertKinds.All.Where(AlertKinds.TakesDays))}.", nameof(rule));
        var written = rule with { Written = true };
        var before = Load(text, file);
        if (!before.Ok) throw new InvalidOperationException(before.Problem);
        if (!string.IsNullOrWhiteSpace(text))
        {
            var path = $"rules.{rule.Kind}";
            var removed = before.Rules!.Single(r => r.Kind == rule.Kind).Written ? YamlEditor.Remove(text, path, file).Text : text;
            if (removed is not null && YamlEditor.Set(removed, path, YamlValue.Raw(Flow(written)), file).Text is { } edited
                && Load(edited, file) is { Ok: true } read && read.Rules!.Single(r => r.Kind == rule.Kind).Version == written.Version)
                return edited;
        }

        var whole = Write(before.Rules!.Select(r => r.Kind == rule.Kind ? written : r));
        var check = Load(whole, file);
        if (!check.Ok) throw new ArgumentException(check.Problem, nameof(rule));
        return whole;
    }
}
