using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Apps;
using DbDataKit.Web.Trust;

namespace DbDataGateway.Server.Hosting;

/// <summary>A call to a Gateway failed or was refused; the message is the Gateway's own, or says what could not be done on this machine.</summary>
public sealed class AppsRemoteException(string message) : InvalidOperationException(message);

/// <summary>The words of an answer: the Gateway's version of what it did.</summary>
public sealed record RemoteAnswer(JsonObject Body);

/// <summary>
/// Publishes apps to a Gateway over its management API as the person whose access token the command line holds (<see cref="PersonCalls"/>): the
/// Gateway checks the token as the identity home and records the person as the author; publishing, instances and rollback need the publisher role on
/// the Gateway, approving the approver role, and a call the person's roles do not allow is refused by the Gateway, naming the role.
/// </summary>
/// <param name="server">The Gateway's management address.</param>
/// <param name="suiteRoot">The suite root's fingerprint (<c>sha256:</c>), which the Gateway's certificate must chain to.</param>
/// <param name="token">The person's access token.</param>
public sealed class AppsRemote(Uri server, string suiteRoot, string token)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Publishes a version: <c>PUT /api/v1/apps/{name}</c>.</summary>
    public async Task<RemoteAnswer> PublishAsync(AppPackage package, string? note, Action<string>? log = null, CancellationToken ct = default)
    {
        var name = NameOf(package);
        return await CallAsync(ServerRole.Publisher, HttpMethod.Put, $"api/v1/apps/{Uri.EscapeDataString(name)}", Encode(package, new JsonObject { ["note"] = note }), $"the app {name}", log, ct);
    }

    /// <summary>Makes or changes an instance: <c>PUT /api/v1/app-instances/{name}</c>.</summary>
    public Task<RemoteAnswer> SaveInstanceAsync(AppInstance instance, Action<string>? log = null, CancellationToken ct = default) =>
        CallAsync(ServerRole.Publisher, HttpMethod.Put, $"api/v1/app-instances/{Uri.EscapeDataString(instance.Name)}",
            new JsonObject
            {
                ["app"] = instance.App, ["pin"] = instance.Pin, ["title"] = instance.Title,
                ["settings"] = JsonSerializer.SerializeToNode(instance.Settings, Json), ["bindings"] = JsonSerializer.SerializeToNode(instance.Bindings, Json),
            }, $"the instance {instance.Name}", log, ct);

    /// <summary>Moves the version an app serves: <c>POST /api/v1/apps/{name}/rollback</c>.</summary>
    public Task<RemoteAnswer> RollbackAsync(string app, int? to, Action<string>? log = null, CancellationToken ct = default) =>
        CallAsync(ServerRole.Publisher, HttpMethod.Post, $"api/v1/apps/{Uri.EscapeDataString(app)}/rollback", new JsonObject { ["to"] = to }, $"the rollback of {app}", log, ct);

    /// <summary>The published apps: <c>GET /api/v1/apps</c>.</summary>
    public Task<RemoteAnswer> ListAsync(Action<string>? log = null, CancellationToken ct = default) =>
        CallAsync(ServerRole.Publisher, HttpMethod.Get, "api/v1/apps", null, "the list of apps", log, ct);

    /// <summary>Approves exact bytes, as <paramref name="by"/>, a user of the identity home who holds the Approver role there: <c>POST /api/v1/app-approvals</c>. Needs the approver role.</summary>
    public Task<RemoteAnswer> ApproveAsync(JsonObject what, string by, string? note, string? egress, Action<string>? log = null, CancellationToken ct = default)
    {
        what["by"] = by;
        what["note"] = note;
        what["egress"] = egress;
        return CallAsync(ServerRole.Approver, HttpMethod.Post, "api/v1/app-approvals", what, "the approval", log, ct);
    }

    /// <summary>The body for a package: its manifest and each file as base64.</summary>
    public static JsonObject Encode(AppPackage package, JsonObject? extra = null)
    {
        var files = new JsonObject();
        foreach (var (path, bytes) in package.Files.OrderBy(f => f.Key, StringComparer.Ordinal)) files[path] = Convert.ToBase64String(bytes);
        var body = new JsonObject { ["manifest"] = package.ManifestYaml, ["files"] = files };
        foreach (var (key, value) in extra ?? []) body[key] = value?.DeepClone();
        return body;
    }

    private static string NameOf(AppPackage package)
    {
        var load = AppManifestLoader.Load(package.ManifestYaml);
        return load.Ok ? load.Manifest!.Name : throw new AppsRemoteException("The manifest is not valid: " + string.Join(" ", load.Diagnostics.Select(d => d.ToString())));
    }

    private async Task<RemoteAnswer> CallAsync(ServerRole needed, HttpMethod method, string path, JsonObject? body, string doing, Action<string>? log, CancellationToken ct)
    {
        HttpClient http;
        try { http = await PersonCalls.ClientAsync(server, suiteRoot, DbDataKit.Trust.SuiteKinds.Gateway, token, TimeSpan.FromMinutes(5), ct); }
        catch (PersonCallException ex) { throw new AppsRemoteException(ex.Message); }
        using var _ = http;
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body, options: Json);
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, ct); }
        catch (HttpRequestException ex) { throw new AppsRemoteException($"{server.GetLeftPart(UriPartial.Authority)} could not be reached ({ex.Message})."); }
        using (response)
        {
            var answer = await response.Content.ReadAsStringAsync(ct);
            JsonNode? parsedAnswer = null;
            try { parsedAnswer = string.IsNullOrWhiteSpace(answer) ? null : JsonNode.Parse(answer); }
            catch (JsonException) { /* not our JSON */ }
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                throw new AppsRemoteException($"The gateway did not take your access token ({PersonCalls.TokenVariable}) for {doing}: it may have expired or been revoked, or this gateway is not your identity home.");
            if (!response.IsSuccessStatusCode)
                throw new AppsRemoteException($"The gateway refused {doing} as you ({needed} needed) ({(int)response.StatusCode}): {(string?)parsedAnswer?["error"] ?? (answer.Length > 0 ? answer : response.ReasonPhrase)}");
            return new RemoteAnswer(parsedAnswer as JsonObject ?? []);
        }
    }
}
