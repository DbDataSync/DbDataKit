using System.Text.RegularExpressions;

namespace DbDataKit.Recovery.Tests;

/// <summary>
/// The kinds of key and certificate are defined once: the console's Keys and certificates screen shows <see cref="RecoveryKeys.All"/>, and
/// <c>docs/configuration.md</c> carries the same texts, word for word, as the bullets of each kind's section.
/// </summary>
public sealed partial class RecoveryKeysTests
{
    private static string Docs()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "DbDataKit.slnx"))) folder = folder.Parent;
        Assert.NotNull(folder);
        return File.ReadAllText(Path.Combine(folder.FullName, "docs", "configuration.md")).ReplaceLineEndings("\n");
    }

    [GeneratedRegex(@"^- \*\*([^*]+):\*\*\s*(.*)$")]
    private static partial Regex Bullet();

    /// <summary>
    /// The bullets of each section under "Keys, key rings and certificates": a bullet's lines joined by spaces, an item of a list under it on a line of its
    /// own starting <c>- </c>, as the definitions write them.
    /// </summary>
    private static Dictionary<string, Dictionary<string, string>> Sections()
    {
        var docs = Docs();
        var start = docs.IndexOf("## Keys, key rings and certificates\n", StringComparison.Ordinal);
        Assert.True(start >= 0, "docs/configuration.md has no section 'Keys, key rings and certificates'");
        var end = docs.IndexOf("\n## ", start + 3, StringComparison.Ordinal);
        var sections = new Dictionary<string, Dictionary<string, string>>();
        Dictionary<string, string>? fields = null;
        string? label = null;
        var lines = new List<string>();
        void Flush()
        {
            if (fields is not null && label is not null) fields[label] = string.Join("\n", lines);
            label = null;
            lines = [];
        }

        foreach (var line in docs[start..(end < 0 ? docs.Length : end)].Split('\n'))
        {
            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                Flush();
                sections[line[4..].Trim()] = fields = [];
                continue;
            }
            var bullet = Bullet().Match(line);
            if (bullet.Success)
            {
                Flush();
                label = bullet.Groups[1].Value;
                if (bullet.Groups[2].Value.Length > 0) lines.Add(bullet.Groups[2].Value);
                continue;
            }
            if (label is null) continue;
            if (line.Trim().Length == 0 || !line.StartsWith(' ')) { Flush(); continue; }
            if (line.StartsWith("  - ", StringComparison.Ordinal)) lines.Add("- " + line[4..]);
            else if (lines.Count > 0) lines[^1] += " " + line.Trim();
            else lines.Add(line.Trim());
        }
        Flush();
        return sections;
    }

    [Fact]
    public void The_docs_carry_each_kind_s_texts_word_for_word()
    {
        var sections = Sections();
        foreach (var kind in RecoveryKeys.All)
        {
            Assert.True(sections.TryGetValue(kind.Title, out var fields), $"docs/configuration.md has no section '{kind.Title}'");
            Assert.Equal(kind.Protects, fields["Protects"]);
            Assert.Equal(kind.Kept, fields["Kept"]);
            Assert.Equal(kind.Made, fields["Made"]);
            Assert.Equal(kind.Rotates, fields.GetValueOrDefault("Rotates"));
            Assert.Equal(kind.Expires, fields.GetValueOrDefault("Expires"));
            Assert.Equal(kind.Lost, fields.GetValueOrDefault("Lost") ?? fields["Lost, or renewed"]);
        }
        // every section with bullets is a kind; Passkeys is prose
        Assert.Equal(sections.Where(s => s.Value.Count > 0).Select(s => s.Key), RecoveryKeys.All.Select(k => k.Title));
    }

    [Fact]
    public void Each_kind_has_an_id_of_its_own()
    {
        Assert.Equal(RecoveryKeys.All.Count, RecoveryKeys.All.Select(k => k.Id).Distinct().Count());
        Assert.Equal("The host's master key", RecoveryKeys.Find(RecoveryKeys.HostMasterKey)!.Title);
        Assert.Equal(RecoveryConfigKinds.All.Count, RecoveryConfigKinds.All.Select(k => k.Id).Distinct().Count());
        Assert.True(RecoveryConfigKinds.Find(RecoveryConfigKinds.ConfigCopy)!.Central);
    }
}
