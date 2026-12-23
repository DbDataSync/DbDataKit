using System.Text.RegularExpressions;
using DbDataBuild.Cli;
using DbDataKit.Build.Core;
using DbDataKit.Build.Models;
using DbDataKit.Build.Sql.Matrix;
using Xunit;
using DbDataKit.Build.Commands;

namespace DbDataBuild.Tests.Unit;

/// <summary>
/// The reference pages in <c>docs/reference/</c> are generated from Build's catalogs. Each committed page must be what the generator writes now; <c>UPDATE_GOLDEN=1</c> writes them. The pages must cover the
/// catalogs: one section per diagnostic code, one row per construct of the matrix and per rewrite, one row per built-in dialect and per field of a profile.
/// </summary>
public sealed class ReferencePagesTests
{
    private static string Folder => Path.Combine(PolyglotBindingTests.RepoRoot(), "docs", ReferencePages.Folder);

    public static IEnumerable<object[]> Pages() => ReferencePages.All().Select(p => new object[] { p.File });

    [Theory]
    [MemberData(nameof(Pages))]
    public void The_committed_page_is_what_the_catalogs_generate(string file)
    {
        var text = ReferencePages.All().Single(p => p.File == file).Text;
        var path = Path.Combine(Folder, file);
        if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(path, text);
        }
        Assert.True(File.Exists(path), $"docs/{ReferencePages.Folder}/{file} is missing: run ReferencePagesTests with UPDATE_GOLDEN=1.");
        Assert.True(File.ReadAllText(path).Replace("\r\n", "\n") == text, $"docs/{ReferencePages.Folder}/{file} differs from what the catalogs generate: run ReferencePagesTests with UPDATE_GOLDEN=1 and commit the page.");
    }

    [Fact]
    public void Every_diagnostic_code_has_one_section_its_link_reaches()
    {
        var headings = Regex.Matches(ReferencePages.Diagnostics(), @"^## (\S+)$", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(DiagnosticCatalog.All.Select(d => d.Code).Order(StringComparer.Ordinal), headings);
        Assert.Equal("reference/diagnostics.md#ddb-104", ReferencePages.PageOf("DDB-104"));
        Assert.All(headings, h => Assert.Equal(h.ToLowerInvariant(), ReferencePages.Anchor(h)));
    }

    [Fact]
    public void The_matrix_page_has_every_construct_and_every_rewrite()
    {
        var page = ReferencePages.Matrix();
        var matrix = MatrixLoader.LoadEmbedded(new List<Diagnostic>());
        Assert.NotEmpty(matrix.Rows);
        Assert.All(matrix.Rows, r => Assert.Contains($"| `{r.Id}` |", page, StringComparison.Ordinal));
        Assert.All(RewriteCatalog.All, r => Assert.Contains($"| `{r.Name}` |", page, StringComparison.Ordinal));
    }

    [Fact]
    public void The_dialects_page_has_every_built_in_dialect_and_every_field()
    {
        var page = ReferencePages.Dialects();
        Assert.NotEmpty(DialectProfiles.BuiltIn);
        Assert.All(DialectProfiles.BuiltIn.Keys, name => Assert.Contains($"| `{name}` |", page, StringComparison.Ordinal));
        Assert.All(HelpDialects.Fields, f => Assert.Contains($"| `{f.Name}` |", page, StringComparison.Ordinal));
    }
}
