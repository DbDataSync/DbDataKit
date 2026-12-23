using System.Text.Json.Nodes;
using DbDataKit.Lineage;
using DbDataKit.Sync.Core.Lineage;
using DbDataKit.Sync.Drivers.Descriptor;
using DbDataKit.Sync.Libraries;
using DbDataSync.Libraries;

namespace DbDataKit.Authoring.Server;

/// <summary>What a library install of a sync draft asks for: one or more packages at one version, or one catalog id (<c>mysql-connector</c>) that stands for its package.</summary>
public sealed record SyncLibraryInstall(IReadOnlyList<string> Packages, string Version, string? Id = null, string? FactoryType = null);

/// <summary>What a driver install of a sync draft asks for: a descriptor (<see cref="Library"/> or a ready-made <see cref="Template"/>) or, with <see cref="Package"/> and <see cref="DriverType"/>, a compiled driver.</summary>
public sealed record SyncDriverInstall(string Id, string Version, string? Library = null, string? Template = null, string? DisplayName = null, string? FactoryType = null, string? Package = null, string? DriverType = null);

/// <summary>Which lineage question: the whole graph (of one kind of node when <see cref="Kind"/> is set), or what a node feeds (<c>impact</c>) or what feeds it (<c>provenance</c>).</summary>
public sealed record SyncLineageQuestion(string Verb, string? Node = null, string? Kind = null, int? Depth = null);

/// <summary>
/// The libraries, drivers and lineage of a Sync draft, done in this process with Sync's own code. Installing restores packages into the draft
/// (<c>libraries/&lt;id&gt;/</c>, <c>drivers/&lt;id&gt;/</c>; the stores, <c>lib/</c>, are not tracked) and loads none of them; the lineage reads the draft's
/// configuration with a secret store that holds nothing. Checking that a library works against a real connection opens that connection with its login,
/// so it is never done here: it is the set's task <c>library-validate</c> on a Runner.
/// </summary>
public interface ISyncRepositoryTools
{
    Task<DraftToolResult> LibrariesAsync(string root, CancellationToken cancellationToken);
    Task<DraftToolResult> InstallLibraryAsync(string root, SyncLibraryInstall request, CancellationToken cancellationToken);

    /// <summary>Restores the store of one library, or of all when <paramref name="id"/> is null.</summary>
    Task<DraftToolResult> SyncLibrariesAsync(string root, string? id, CancellationToken cancellationToken);
    Task<DraftToolResult> UninstallLibraryAsync(string root, string id, CancellationToken cancellationToken);
    Task<DraftToolResult> DriversAsync(string root, CancellationToken cancellationToken);
    Task<DraftToolResult> InstallDriverAsync(string root, SyncDriverInstall request, CancellationToken cancellationToken);
    Task<DraftToolResult> UninstallDriverAsync(string root, string id, CancellationToken cancellationToken);
    Task<DraftToolResult> LineageAsync(string root, SyncLineageQuestion question, CancellationToken cancellationToken);
}

public sealed partial class SyncProjectKind : ISyncRepositoryTools
{
    /// <summary>A library as the answer lists it: a screen shows whether its store is restored and why its file could not be read.</summary>
    private static object LibraryAnswer(RepositoryLibrary l) => new { id = l.Id, factory_type = l.FactoryType, packages = l.Packages, restored = l.Restored, problem = l.Problem };

    public Task<DraftToolResult> LibrariesAsync(string root, CancellationToken cancellationToken) =>
        Task.FromResult(Answer(root, new { libraries = RepositoryLibraries.List(root).Select(LibraryAnswer) }));

    public async Task<DraftToolResult> InstallLibraryAsync(string root, SyncLibraryInstall request, CancellationToken cancellationToken)
    {
        try
        {
            var result = await RepositoryLibraries.InstallAsync(root, request.Packages, request.Version, request.Id, request.FactoryType, source: settings.NuGetSource, cancellationToken: cancellationToken, httpHandler: settings.NuGetHandler);
            return Answer(root, new
            {
                library = result.Manifest.Id, factory_type = result.Manifest.FactoryType, packages = result.Manifest.Packages,
                from_cache = result.Outcome == LibraryInstaller.LibraryInstallOutcome.InstalledFromCache,
            });
        }
        catch (RepositoryRequestException ex) { return Refused(root, ex.Message); }
    }

    public async Task<DraftToolResult> SyncLibrariesAsync(string root, string? id, CancellationToken cancellationToken)
    {
        try { return Answer(root, new { restored = await RepositoryLibraries.SyncAsync(root, id, cancellationToken, settings.NuGetHandler) }); }
        catch (RepositoryRequestException ex) { return Refused(root, ex.Message); }
    }

    public Task<DraftToolResult> UninstallLibraryAsync(string root, string id, CancellationToken cancellationToken)
    {
        try
        {
            RepositoryLibraries.Uninstall(root, id);
            return Task.FromResult(Answer(root, new { uninstalled = id }));
        }
        catch (RepositoryRequestException ex) { return Task.FromResult(Refused(root, ex.Message)); }
    }

