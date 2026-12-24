using System.Collections.Immutable;
using System.Text;
using DbDataKit.Failures.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace DbDataKit.Failures.Tests;

/// <summary>
/// Exceptions are handled at the edges: a catch in a member marked [FailureEdge] may log and answer through FailureLog; every other catch rethrows,
/// wraps or says why it carries on, and the files listed in the baseline may hold up to their count of refused catches and no fewer.
/// </summary>
public sealed class FailureEdgeAnalyzerTests
{
    private const string Header = """
        using System;
        using System.Threading.Tasks;
        using DbDataKit.Failures;
        using Microsoft.Extensions.Logging;

        public sealed class C
        {
            private readonly ILogger log = null!;
            private static void Work() { }
            private static int Read() => 1;

        """;

    private static readonly Lazy<ImmutableArray<MetadataReference>> References = new(() =>
    {
        var trusted = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return [.. trusted.Split(Path.PathSeparator).Where(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))];
    });

    private sealed class Baseline(string path, string text) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text, Encoding.UTF8);
    }

    /// <summary>The analyzer's findings for a class body, compiled as <c>src/C.cs</c> under a root whose baseline is <paramref name="baseline"/>.</summary>
    private static async Task<IReadOnlyList<Diagnostic>> Analyze(string body, string baseline = "", string assembly = "Product")
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "failure-edges");
        var source = Header + body + "\n}\n";
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest), path: System.IO.Path.Combine(root, "src", "C.cs"));
        var compilation = CSharpCompilation.Create(assembly, [tree], References.Value, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        var options = new AnalyzerOptions([new Baseline(System.IO.Path.Combine(root, "Shared", "build", FailureEdgeAnalyzer.BaselineFileName), baseline)]);
        var found = await compilation.WithAnalyzers([new FailureEdgeAnalyzer()], options).GetAnalyzerDiagnosticsAsync();
        return [.. found.OrderBy(d => d.Location.SourceSpan.Start)];
    }

    private static string Ids(IEnumerable<Diagnostic> found) => string.Join(",", found.Select(d => d.Id));

    [Fact]
    public async Task A_catch_that_only_logs_away_from_an_edge_is_refused_with_its_line()
    {
        var found = await Analyze("""
            public void Run()
            {
                try { Work(); }
                catch (Exception ex) { log.LogWarning(ex, "it failed"); }
            }
            """);

        var refused = Assert.Single(found);
        Assert.Equal(FailureEdgeAnalyzer.InnerCatchId, refused.Id);
        Assert.Equal(14, refused.Location.GetLineSpan().StartLinePosition.Line + 1);
    }

    [Theory]
    [InlineData("catch (Exception) { }")]
    [InlineData("catch (Exception) { return; }")]
    [InlineData("catch (InvalidOperationException ex) { Console.WriteLine($\"failure {ex.Message}\"); }")]
    public async Task A_catch_that_swallows_returns_or_answers_away_from_an_edge_is_refused(string handler)
    {
        var found = await Analyze($$"""
            public void Run()
            {
                try { Work(); }
                {{handler}}
            }
            """);

        Assert.Equal(FailureEdgeAnalyzer.InnerCatchId, Ids(found));
    }

    [Theory]
    [InlineData("catch (Exception) { throw; }")]
    [InlineData("catch (Exception ex) { throw new InvalidOperationException(\"reading the orders\", ex); }")]
    [InlineData("catch (FormatException) // recovery: an unreadable number counts as none\n{ }")]
    [InlineData("catch (TimeoutException ex)\n{\n    // retry: the next pass asks again\n    log.LogInformation(ex, \"timed out\");\n}")]
    public async Task A_catch_that_hands_on_or_says_why_it_carries_on_passes(string handler)
    {
        var found = await Analyze($$"""
            public void Run()
            {
                try { Work(); }
                {{handler}}
            }
            """);

        Assert.Empty(found);
    }

    [Theory]
    [InlineData("catch (OperationCanceledException) when (stop.IsCancellationRequested) { }", "")]
    [InlineData("catch (TaskCanceledException) when (stop.IsCancellationRequested) { return; }", "")]
    [InlineData("catch (OperationCanceledException) { }", FailureEdgeAnalyzer.InnerCatchId)]
    [InlineData("catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }", FailureEdgeAnalyzer.InnerCatchId)]
    public async Task Work_that_was_asked_to_stop_is_not_a_failure(string handler, string expected)
    {
        var found = await Analyze($$"""
            public void Run(System.Threading.CancellationToken stop)
            {
                try { Work(); }
                {{handler}}
            }
            """);

        Assert.Equal(expected, Ids(found));
    }

    [Fact]
    public async Task A_task_that_hands_the_exception_to_its_caller_passes()
    {
        var found = await Analyze("""
            public void Run(TaskCompletionSource done)
            {
                try { Work(); done.SetResult(); }
                catch (Exception ex) { done.TrySetException(ex); }
            }
            """);

        Assert.Empty(found);
    }

    [Fact]
    public async Task An_edge_logs_and_answers_through_the_failure_path()
    {
        var found = await Analyze("""
            [FailureEdge("one pass of the sweep")]
            public string Sweep()
            {
                try { Work(); return "done"; }
                catch (Exception ex) { return $"The sweep failed (failure {log.Fail(ex, "the sweep").Id})"; }
            }

            public Func<Task> Loop => [FailureEdge("the loop")] async () =>
            {
                try { await Task.Yield(); }
                catch (Exception ex) { log.Fail(ex, "the loop", level: LogLevel.Warning); }
            };
            """);

        Assert.Empty(found);
    }

    [Fact]
    public async Task The_failure_path_used_away_from_an_edge_is_refused_and_a_detail_is_made_only_by_the_path()
    {
        var found = await Analyze("""
            public void Run(Exception ex)
            {
                log.Fail(ex, "the run");
                _ = FailureDetail.From(ex, "the run");
            }
            """);

        Assert.Equal($"{FailureEdgeAnalyzer.PathOutsideEdgeId},{FailureEdgeAnalyzer.DetailOutsidePathId}", Ids(found));
    }

    [Fact]
    public async Task A_file_in_the_baseline_may_hold_its_count_and_is_refused_above_it_and_below_it()
    {
        const string two = """
            public void Run()
            {
                try { Work(); } catch (Exception) { }
                try { Work(); } catch (Exception) { }
            }
            """;

        Assert.Empty(await Analyze(two, "# the list\nsrc/C.cs: 2\n"));
        Assert.Equal($"{FailureEdgeAnalyzer.InnerCatchId},{FailureEdgeAnalyzer.InnerCatchId}", Ids(await Analyze(two, "src/C.cs: 1\n")));
        var stale = Assert.Single(await Analyze(two, "src/C.cs: 3\n"));
        Assert.Equal(FailureEdgeAnalyzer.BaselineId, stale.Id);
        Assert.Contains("src/C.cs holds 2", stale.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_failure_library_itself_may_make_a_detail()
    {
        Assert.Empty(await Analyze("public FailureDetail Make(Exception ex) => FailureDetail.From(ex, \"the run\");", assembly: "DbDataKit.Failures"));
    }
}
