using System.Text.Json;
using System.Text.Json.Serialization;

namespace DbDataKit.Containers.Spike;

/// <summary>
/// The result of one part of a check, as it goes into the results folder: <c>&lt;id&gt;.&lt;source&gt;.json</c>, the source being the service, the
/// script on this machine, the second machine or Linux. <c>spike.ps1 collect</c> joins the parts of every check into <c>results.json</c> and
/// <c>results.md</c>. A status is <c>pass</c>, <c>fail</c> (the check ran and what the plan needs did not hold), <c>measured</c> (the check
/// records what it found and passes either way), <c>skipped</c> (with the reason) or <c>error</c> (the check could not run).
/// </summary>
[JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
public sealed class CheckRecord
{
    [JsonConstructor]
    public CheckRecord(string id, string source, string title)
    {
        Id = id;
        Source = source;
        Title = title;
    }

    public string Id { get; }

    public string Source { get; }

    public string Title { get; }

    public string Status { get; set; } = "pass";

    public List<string> Reasons { get; } = [];

    public Dictionary<string, string> Measurements { get; } = new(StringComparer.Ordinal);

    public List<string> Details { get; } = [];

    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;

    public string Machine { get; } = Environment.MachineName;

    [JsonIgnore]
    public bool Passed => Status is "pass" or "measured" or "skipped";

    public CheckRecord Measure(string name, object? value)
    {
        Measurements[name] = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
        return this;
    }

    public CheckRecord Detail(string text)
    {
        Details.Add(text);
        return this;
    }

    /// <summary>Fails the record when <paramref name="holds"/> is false, saying what did not hold; a record that already failed stays failed.</summary>
    public CheckRecord Require(bool holds, string what)
    {
        if (holds) return this;
        if (Status is not "error") Status = "fail";
        Reasons.Add(what);
        return this;
    }

    public CheckRecord Skip(string why)
    {
        Status = "skipped";
        Reasons.Add(why);
        return this;
    }

    public CheckRecord Error(string what, Exception? e = null)
    {
        Status = "error";
        Reasons.Add(e is null ? what : $"{what}: {e.GetType().Name} 0x{e.HResult:X8}: {e.Message}");
        if (e is not null) Details.Add("exception: " + e.ToString().ReplaceLineEndings(" | "));
        return this;
    }

    /// <summary>Marks a record that only records what it found; a failure already recorded is kept.</summary>
    public CheckRecord Measured()
    {
        if (Status == "pass") Status = "measured";
        return this;
    }

    /// <summary>The record a check saved earlier, for a check that runs in phases (before and after a restart), or null.</summary>
    public static CheckRecord? Load(string results, string id, string source)
    {
        var file = Path.Combine(results, $"{id}.{source}.json");
        return File.Exists(file) ? JsonSerializer.Deserialize<CheckRecord>(File.ReadAllText(file), SpikeSettings.Json) : null;
    }

    public string Save(string results)
    {
        Directory.CreateDirectory(results);
        var file = Path.Combine(results, $"{Id}.{Source}.json");
        File.WriteAllText(file, JsonSerializer.Serialize(this, SpikeSettings.Json));
        return file;
    }

    /// <summary>Appends raw output of the check to <c>raw\&lt;id&gt;.txt</c>, which the record's details point at.</summary>
    public void Raw(string results, string heading, string text)
    {
        var folder = Path.Combine(results, "raw");
        Directory.CreateDirectory(folder);
        File.AppendAllText(Path.Combine(folder, $"{Id}.{Source}.txt"), $"== {heading} ({DateTimeOffset.UtcNow:O}){Environment.NewLine}{text}{Environment.NewLine}");
    }
}
