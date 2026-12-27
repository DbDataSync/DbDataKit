using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Apps;
using DbDataKit.Serving;
using DbDataKit.Serving.Semantic;
using DbDataKit.Views;
using DbDataKit.Views.Hosting;
using DbDataGateway.Server.Auth;
using DbDataGateway.Server.Configuration;
using Microsoft.Extensions.Options;

namespace DbDataGateway.Server.Serving;

/// <summary>
/// An app's dashboards and reports rendered by the serving layer (plan 32 DBR13): the apps host checked the app's token and that the manifest lists the file under <c>views</c>, and here the document is read again with the views loader and
/// resolved by <see cref="WidgetResolver"/> through the same core services as a published document, <b>as the person the token names</b> (a user of the identity home; the data sources they may use are the ones their home groups reach,
/// <see cref="HomePrincipals"/>, so an app shows a person what they could ask for themselves, never more). The manifest narrows what a document may read: a widget whose query names a semantic model the manifest does not list under
/// <c>semantic</c>, or a Store entity it does not list with <c>read</c>, refuses the whole document (the publish check says the same, this is the second lock). A custom widget gets the rows of the queries the manifest declares for it
/// (<see cref="ResolverOptions.CustomViews"/>). The answer is the module's <c>rendered-widgets</c> JSON.
/// </summary>
public sealed class GroupAppViews(IServingServices serving, SemanticModels models, HomeCallers homeCallers, IOptionsMonitor<GatewayOptions> options, Func<ViewsApi?>? actions = null) : IAppViews
{
    /// <summary>
    /// An action link of the app's document, through the views module's own checks (<see cref="ViewsApi.RunAppActionAsync"/>) as the person the token names, narrowed to the app: a <c>change</c> only of an entity the manifest
    /// lists with <c>write</c> or <c>change request</c>, a <c>task</c> only of one it lists under <c>runner</c>, refused before the Store or the Runner is asked. The audit names the app (its approval's label, or the instance).
    /// Design: docs/apps.md#tasks-an-app-may-start
    /// </summary>
    public async Task<AppResponse> ActionAsync(AppViewsCall call, AppViewsAction action, CancellationToken cancellationToken)
    {
        if (actions?.Invoke() is not { } api) return Fail(501, "actions_unavailable", "This Gateway runs no actions: list `views` under `modules:` in server.yaml.");
        if (AppViewsRoute.TextOf(call.Instance, call.File) is not { } text) return Fail(404, "not_found", $"This app has no dashboard or report '{call.File}'.");
        var load = ViewsLoader.Load(text, call.File);
        if (load.Document is not { } document)
            return Fail(422, "invalid", $"The document '{call.File}' does not read: {load.Diagnostics.FirstOrDefault()?.Message ?? "it has errors"} (`app validate` lists them).");
        var callers = await homeCallers.GetAsync(cancellationToken).ConfigureAwait(false);
        if (callers.UserOf(call.SubjectId) is not { } user)
            return Fail(403, "denied", "An action is for the people of the identity home; this sign-in is not one of them.");
        var principal = HomePrincipals.Create(callers, user, "app", options.CurrentValue);
        var manifest = call.Instance.Manifest;
        var writes = manifest.Models.SelectMany(m => m.Entities.Where(e => e.Value.HasFlag(DataOperations.Write) || e.Value.HasFlag(DataOperations.ChangeRequest)).Select(e => $"{m.Model}/{e.Key}")).ToList();
        var who = new ViewsPrincipal(new GatewayCaller(principal), new ViewsAppScope(call.App, manifest.SemanticModels, writes, call.Via, manifest.RunnerTasks) { Stores = StoresOf(call.Instance) }, principal.HomeGroups);
        var kind = document.Kind == DbDataKit.Views.ViewKind.Report ? ViewDefinitions.Report : ViewDefinitions.Dashboard;
        var trace = System.Diagnostics.Activity.Current?.TraceId.ToString();
        ViewsAnswer answer;
        if (action.RunId is { } run) answer = await api.AppTaskRunAsync(who, kind, call.File, document, action.Link, run, trace, cancellationToken).ConfigureAwait(false);
        else if (action.Forecast) answer = await api.ForecastAppActionAsync(who, kind, call.File, document, action.Link, trace, cancellationToken).ConfigureAwait(false);
        else
        {
            JsonObject? body;
            try { body = call.Body.Length == 0 ? null : JsonNode.Parse(Encoding.UTF8.GetString(call.Body)) as JsonObject ?? throw new System.Text.Json.JsonException("The body must be a JSON object."); }
            catch (System.Text.Json.JsonException e)
            {
                // recovery: a body that is not JSON is the caller's mistake, answered 400 with the parser's words
                return Fail(400, "invalid", $"The body is not JSON: {e.Message}");
            }
            answer = await api.RunAppActionAsync(who, kind, call.File, document, action.Link, body, trace, cancellationToken).ConfigureAwait(false);
        }
        return new AppResponse(answer.Status, "application/json; charset=utf-8", AppDataGateway.Cors, Encoding.UTF8.GetBytes(answer.Body.ToJsonString()));
    }

