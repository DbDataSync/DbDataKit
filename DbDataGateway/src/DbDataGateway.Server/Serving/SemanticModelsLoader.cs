using DbDataKit.Semantic;
using DbDataKit.Serving.Semantic;
using DbDataKit.OdbcProxy;
using DbDataKit.Semantic.Ssas;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Secrets;

namespace DbDataGateway.Server.Serving;

/// <summary>
/// Reads the catalogs the <c>Semantic</c> section names, when the server starts: a catalog that does not load stops the start and names its file. The published models are the group's, in its state, and are served by
/// <see cref="PublishedSemanticModels"/> as the definition follower hands them over (a configured name wins).
/// </summary>
public static class SemanticModelsLoader
{
    /// <param name="proxyClient">This Gateway's suite client, which presents its suite certificate to the ODBC proxy a model's Analysis Services connection names (<c>proxy=winsrv01;source=budget</c>);
    /// the proxy reads the source when the console's policy lets the Gateway's group read it. Null: the Gateway has not joined, and such a connection cannot be read.</param>
    /// <param name="proxies">The joined proxies of the policy this Gateway holds, where a model's connection finds the proxy it names; null when it holds none.</param>
    public static SemanticModels Load(GatewayOptions options, string dataDirectory, SecretsRuntime? secrets = null, Action<string>? warn = null, Func<DbDataKit.Trust.SuiteClient?>? proxyClient = null,
        Func<IReadOnlyList<DbDataKit.Trust.JoinedProxy>?>? proxies = null)
    {
        DbDataKit.Semantic.Sandbox.Limits = options.Semantic.Combine.ToLimits();
        var models = new SemanticModels
        {
            Level = options.Semantic.Level,
            // The connection string is read when a query needs it, so a rotated secret is used without a restart
            SsasExecutor = (model, source, fallback) =>
            {
                if (model.Ssas is null || !model.Ssas.TryGetValue(source, out var connection))
                    throw new InvalidOperationException($"Model '{model.Name}' has no Analysis Services connection for source '{source}'.");
                var resolved = secrets?.ResolveConnectionString($"Semantic.Ssas.{source}", connection, "ssas") ?? connection;
                // a connection that names a proxy is read through the proxy, which runs the queries with ADOMD.NET on its Windows machine
                if (OdbcProxyTarget.IsProxy(resolved))
                    return new ProxySsasExecutor(ProxyTarget(model.Name, source, resolved), () => proxyClient?.Invoke(), () => proxies?.Invoke(), fallback);
                return new SsasExecutor(resolved, fallback);
            },
        };
        foreach (var entry in options.Semantic.Models)
        {
            var path = Path.GetFullPath(entry.Catalog, dataDirectory);
            try
            {
                var catalog = Catalog.Load(path);
                CheckProxyTargets(catalog.Name, entry.Ssas);
                models.Add(catalog, entry.Sources, entry.Ssas);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"Semantic model '{path}' cannot be loaded: {ex.Message}", ex);
            }
        }
        return models;
    }

    /// <summary>
    /// Applies a changed configuration to the models in service: each configured catalog is read again and, if it loads, replaces the one serving; one that does not load is reported and the old one keeps serving.
    /// A model no longer configured stops being served unless a published model has its name. Returns the configured names, to hand back as <paramref name="previous"/> on the next change.
    /// </summary>
    public static IReadOnlySet<string> Reload(SemanticModels models, GatewayOptions options, string dataDirectory, IReadOnlySet<string> previous, Action<string> warn, PublishedSemanticModels? published = null)
    {
        DbDataKit.Semantic.Sandbox.Limits = options.Semantic.Combine.ToLimits();
        var configured = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allLoaded = true;
        foreach (var entry in options.Semantic.Models)
        {
            var path = Path.GetFullPath(entry.Catalog, dataDirectory);
            try
            {
                var catalog = Catalog.Load(path);
                CheckProxyTargets(catalog.Name, entry.Ssas);
                var model = new SemanticModel(catalog, entry.Sources, entry.Ssas);
                models.Set(model);
                configured.Add(model.Name);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                allLoaded = false;
                warn($"Semantic model '{path}' cannot be loaded, so the model being served stays: {ex.Message}");
            }
        }
        // a catalog that failed has no name to match, so nothing is taken out of service on a reload with a failure in it
        if (!allLoaded) configured.UnionWith(previous);
        else foreach (var gone in previous.Where(n => !configured.Contains(n))) models.Remove(gone);
        // a published model whose name a configured one held is served once the configured one has gone
        published?.Refresh();
        return configured;
    }

    /// <summary>
    /// The joined proxy and source a model's Analysis Services connection names; a connection in the earlier form (the proxy's address, its group or the pin of its certificate) is refused
    /// naming the model, the source and the key.
    /// Design: docs/odbc-proxy.md#analysis-services-through-the-proxy
    /// </summary>
    public static OdbcProxyTarget ProxyTarget(string model, string source, string connection)
    {
        try { return OdbcProxyTarget.Parse(connection); }
        catch (FormatException ex)
        {
            throw new InvalidOperationException($"The model '{model}' reads its Analysis Services source '{source}' through an ODBC proxy, and its connection does not read: {ex.Message}", ex);
        }
    }

    /// <summary>Checks the proxy connections written out in a model's configuration when it loads (one kept as a secret is checked when a query reads it).</summary>
    private static void CheckProxyTargets(string model, IReadOnlyDictionary<string, string>? ssas)
    {
        foreach (var (source, connection) in ssas ?? new Dictionary<string, string>())
            if (OdbcProxyTarget.IsProxy(connection)) ProxyTarget(model, source, connection);
    }
}