    public Task<DraftToolResult> DriversAsync(string root, CancellationToken cancellationToken) =>
        Task.FromResult(Answer(root, new
        {
            drivers = RepositoryDrivers.List(root).Select(d => new { id = d.Id, kind = d.Kind, display_name = d.DisplayName, library = d.Library, packages = d.Packages, problem = d.Problem }),
            templates = KnownDrivers.All.Select(t => new { id = t.Id, display_name = t.DisplayName, description = t.Description, library = t.BoundLibraryId }),
        }));

    public async Task<DraftToolResult> InstallDriverAsync(string root, SyncDriverInstall request, CancellationToken cancellationToken)
    {
        try
        {
            var result = request.Package is not null || request.DriverType is not null
                ? request.Package is null || request.DriverType is null
                    ? throw new RepositoryRequestException("A compiled driver names both its package and its driver type.")
                    : await RepositoryDrivers.InstallCompiledAsync(root, request.Id, new PackageRef(request.Package, request.Version), request.DriverType, settings.NuGetSource, cancellationToken, settings.NuGetHandler)
                : await RepositoryDrivers.InstallDescriptorAsync(root, request.Id, request.Library, request.Version, request.Template, request.DisplayName, request.FactoryType, settings.NuGetSource, cancellationToken, settings.NuGetHandler);
            return Answer(root, new { driver = result.Id, kind = result.Kind, file = result.File, library = result.Library, library_reused = result.LibraryReused });
        }
        catch (RepositoryRequestException ex) { return Refused(root, ex.Message); }
    }

    public Task<DraftToolResult> UninstallDriverAsync(string root, string id, CancellationToken cancellationToken)
    {
        try
        {
            RepositoryDrivers.Uninstall(root, id);
            return Task.FromResult(Answer(root, new { uninstalled = id }));
        }
        catch (RepositoryRequestException ex) { return Task.FromResult(Refused(root, ex.Message)); }
    }

    public Task<DraftToolResult> LineageAsync(string root, SyncLineageQuestion question, CancellationToken cancellationToken)
    {
        var problems = new List<string>();
        var (replications, connections) = SyncLineage.Load(Repository(root), problems);
        var graph = SyncLineage.Design(replications, connections, problems);
        var depth = question.Depth ?? LineageQueries.DefaultDepth;
        if (depth < 1) return Task.FromResult(Refused(root, "The depth is a whole number from 1."));
        var warnings = problems.Select(p => new ProjectDiagnostic("warning", "DBD-WS-SYNC-LINEAGE", p.Replace(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar), ".", StringComparison.Ordinal))).ToList();

        JsonObject data;
        switch (question.Verb)
        {
            case "graph":
                NodeKind? kind = null;
                if (question.Kind is { } text)
                {
                    if (!Enum.TryParse<NodeKind>(text, ignoreCase: true, out var k) || !Enum.IsDefined(k))
                        return Task.FromResult(Refused(root, $"'{text}' is not a kind of node. The kinds are: {string.Join(", ", Enum.GetNames<NodeKind>().Select(n => n.ToLowerInvariant()))}."));
                    kind = k;
                }
                var nodes = graph.Nodes.Where(n => kind is null || n.Kind == kind).OrderBy(n => n.Id, StringComparer.Ordinal).ToList();
                var ids = nodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
                data = new JsonObject
                {
                    ["nodes"] = new JsonArray([.. nodes.Select(n => (JsonNode?)new JsonObject { ["id"] = n.Id, ["kind"] = Lower(n.Kind), ["name"] = n.Name, ["unknown_upstream"] = n.UnknownUpstream })]),
                    ["edges"] = new JsonArray([.. graph.Edges.Where(e => ids.Contains(e.From) && ids.Contains(e.To)).Select(Edge)]),
                    ["fingerprint"] = graph.Fingerprint(),
                };
                break;
            case "impact" or "provenance":
                if (question.Node is not { } id) return Task.FromResult(Refused(root, $"Name the node whose {question.Verb} to follow."));
                if (graph.Node(id) is null) return Task.FromResult(Refused(root, $"The lineage of the draft has no node '{id}'."));
                var slice = question.Verb == "impact" ? graph.Impact(id, depth) : graph.Provenance(id, depth);
                data = new JsonObject
                {
                    ["start"] = slice.Start.Id,
                    ["reached"] = new JsonArray([.. slice.Reached.Select(r => (JsonNode?)new JsonObject { ["id"] = r.Node.Id, ["kind"] = Lower(r.Node.Kind), ["name"] = r.Node.Name, ["depth"] = r.Depth })]),
                    ["edges"] = new JsonArray([.. slice.Edges.Select(Edge)]),
                    ["gaps"] = new JsonArray([.. slice.Gaps.Select(n => (JsonNode?)n.Id)]),
                    ["truncated"] = slice.Truncated,
                };
                break;
            default:
                return Task.FromResult(Refused(root, "The lineage questions are graph, impact and provenance."));
        }
        return Task.FromResult(new DraftToolResult(true, warnings, data));

        static string Lower<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();
        static JsonNode? Edge(LineageEdge e)
        {
            var edge = new JsonObject { ["from"] = e.From, ["to"] = e.To, ["kind"] = Lower(e.Kind), ["granularity"] = Lower(e.Granularity), ["confidence"] = Lower(e.Confidence) };
            if (e.Detail is not null) edge["detail"] = e.Detail;
            return edge;
        }
    }
}