    /// <summary>What the instance does with a change to each model its app uses, as the app's data calls do it: where it is kept, whether it is refused, and which entities the manifest only lets it propose.</summary>
    internal static IReadOnlyDictionary<string, ViewsAppStore> StoresOf(ResolvedInstance resolved) =>
        resolved.Manifest.Models.GroupBy(m => m.Model, StringComparer.Ordinal).ToDictionary(g => g.Key, g =>
        {
            var write = resolved.Instance.StoreWrite(g.Key);
            var propose = g.SelectMany(m => m.Entities).Where(e => !e.Value.HasFlag(DataOperations.Write)).Select(e => e.Key).ToList();
            return new ViewsAppStore(write.Draft, write.Refusal ?? GroupAppData.CopyProblem(resolved.Instance.CopyOf(g.Key)), propose);
        }, StringComparer.Ordinal);

    public async Task<AppResponse> SendAsync(AppViewsCall call, CancellationToken cancellationToken)
    {
        if (AppViewsRoute.TextOf(call.Instance, call.File) is not { } text) return Fail(404, "not_found", $"This app has no dashboard or report '{call.File}'.");
        var load = ViewsLoader.Load(text, call.File);
        if (load.Document is not { } document)
            return Fail(422, "invalid", $"The document '{call.File}' does not read: {load.Diagnostics.FirstOrDefault()?.Message ?? "it has errors"} (`app validate` lists them).");
        var manifest = call.Instance.Manifest;
        if (AppViewDocuments.AccessProblems(manifest, document) is { Count: > 0 } forbidden)
            return Fail(403, "denied", string.Join(" ", forbidden));

        RenderRequest request;
        try { request = RenderRequest.Parse(JsonNode.Parse(call.Body.Length == 0 ? "{}" : Encoding.UTF8.GetString(call.Body)) as JsonObject); }
        catch (Exception e) when (e is ArgumentException or System.Text.Json.JsonException) { return Fail(400, "invalid", e.Message); }
        var chosen = LayoutSelector.Select(document, request.Viewport);
        if (chosen.Layout is not { } layout) return Fail(400, ResolveCodes.UnknownLayout, chosen.Refusal ?? "No layout fits.");

        var callers = await homeCallers.GetAsync(cancellationToken).ConfigureAwait(false);
        if (callers.UserOf(call.SubjectId) is not { } user)
            return Fail(403, "denied", "A dashboard's data is for the people of the identity home; this sign-in is not one of them.");
        var context = new ServingContext(new GatewayCaller(HomePrincipals.Create(callers, user, "app", options.CurrentValue)), ClientAddress: null);

        // the roles of the models' members (what a derived widget needs) and the saved queries, of the models the manifest lists
        var catalogs = new Dictionary<string, ModelCatalog?>(StringComparer.OrdinalIgnoreCase);
        ModelCatalog? Catalog(string name) => catalogs.TryGetValue(name, out var known) ? known
            : catalogs[name] = manifest.SemanticModels.Contains(name, StringComparer.OrdinalIgnoreCase) && models.Find(name) is { } m ? new ModelCatalog(m.Name, m.Version ?? 0, m.Catalog) : null;
        var resolver = new WidgetResolver(serving.Queries, name => Catalog(name)?.Roles, new ResolverOptions
        {
            SavedQueryModel = query => manifest.SemanticModels.FirstOrDefault(m => Catalog(m)?.HasSavedQuery(query) == true),
            CustomViews = component => CustomWidget(manifest, component),
        }, serving.Entities);
        try
        {
            var rendered = await resolver.ResolveAsync(context, document, layout.Name, request.Parameters, request.Only, cancellationToken, request.Orders, expand: request.Expands).ConfigureAwait(false);
            return new AppResponse(200, "application/json; charset=utf-8", AppDataGateway.Cors, Encoding.UTF8.GetBytes(rendered.ToJson().ToJsonString()));
        }
        catch (ViewResolutionException e)
        {
            return Fail(400, e.Code, e.Message);
        }
    }

    /// <summary>The widget the manifest declares for a component named <c>&lt;app&gt;/&lt;Export&gt;</c>; null for another app's, which this host does not serve.</summary>
    private static CustomView? CustomWidget(AppManifest manifest, string component)
    {
        var slash = component.IndexOf('/');
        return slash > 0 && component[..slash] == manifest.Name
            ? manifest.CustomViews.FirstOrDefault(v => v.Kind == CustomViewKind.Widget && v.Export == component[(slash + 1)..])
            : null;
    }

    private static AppResponse Fail(int status, string code, string message) =>
        new(status, "application/json; charset=utf-8", AppDataGateway.Cors, Encoding.UTF8.GetBytes(new JsonObject { ["code"] = code, ["error"] = code, ["message"] = message }.ToJsonString()));
}
