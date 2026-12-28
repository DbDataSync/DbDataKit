using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DbDataKit.Failures.Analyzers
{
    /// <summary>
    /// Exceptions are handled at the edges. An edge is a member marked <c>[FailureEdge("what it guards")]</c>: the point just before an exception would end
    /// a request, a run, a step or a background loop, or reach a person. There a catch may log the exception and build a person's answer, through
    /// <c>FailureLog</c>. Every other catch hands the exception on (a <c>throw</c>, which rethrows or wraps it with the caught exception inside, or
    /// <c>SetException</c> on the task a caller awaits) or says why it carries on, with a comment that starts <c>recovery:</c> or <c>retry:</c>, inside it
    /// or just above it. A catch of a cancellation that a token asked for (<c>catch (OperationCanceledException) when (stop.IsCancellationRequested)</c>)
    /// is the stop of the work, not a failure, and passes. A catch that only logs, swallows the exception, returns a default or builds a person's answer anywhere else is refused.
    /// <para>
    /// The files that held refused catches when the rule was added are listed with their counts in <c>Shared/build/failure_edges_baseline.txt</c>, which every
    /// product project gives the compiler: a listed file may hold up to its count, and a file with fewer is refused too, so the list only shrinks.
    /// </para>
    /// Design: docs/error-handling.md#exceptions-are-handled-at-the-edges
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class FailureEdgeAnalyzer : DiagnosticAnalyzer
    {
        public const string InnerCatchId = "DBKF001";
        public const string PathOutsideEdgeId = "DBKF002";
        public const string DetailOutsidePathId = "DBKF003";
        public const string BaselineId = "DBKF004";

        /// <summary>The name of the list of files the rule tolerates, among the compiler's additional files.</summary>
        public const string BaselineFileName = "failure_edges_baseline.txt";

        private const string FailuresNamespace = "DbDataKit.Failures";

        private static readonly Regex Marker = new Regex(@"^(//|/\*)\s*(recovery|retry):", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly DiagnosticDescriptor InnerCatch = new DiagnosticDescriptor(
            InnerCatchId,
            "A catch away from an edge neither hands the exception on nor says why it carries on",
            "This catch is not in a [FailureEdge] member: rethrow, wrap the caught exception as the inner exception, or say why it carries on with a comment starting 'recovery:' or 'retry:'",
            "DbDataKit.Failures",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            description: "Exceptions are handled at the edges, through FailureLog. An inner catch only recovers, retries or adds context.");

        private static readonly DiagnosticDescriptor PathOutsideEdge = new DiagnosticDescriptor(
            PathOutsideEdgeId,
            "FailureLog is used outside an edge",
            "FailureLog.{0} is called in a member that is not marked [FailureEdge(\"...\")]: mark the edge with what it guards, or let the exception reach one",
            "DbDataKit.Failures",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor DetailOutsidePath = new DiagnosticDescriptor(
            DetailOutsidePathId,
            "A failure's detail is made outside the failure path",
            "FailureDetail.From is called outside DbDataKit.Failures: use FailureLog.Fail at the edge (FailureLog.Detail in a process with no log of its own)",
            "DbDataKit.Failures",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor Baseline = new DiagnosticDescriptor(
            BaselineId,
            "The list of tolerated catches is out of date",
            "{0}",
            "DbDataKit.Failures",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(InnerCatch, PathOutsideEdge, DetailOutsidePath, Baseline);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(start =>
            {
                var baseline = ReadBaseline(start.Options.AdditionalFiles, start.CancellationToken);
                var inPath = start.Compilation.AssemblyName == FailuresNamespace;
                start.RegisterSemanticModelAction(c => Analyze(c, baseline, inPath));
            });
        }

        private sealed class Tolerated
        {
            public Tolerated(string root, Dictionary<string, int> counts)
            {
                Root = root;
                Counts = counts;
            }

            public string Root { get; }

            public Dictionary<string, int> Counts { get; }
        }

        private static Tolerated ReadBaseline(ImmutableArray<AdditionalText> files, System.Threading.CancellationToken cancel)
        {
            var file = files.FirstOrDefault(f => string.Equals(Path.GetFileName(f.Path), BaselineFileName, StringComparison.OrdinalIgnoreCase));
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            if (file == null) return new Tolerated(null, counts);
            var text = file.GetText(cancel);
            if (text != null)
            {
                foreach (var line in text.Lines)
                {
                    var entry = line.ToString().Trim();
                    if (entry.Length == 0 || entry.StartsWith("#", StringComparison.Ordinal)) continue;
                    var colon = entry.LastIndexOf(':');
                    if (colon <= 0 || !int.TryParse(entry.Substring(colon + 1).Trim(), out var count)) continue;
                    counts[entry.Substring(0, colon).Trim()] = count;
                }
            }
            // the list is in Shared/build/, and its paths are from the root of the repository
            var root = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(file.Path))));
            return new Tolerated(root, counts);
        }

        private static void Analyze(SemanticModelAnalysisContext context, Tolerated tolerated, bool inPath)
        {
            var tree = context.SemanticModel.SyntaxTree;
            var root = tree.GetRoot(context.CancellationToken);
            var found = new List<Diagnostic>();

            foreach (var node in root.DescendantNodes())
            {
                if (node is CatchClauseSyntax clause)
                {
                    if (!HandsOn(clause) && !Marked(clause) && !Stopping(clause) && !InEdge(clause))
                        found.Add(Diagnostic.Create(InnerCatch, clause.CatchKeyword.GetLocation()));
                }
                else if (!inPath && node is InvocationExpressionSyntax invocation && Called(invocation) is string name)
                {
                    if (context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is IMethodSymbol method
                        && method.ContainingType?.ContainingNamespace?.ToDisplayString() == FailuresNamespace)
                    {
                        var type = method.ContainingType.Name;
                        if (type == "FailureLog" && (name == "Fail" || name == "Received" || name == "Detail") && !InEdge(invocation))
                            found.Add(Diagnostic.Create(PathOutsideEdge, invocation.GetLocation(), name));
                        else if (type == "FailureDetail" && name == "From")
                            found.Add(Diagnostic.Create(DetailOutsidePath, invocation.GetLocation()));
                    }
                }
            }

            var path = Relative(tolerated.Root, tree.FilePath);
            var allowed = path != null && tolerated.Counts.TryGetValue(path, out var count) ? count : 0;
            if (found.Count > allowed)
            {
                foreach (var diagnostic in found) context.ReportDiagnostic(diagnostic);
            }
            // a file with code its symbols leave out on this platform (#if) holds a count that differs by platform; only a higher count is refused there
            else if (found.Count < allowed && !root.DescendantTrivia().Any(t => t.IsKind(SyntaxKind.DisabledTextTrivia)))
            {
                context.ReportDiagnostic(Diagnostic.Create(Baseline, Location.Create(tree, default),
                    $"{path} holds {found.Count} refused catches and the list Shared/build/{BaselineFileName} allows {allowed}: lower its count, or delete its line when none are left"));
            }
        }

        private static string Called(InvocationExpressionSyntax invocation)
        {
            switch (invocation.Expression)
            {
                case MemberAccessExpressionSyntax member: return member.Name.Identifier.ValueText;
                case IdentifierNameSyntax identifier: return identifier.Identifier.ValueText;
                case MemberBindingExpressionSyntax binding: return binding.Name.Identifier.ValueText;
                default: return null;
            }
        }

        /// <summary>Whether the catch throws (a rethrow, or a new exception that carries the caught one) or hands the exception to the task a caller awaits.</summary>
        private static bool HandsOn(CatchClauseSyntax clause)
        {
            foreach (var node in clause.Block.DescendantNodes())
            {
                if (node is ThrowStatementSyntax || node is ThrowExpressionSyntax) return true;
                if (node is InvocationExpressionSyntax invocation && Called(invocation) is string name && (name == "SetException" || name == "TrySetException")) return true;
            }
            return false;
        }

        /// <summary>
        /// Whether the catch is the stop of work that was asked to stop: it catches <c>OperationCanceledException</c> or <c>TaskCanceledException</c>
        /// only when a cancellation token says so (<c>when (stop.IsCancellationRequested)</c>). Nothing failed, so there is nothing to hand on.
        /// </summary>
        private static bool Stopping(CatchClauseSyntax clause)
        {
            var type = clause.Declaration?.Type is QualifiedNameSyntax qualified ? qualified.Right.Identifier.ValueText
                : clause.Declaration?.Type is SimpleNameSyntax simple ? simple.Identifier.ValueText : null;
            if (type != "OperationCanceledException" && type != "TaskCanceledException") return false;
            var filter = clause.Filter?.FilterExpression;
            return filter != null && filter.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>().Any(m => m.Name.Identifier.ValueText == "IsCancellationRequested")
                && !(filter is PrefixUnaryExpressionSyntax);
        }

        /// <summary>Whether a comment inside the catch, or just above it, starts with <c>recovery:</c> or <c>retry:</c>.</summary>
        private static bool Marked(CatchClauseSyntax clause)
        {
            foreach (var trivia in clause.CatchKeyword.LeadingTrivia.Concat(clause.DescendantTrivia()))
            {
                if ((trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)) && Marker.IsMatch(trivia.ToString()))
                    return true;
            }
            return false;
        }

        /// <summary>Whether a member, local function or lambda around the node is marked <c>[FailureEdge]</c>.</summary>
        private static bool InEdge(SyntaxNode node)
        {
            for (var current = node.Parent; current != null; current = current.Parent)
            {
                SyntaxList<AttributeListSyntax> lists;
                switch (current)
                {
                    case BaseMethodDeclarationSyntax method: lists = method.AttributeLists; break;
                    case LocalFunctionStatementSyntax local: lists = local.AttributeLists; break;
                    case AccessorDeclarationSyntax accessor: lists = accessor.AttributeLists; break;
                    case PropertyDeclarationSyntax property: lists = property.AttributeLists; break;
                    case LambdaExpressionSyntax lambda: lists = lambda.AttributeLists; break;
                    default: continue;
                }
                foreach (var list in lists)
                    foreach (var attribute in list.Attributes)
                    {
                        var name = attribute.Name is QualifiedNameSyntax qualified ? qualified.Right.Identifier.ValueText
                            : attribute.Name is SimpleNameSyntax simple ? simple.Identifier.ValueText : attribute.Name.ToString();
                        if (name == "FailureEdge" || name == "FailureEdgeAttribute") return true;
                    }
            }
            return false;
        }

        private static string Relative(string root, string file)
        {
            if (root == null || string.IsNullOrEmpty(file)) return null;
            var full = Path.GetFullPath(file);
            var prefix = root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal) ? root : root + Path.DirectorySeparatorChar;
            return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full.Substring(prefix.Length).Replace('\\', '/') : null;
        }
    }
}
