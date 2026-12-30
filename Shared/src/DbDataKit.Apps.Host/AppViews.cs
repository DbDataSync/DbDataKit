using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Web.Trust;

namespace DbDataKit.Apps;

/// <summary>
/// One render call of an app's dashboard or report (plan 32 DBR13), checked by the host: the person (the subject of the app's token, with the roles the identity home gave them on the instance), the resolved instance (its manifest and
/// the files of its version), the file under <c>views</c> that holds the document, and the request body (<c>parameters</c>, <c>layout</c>, <c>only</c>, <c>order</c>, <c>expand</c>, <c>viewport</c>, <c>medium</c>).
/// </summary>
public sealed record AppViewsCall(string App, ResolvedInstance Instance, string File, string SubjectId, string? SubjectName, ServerRole Roles, byte[] Body, string? Via = null);

/// <summary>What renders an app's dashboards and reports: in the serving layer, the views library's resolver running the document's queries through the serving core as the person (the same run a published document gets).</summary>
public interface IAppViews
{
    Task<AppResponse> SendAsync(AppViewsCall call, CancellationToken cancellationToken);

    /// <summary>
    /// An action link of the document (<see cref="AppViewsAction"/>): its forecast, the action itself (the body is the views module's action request) or where a run its task started is now, as the person, with the
    /// app's scope (the entities its manifest lets it change, the tasks it lists under <c>runner</c>). A host that runs no actions answers 501.
    /// </summary>
    Task<AppResponse> ActionAsync(AppViewsCall call, AppViewsAction action, CancellationToken cancellationToken) =>
        Task.FromResult(AppViewsRoute.Problem(501, "actions_unavailable", "This host runs no actions of an app's dashboards and reports."));
}

/// <summary>What the call asks of an action link: <see cref="Run"/> it, its <see cref="Forecast"/>, or where the run <see cref="RunId"/> it started is now.</summary>
public sealed record AppViewsAction(string Link, bool Forecast = false, string? RunId = null)
{
    public bool Run => !Forecast && RunId is null;
}

/// <summary>
/// The views client's route of an app (plan 32 DBR13): <c>GET api/v1/pages/&lt;file&gt;</c> gives the page's text, kind and version, <c>POST .../render</c> its rendered widgets. <c>&lt;file&gt;</c> is a file
/// of the manifest's <c>views</c> list (percent-encoded, <c>views%2Fsales.yaml</c>, as the shared <c>moduleClient</c> writes a name), so the shared visuals draw an app's document through the client they use for a published one. Nothing here reads the
/// document: the text is the package's, and what is drawn is the serving layer's (<see cref="IAppViews"/>), as the person.
/// </summary>
public static class AppViewsRoute
{
    /// <summary>The collection of the route, <c>pages</c>, and the registry kind it stands for.</summary>
    public const string Collection = "pages";

    /// <summary>The registry kind of every page, as the views module names it.</summary>
    public const string PageKind = "page";

    /// <summary>Reads the path after <c>api/v1/</c>: the collection (<c>pages</c>), the file, and whether it is the render call. Null when the path is not this route's.</summary>
    public static (string Kind, string File, bool Render)? Parse(string trimmedPath)
    {
        const string Prefix = "api/v1/";
        if (!trimmedPath.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var rest = trimmedPath[Prefix.Length..];
        var slash = rest.IndexOf('/');
        if (slash < 0) return null;
        var kind = rest[..slash] == Collection ? PageKind : null;
        if (kind is null) return null;
        var tail = rest[(slash + 1)..];
        var render = tail.EndsWith("/render", StringComparison.Ordinal);
        if (render) tail = tail[..^"/render".Length];
        var file = Uri.UnescapeDataString(tail);
        return file.Length == 0 ? null : (kind, file, render);
    }

    /// <summary>
    /// Reads an action route after <c>api/v1/</c>: <c>pages/&lt;file&gt;/actions/&lt;link&gt;</c> (POST: run it), <c>.../forecast</c> (POST) and <c>.../runs/&lt;run&gt;</c> (GET: where a run it started is now), the same
    /// paths the views module answers for a published document. Null when the path is not an action's. The file is percent-encoded (<c>views%2Fsales.yaml</c>), so its own slashes are not read as the route's.
    /// </summary>
    public static (string Kind, string File, AppViewsAction Action)? ParseAction(string trimmedPath)
    {
        const string Prefix = "api/v1/";
        if (!trimmedPath.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var parts = trimmedPath[Prefix.Length..].Split('/');
        var kind = parts[0] == Collection ? PageKind : null;
        var at = parts.Length > 2 ? Array.IndexOf(parts, "actions", 2) : -1;
        if (kind is null || at < 0) return null;
        var file = Uri.UnescapeDataString(string.Join('/', parts[1..at]));
        var rest = parts[(at + 1)..].Select(Uri.UnescapeDataString).ToArray();
        return rest switch
        {
            [var link] when link.Length > 0 => (kind, file, new AppViewsAction(link)),
            [var link, "forecast"] when link.Length > 0 => (kind, file, new AppViewsAction(link, Forecast: true)),
            [var link, "runs", var run] when link.Length > 0 && run.Length > 0 => (kind, file, new AppViewsAction(link, RunId: run)),
            _ => null,
        };
    }

    /// <summary>A refusal of the views route as JSON: <c>{code, error, message}</c>.</summary>
    public static AppResponse Problem(int status, string code, string message) =>
        new(status, "application/json; charset=utf-8", AppDataGateway.Cors, Encoding.UTF8.GetBytes(new JsonObject { ["code"] = code, ["error"] = code, ["message"] = message }.ToJsonString()));

    /// <summary>The document the manifest lists as <paramref name="file"/> and the package holds, as text; null when the manifest does not list it, the package does not hold it, or it is a view spec and not a dashboard or a report.</summary>
    public static string? TextOf(ResolvedInstance instance, string file)
    {
        if (!instance.Manifest.Views.Contains(file, StringComparer.Ordinal)) return null;
        if (!instance.Package.Files.TryGetValue(file, out var bytes)) return null;
        var text = Encoding.UTF8.GetString(bytes);
        return ViewSpecLoader.IsDocument(text) ? text : null;
    }

    /// <summary>The answer to a read of the document: <c>{kind, name, version, text}</c>, the kind being the page's own (<c>dashboard</c>, <c>report</c>) and the version the text's hash.</summary>
    public static AppResponse Open(string kind, string file, string text) =>
        new(200, "application/json; charset=utf-8", AppDataGateway.Cors, Encoding.UTF8.GetBytes(new JsonObject
        {
            ["kind"] = ViewSpecLoader.DocumentKind(text) ?? kind, ["name"] = file, ["version"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant(), ["text"] = text,
        }.ToJsonString()));
}
