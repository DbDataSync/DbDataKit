using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Apps;
using DbDataKit.State;

namespace DbDataKit.Deploy;

/// <summary>A built app read for sending: its name (from its manifest) and the body a Gateway's app calls take (the manifest, the files in base64, the note).</summary>
public sealed record AppToDeploy(string Name, JsonObject Body);

/// <summary>
/// A preview a deploy makes of a build: the instance it previews, the draft the build is of, the preview's own name (by default <see cref="AppInstanceStore.PreviewNameOf"/> of the app and the draft) and the channel the build is
/// published to (by default <see cref="DbDataKit.Dialect.ReleaseChannelNames.Dev"/>).
/// </summary>
public sealed record AppPreview(string Previews, string Draft, string? Name = null, string? Channel = null)
{
    public string ChannelOrDefault => string.IsNullOrWhiteSpace(Channel) ? DbDataKit.Dialect.ReleaseChannelNames.Dev : Channel.Trim();

    public string NameFor(string app) => string.IsNullOrWhiteSpace(Name) ? AppInstanceStore.PreviewNameOf(app, Draft) : Name.Trim();
}

/// <summary>
/// A built app deployed to a Gateway: the Gateway first checks what publishing would do (<c>POST /api/v1/apps/check</c>; its refusal, in its words, ends the deploy before anything is stored), then the version is published
/// (<c>PUT /api/v1/apps/{name}</c>), or, for a preview (<see cref="AppPreview"/>), published to the preview's channel and run by a preview instance pinned to that version. The caller reads the app first (<see cref="Read"/>), then
/// sends it through its link (<see cref="SendAsync"/>).
/// </summary>
public static class AppDeploy
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Reads the app in <paramref name="appFolder"/> (a build's output) with its <paramref name="note"/>. An app that cannot be read, or whose manifest is not valid, is a <see cref="DeployException"/>.</summary>
    public static AppToDeploy Read(string appFolder, string? note, Action<string> step)
    {
        step("Read the built app.");
        AppPackage package;
        try { package = AppPackage.FromFolder(appFolder); }
        catch (Exception ex) when (ex is AppPackageException or IOException) { throw new DeployException($"The built app cannot be sent: {ex.Message}", 409, inner: ex); }
        var body = new JsonObject { ["manifest"] = package.ManifestYaml, ["files"] = new JsonObject(package.Files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => KeyValuePair.Create(f.Key, (JsonNode?)Convert.ToBase64String(f.Value)))), ["note"] = note };
        var name = AppManifestLoader.Load(package.ManifestYaml) is { Ok: true } load ? load.Manifest!.Name : throw new DeployException("The built app's manifest is not valid.", 409);
        return new AppToDeploy(name, body);
    }

    /// <summary>
    /// Sends <paramref name="app"/> to the Gateway <paramref name="target"/> through <paramref name="link"/>: the check, then the version, or with <paramref name="preview"/> the version in the preview's channel and the preview instance.
    /// <paramref name="step"/> is told each step as it happens. Returns what the Gateway answered, with the app, the target's name and its address.
    /// <paramref name="channels"/> is the install's channels list: a preview's channel is on it and is not production (null: <see cref="DbDataKit.Dialect.ReleaseChannelList.Default"/>). <paramref name="channel"/> is the channel a version that is
    /// not a preview goes to: the Gateway's route for an app's channel (<c>PUT /api/v1/apps/{name}/channels/{channel}</c>) for a channel of the list other than the one a call that names none goes to, and <c>PUT /api/v1/apps/{name}</c> otherwise.
    /// </summary>
    public static async Task<JsonObject> SendAsync(IDefinitionsLink link, DeployTarget target, AppToDeploy app, Action<string> step, CancellationToken ct = default, AppPreview? preview = null,
        DbDataKit.Dialect.ReleaseChannelList? channels = null, string? channel = null)
    {
        var name = app.Name;
        async Task<JsonObject> Call(HttpMethod method, string path, string doing, JsonObject? content = null)
        {
            HttpResponseMessage response;
            try { response = await link.SendAsync(method, path, JsonContent.Create(content ?? app.Body, options: Json), ct); }
            catch (HttpRequestException ex) { throw new DeployException($"{target.Url} could not be reached ({ex.Message}).", 502, inner: ex); }
            using (response)
            {
                var text = await response.Content.ReadAsStringAsync(ct);
                JsonObject? answer = null;
                try { answer = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject; }
                catch (JsonException) { /* recovery: not JSON, so the text is the answer */ }
                if (!response.IsSuccessStatusCode)
                    throw new DeployException($"The Gateway refused {doing} ({(int)response.StatusCode}): {(string?)answer?["error"] ?? (text.Length > 0 ? text : response.ReasonPhrase)}", response.StatusCode == System.Net.HttpStatusCode.Forbidden ? 403 : 409);
                return answer ?? [];
            }
        }

        step($"Asked {target.Url} what publishing {name} would do.");
        var check = await Call(HttpMethod.Post, "apps/check", $"the check of the app {name}");
        if (check["diagnostics"] is JsonArray diagnostics && diagnostics.Any(d => (string?)d?["severity"] is "error" or "Error"))
            throw new DeployException("The Gateway's check of the app found errors: " + string.Join(" ", diagnostics.Where(d => (string?)d?["severity"] is "error" or "Error").Select(d => (string?)d?["message"] ?? d!.ToJsonString())), 409);
        if (preview is not null)
        {
            // not production: the build is published to the preview's channel and the preview instance runs exactly that version, so two drafts previewing one instance do not replace each other's build;
            // who may open it, its settings and bindings are the instance's it previews
            var previewChannel = preview.ChannelOrDefault;
            var list = channels ?? DbDataKit.Dialect.ReleaseChannelList.Default;
            if (list.NotOnList(previewChannel, "The preview") is { } notListed) throw new DeployException(notListed, 409);
            if (DbDataKit.Dialect.ReleaseChannelNames.IsProduction(list, previewChannel)) throw new DeployException($"A preview goes to a channel that is not production; {previewChannel} is a production channel. Publish the build to production instead, or choose another channel.", 409);
            var previewName = preview.NameFor(name);
            var sent = await Call(HttpMethod.Put, $"apps/{Uri.EscapeDataString(name)}/channels/{Uri.EscapeDataString(previewChannel)}", $"the app {name} in {previewChannel}");
            step($"Published {name} to {previewChannel} on {target.Url}{((int?)sent["version"] is { } v ? $" as version {v}" : "")}.");
            var instance = await Call(HttpMethod.Put, $"app-instances/{Uri.EscapeDataString(previewName)}", $"the preview {previewName} of {preview.Previews}",
                new JsonObject { ["app"] = name, ["channel"] = previewChannel, ["previews"] = preview.Previews, ["pin"] = (int?)sent["version"] });
            step($"Saved the preview {previewName} of {preview.Previews}{((string?)instance["address"] is { } at ? " at " + at : "")}.");
            sent["app"] = name;
            sent["instance"] = previewName;
            sent["previews"] = preview.Previews;
            sent["channel"] = previewChannel;
            sent["preview_path"] = (string?)instance["path"];
            sent["preview_address"] = (string?)instance["address"];
            sent["target"] = target.Name;
            sent["gateway"] = target.Url;
            return sent;
        }
        var named = string.IsNullOrWhiteSpace(channel) ? null : channel.Trim();
        var onList = channels ?? DbDataKit.Dialect.ReleaseChannelList.Default;
        if (named is not null && named != onList.ChannelWhenNoneNamedOrNull())
        {
            if (onList.NotOnList(named, "The deploy") is { } notListed) throw new DeployException(notListed, 409);
            var inChannel = await Call(HttpMethod.Put, $"apps/{Uri.EscapeDataString(name)}/channels/{Uri.EscapeDataString(named)}", $"the app {name} in {named}");
            step($"Published {name} to {named} on {target.Url}{((int?)inChannel["version"] is { } v ? $" as version {v}" : "")}.");
            inChannel["app"] = name;
            inChannel["channel"] = named;
            inChannel["target"] = target.Name;
            inChannel["gateway"] = target.Url;
            return inChannel;
        }
        step($"Published {name} to {target.Url}.");
        var published = await Call(HttpMethod.Put, $"apps/{Uri.EscapeDataString(name)}", $"the app {name}");
        published["app"] = name;
        published["target"] = target.Name;
        published["gateway"] = target.Url;
        return published;
    }

    /// <summary>
    /// Retires the preview instance <paramref name="previewName"/> on the Gateway <paramref name="target"/> through <paramref name="link"/>, as the person the link calls for: the instance first
    /// (<c>DELETE /api/v1/app-instances/{name}</c>), then the preview's draft layer in each Store model the Gateway serves (<c>DELETE /api/v1/store/models/{model}/drafts/{name}</c>). An instance or a
    /// draft layer that is already gone counts as retired. A refusal is a <see cref="DeployException"/> in the Gateway's words, and the draft layer stays while the instance does.
    /// Returns the models whose draft layer was removed.
    /// Design: docs/publishing.md#channels
    /// </summary>
    public static async Task<IReadOnlyList<string>> RetirePreviewAsync(IDefinitionsLink link, DeployTarget target, string previewName, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentException.ThrowIfNullOrEmpty(previewName);
        async Task<(int Status, JsonObject? Answer)> Call(HttpMethod method, string path, string doing)
        {
            HttpResponseMessage response;
            try { response = await link.SendAsync(method, path, null, ct); }
            catch (HttpRequestException ex) { throw new DeployException($"{target.Url} could not be reached to remove {doing} ({ex.Message}).", 502, inner: ex); }
            using (response)
            {
                var text = await response.Content.ReadAsStringAsync(ct);
                JsonObject? answer = null;
                try { answer = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject; }
                catch (JsonException) { /* recovery: not JSON, so the text is the answer */ }
                if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.NotFound)
                    throw new DeployException($"The Gateway refused to remove {doing} ({(int)response.StatusCode}): {(string?)answer?["error"] ?? (text.Length > 0 ? text : response.ReasonPhrase)}", response.StatusCode == System.Net.HttpStatusCode.Forbidden ? 403 : 409);
                return ((int)response.StatusCode, answer);
            }
        }

        await Call(HttpMethod.Delete, $"app-instances/{Uri.EscapeDataString(previewName)}", $"the preview {previewName}");
        var (_, listed) = await Call(HttpMethod.Get, "store/models", "the preview's draft layer");
        var removed = new List<string>();
        foreach (var model in (listed?["models"] as JsonArray ?? []).Select(m => (string?)m?["name"]).OfType<string>())
        {
            var (status, _) = await Call(HttpMethod.Delete, $"store/models/{Uri.EscapeDataString(model)}/drafts/{Uri.EscapeDataString(previewName)}", $"the draft layer of the preview {previewName} in {model}");
            if (status < 300) removed.Add(model);
        }
        return removed;
    }
}
