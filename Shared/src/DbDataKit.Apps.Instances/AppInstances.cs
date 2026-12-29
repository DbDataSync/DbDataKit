using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.State;

namespace DbDataKit.Apps;

/// <summary>
/// An instance of an app: the same code published more than once, each under a name of its own. <see cref="Channel"/> is the channel whose app versions it runs; <see cref="Pin"/> is the app version it runs, or null for whatever
/// that channel serves; <see cref="Settings"/> are the instance's own (title, theme variables, feature flags); <see cref="Bindings"/> name the Store model instance each model the app uses is bound to.
/// <see cref="Previews"/> makes it a preview of another instance: who may open it, its settings and its bindings are that instance's, read live (<see cref="AppInstanceStore.Resolve"/>).
/// Design: docs/apps.md#addresses
/// </summary>
public sealed record AppInstance(string Name, string App, int? Pin = null, string? Title = null, IReadOnlyDictionary<string, string>? Settings = null, IReadOnlyDictionary<string, string>? Bindings = null,
    string Channel = DefinitionStore.Production, string? Previews = null)
{
    public IReadOnlyDictionary<string, string> Settings { get; init; } = Settings ?? new Dictionary<string, string>();

    public IReadOnlyDictionary<string, string> Bindings { get; init; } = Bindings ?? new Dictionary<string, string>();

    /// <summary>The copy of a model's data an instance uses when it binds none.</summary>
    public const string DefaultCopy = "default";

    /// <summary>The models whose binding is a preview binding: what the instance writes to them is kept in the instance's own draft layer and the bound data is not changed. Each is a key of <see cref="Bindings"/>.</summary>
    public IReadOnlyList<string> PreviewBindings { get; init; } = [];

    /// <summary>The copy of <paramref name="model"/>'s data the instance uses.</summary>
    public string CopyOf(string model) => Bindings.GetValueOrDefault(model) ?? DefaultCopy;

    /// <summary>
    /// Where a write of this instance to <paramref name="model"/> goes, for an instance as <see cref="AppInstanceStore.Resolve"/> gives it: the instance's own draft layer (a preview with <see cref="AppInstanceStore.PreviewWritesSetting"/> on, or a preview binding),
    /// the data, or nowhere (a preview that keeps no change). Its reads show the same draft on top. Design: docs/apps.md#what-an-instance-writes
    /// </summary>
    public AppStoreWrite StoreWrite(string model)
    {
        if (Previews is not { } previewed) return new(PreviewBindings.Contains(model, StringComparer.Ordinal) ? Name : null, null);
        if (Settings.TryGetValue(AppInstanceStore.PreviewWritesSetting, out var writes) && string.Equals(writes, "true", StringComparison.OrdinalIgnoreCase)) return new(Name, null);
        return new(null, $"This is a preview of {previewed}: it reads {previewed}'s data and keeps no change. Turn writes on for the preview with its setting `{AppInstanceStore.PreviewWritesSetting}: true` to keep its changes in its draft layer, or publish the app to change data.");
    }

    /// <summary>The instance whose roles say who may open this one: the instance it previews, or itself.</summary>
    public string RolesFrom => Previews ?? Name;
}

/// <summary>Where an instance's write to a model goes: <see cref="Draft"/> is the draft layer it is kept in (null: the data), <see cref="Refusal"/> says why nothing is written at all.</summary>
public sealed record AppStoreWrite(string? Draft, string? Refusal);

/// <summary>
/// An instance outside production that writes a copy of a model's data which production instances use. It is a warning, never a refusal: who works on production's data is the person's choice.
/// <see cref="Bound"/> says whether the instance names the copy in a binding, or takes the default.
/// </summary>
public sealed record AppDataWarning(string Model, string Copy, bool Bound, IReadOnlyList<string> ProductionInstances)
{
    public string Message =>
        (Bound ? $"The binding of '{Model}' writes the copy '{Copy}' of the model's data" : $"'{Model}' has no binding, so this instance writes the copy '{Copy}' of the model's data") +
        $", which production uses ({(ProductionInstances.Count == 1 ? "the instance " : "the instances ")}{string.Join(", ", ProductionInstances)}): what is written here changes production's data. " +
        $"{(Bound ? "Mark the binding" : "Bind the model and mark the binding")} as a preview binding to keep the writes in this instance's own draft instead.";
}

/// <summary>
/// The bindings of an instance as JSON, in the stored definition and in the calls that save and list instances: each value is the copy's name, or <c>{"copy": "&lt;name&gt;", "preview": true}</c> for a preview binding.
/// </summary>
public static class AppBindingsJson
{
    public static JsonObject Write(IReadOnlyDictionary<string, string> bindings, IReadOnlyList<string> previewBindings) =>
        new(bindings.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, previewBindings.Contains(p.Key, StringComparer.Ordinal)
            ? new JsonObject { ["copy"] = p.Value, ["preview"] = true }
            : (JsonNode?)p.Value)));

    public static (Dictionary<string, string> Bindings, List<string> PreviewBindings) Read(JsonObject? node)
    {
        var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
        var previews = new List<string>();
        foreach (var (model, value) in node ?? [])
        {
            if (value is JsonValue plain && plain.TryGetValue<string>(out var copy)) bindings[model] = copy;
            else if (value is JsonObject o && o["copy"] is JsonValue named && named.TryGetValue<string>(out var inside) && o.All(p => p.Key is "copy" or "preview")
                && (o["preview"] is null || o["preview"]!.GetValueKind() is JsonValueKind.True or JsonValueKind.False))
            {
                bindings[model] = inside;
                if (o["preview"]?.GetValue<bool>() == true) previews.Add(model);
            }
            else throw new AppInstanceException($"The binding of '{model}' is the name of a copy of the model's data, or {{\"copy\": \"<name>\", \"preview\": true}}.");
        }
        return (bindings, previews);
    }
}

/// <summary>One member of a navigation set: an instance, with the label and icon the menu shows (the instance's title and none when absent).</summary>
public sealed record NavigationEntry(string Instance, string? Label = null, string? Icon = null);

/// <summary>A named, ordered menu of instances (plan 26 section 4): published like any definition, shown by the shell in every member instance.</summary>
public sealed record NavigationSet(string Name, string Title, IReadOnlyList<NavigationEntry> Entries);

/// <summary>An instance with the version of the app it runs and that version's manifest, as the host serves it.</summary>
public sealed record ResolvedInstance(AppInstance Instance, int InstanceVersion, DefinitionVersion AppVersion, AppManifest Manifest, AppPackage Package);

/// <summary>A publication the store refuses; the message says what to change.</summary>
public sealed class AppInstanceException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The refusal of a reference to an instance in the form an older program used for a channel other than production, <c>&lt;instance&gt;~&lt;channel&gt;</c> (<c>acme~preview</c>). An instance's name is its own now and its channel
/// is a field of the instance, so such a reference names nothing; it fails with these words rather than as an unknown name. A name never holds <c>~</c> (<see cref="AppManifestLoader.NameRule"/>).
/// </summary>
public static class AppInstanceOldForm
{
    /// <summary>The refusal of <paramref name="reference"/> when it is in the old form, or null.</summary>
    public static string? Problem(string? reference) =>
        reference is not null && reference.Contains('~', StringComparison.Ordinal)
            ? $"'{reference}' names an app instance in the old '<instance>~<channel>' form, which this program does not read: an instance's name is its own and its channel is a field of the instance. " +
              "Use the instance's own name; a preview is an instance of its own, which names the instance it previews (`previews`)."
            : null;

    /// <summary>What a request for an instance that is not served answers: the refusal of the old form when it is one, "No such app." otherwise.</summary>
    public static string NotFound(string reference) => Problem(reference) ?? "No such app.";
}

/// <summary>What a token for an instance names as its audience, so one instance's validator refuses another's token (plan 26 section 6.1).</summary>
public static class AppInstanceAudience
{
    public const string Prefix = "app:";

    public static string Of(string instance) => Prefix + instance;
}

/// <summary>
/// Apps and their instances as published definitions (plan 20, O03): an app is the definition <c>app/&lt;name&gt;</c> whose content is its manifest, an instance is <c>app-instance/&lt;name&gt;</c>. Both are versioned and
/// switched by channel, so two instances can pin different versions of one app, a change to an instance is audited and rolls back like any other, and every instance of the group serves the same. Moving the app's bundle with the manifest is AP05's.
/// </summary>
/// <param name="definitions">The group's published definitions.</param>
/// <param name="channels">The install's channels list as it is now, which says which channels are production; null: <see cref="DbDataKit.Dialect.ReleaseChannelList.Default"/>.</param>
public sealed class AppInstanceStore(DefinitionStore definitions, Func<DbDataKit.Dialect.ReleaseChannelList>? channels)
{
    /// <summary>A store that reads <paramref name="channels"/> (null: <see cref="DbDataKit.Dialect.ReleaseChannelList.Default"/>).</summary>
    public AppInstanceStore(DefinitionStore definitions, DbDataKit.Dialect.ReleaseChannelList? channels = null)
        : this(definitions, channels is null ? null : () => channels)
    {
    }

    private DbDataKit.Dialect.ReleaseChannelList Channels => channels?.Invoke() ?? DbDataKit.Dialect.ReleaseChannelList.Default;

    public const string AppKind = DefinitionKindNames.App;
    public const string InstanceKind = DefinitionKindNames.AppInstance;
    public const string NavigationKind = DefinitionKindNames.AppNavigation;

    /// <summary>
    /// The format the definition <c>app-instance</c> is written in; format 1 has the same fields and is read as it is. An instance stored with an <c>addresses</c> field is refused, naming the instance and the bindings file: the names an
    /// instance is served at are host bindings (<see cref="HostBindings"/>). An instance stored with no <c>channel</c> runs production's.
    /// </summary>
    public const int InstanceFormat = 2;

    /// <summary>
    /// Where the definition store keeps every instance, whatever channel it runs: a storage key, not a channel (<see cref="DefinitionStore.StorageKeyPrefix"/>), so
    /// no change to the install's channels list moves it. An instance's name is unique in the group, and its <see cref="AppInstance.Channel"/> is a field.
    /// Design: docs/apps.md#addresses
    /// </summary>
    public const string Kept = DefinitionStore.StorageKeyPrefix + "app-instances";

    /// <summary>
    /// Why the store holds app instances where an earlier release kept them (the channel <c>prod</c>), which this program does not read, and that no instance made since under the same name replaces; null when there are none. The message names
    /// each instance with its app and says to make it again. The Gateway logs it at start and the instance list carries it, so the Apps screen shows it.
    /// Design: docs/apps.md#addresses
    /// </summary>
    public string? LeftInOldPlace()
    {
        // an instance made again under its name is served, so it is no longer named
        var old = definitions.CurrentOfKind(InstanceKind, DefinitionStore.Production).Where(v => definitions.Current(InstanceKind, v.Name, Kept) is null).ToList();
        if (old.Count == 0) return null;
        static string App(DefinitionVersion v) => JsonNode.Parse(v.Content)?["app"]?.GetValue<string>() ?? "?";
        var names = string.Join(", ", old.OrderBy(v => v.Name, StringComparer.Ordinal).Select(v => $"{v.Name} (app {App(v)})"));
        return $"The app instance{(old.Count == 1 ? "" : "s")} {names} {(old.Count == 1 ? "is" : "are")} stored where an earlier release kept instances (the channel prod), which this Gateway does not read, " +
            $"so {(old.Count == 1 ? "it is" : "they are")} not served. Make each again under the same name on the Apps screen (New instance) or with `PUT /api/v1/app-instances/<name>`, with its app, channel, settings and bindings.";
    }

    /// <summary>A preview's one setting of its own: <c>true</c> keeps the preview's changes in its own Store draft layer; off (the default), the preview reads and changes nothing.</summary>
    public const string PreviewWritesSetting = "preview.writes";

    /// <summary>The setting that names the origins allowed to frame an instance (plan 26 section 5): a comma-separated list such as <c>https://portal.example.com</c>. It becomes <c>frame-ancestors</c>; with none, nothing may frame the instance.</summary>
    public const string EmbedSetting = "embed.allowed_origins";
    public const int MaximumNavigationEntries = 50;
    private const int MaximumSettings = 50;
    private const int MaximumSettingLength = 2000;

    /// <summary>Publishes an app's manifest (with no files: a manifest alone) as its next version.</summary>
    public DefinitionVersion PublishApp(string manifestYaml, string by, string channel = DefinitionStore.Production, string? note = null) =>
        PublishApp(new AppPackage(manifestYaml), by, channel, note);

    /// <summary>Publishes an app's manifest and files as its next version. The manifest is read strictly first; what it does not pass is refused with its diagnostics. When <c>approvals</c> is given, a manifest that asks <c>trust: trusted</c> is published only if an approval stands for the hash of exactly these files and manifest (AP15) and the version number is noted on that approval afterwards; a sandboxed app is never affected.</summary>
    public DefinitionVersion PublishApp(AppPackage package, string by, string channel = DefinitionStore.Production, string? note = null, AppApprovalStore? approvals = null)
    {
        var load = AppManifestLoader.Load(package.ManifestYaml);
        if (!load.Ok) throw new AppInstanceException("The manifest is not valid: " + string.Join(" ", load.Diagnostics.Select(d => d.Message)));
        // a portal's home view files are part of what is published: one that does not read is refused here, with the file and line, not found by the person who opens the home
        var homeProblems = AppChecks.HomeViews(load.Manifest!, path => package.Files.TryGetValue(path, out var bytes) ? System.Text.Encoding.UTF8.GetString(bytes) : null).Where(d => d.Severity == DbDataKit.Config.Yaml.ConfigSeverity.Error).ToList();
        if (homeProblems.Count > 0) throw new AppInstanceException("The portal's home view is not valid: " + string.Join(" ", homeProblems.Select(d => d.ToString())));
        // so are its declarative views (view-spec/1): a view that does not read, or is in a format this program does not read, is refused here with the file and line (a newer format names the app, the file and both numbers)
        var viewProblems = AppChecks.ViewSpecs(load.Manifest!, path => package.Files.TryGetValue(path, out var bytes) ? System.Text.Encoding.UTF8.GetString(bytes) : null).Where(d => d.Severity == DbDataKit.Config.Yaml.ConfigSeverity.Error).ToList();
        if (viewProblems.Count > 0) throw new AppInstanceException("The app's views are not valid: " + string.Join(" ", viewProblems.Select(d => d.ToString())));
        var approval = approvals is not null && load.Manifest!.Trust == AppTrust.Trusted ? approvals.RequireForPublish(package, by) : null;
        var version = definitions.Publish(AppKind, load.Manifest!.Name, package.Serialize(), by, note: note, channel: channel);
        if (approval is not null) approvals!.RecordPublished(approval, version.Version);
        return version;
    }

    /// <summary>
    /// Publishes an instance (a new version of it when it exists). The name must be free when <paramref name="create"/> asks for a new instance, and an instance that exists stays a preview or not. The app must be published
    /// to the instance's channel (or have the pinned version), and a binding must name a model the app uses. A preview names an instance that exists, runs the same app on another channel than production and is not itself a preview; its
    /// settings and bindings are that instance's, so its own are only <see cref="PreviewWritesSetting"/>.
    /// </summary>
    public DefinitionVersion Save(AppInstance instance, string by, string? note = null, bool create = false)
    {
        if (AppInstanceOldForm.Problem(instance.Name) is { } oldName) throw new AppInstanceException(oldName);
        if (!AppManifestLoader.NameRule.IsMatch(instance.Name)) throw new AppInstanceException($"An instance's name is lower-case letters, digits, '-' and '_', starting with a letter or digit; '{instance.Name}' is not.");
        if (AppManifestLoader.Reserved.Contains(instance.Name)) throw new AppInstanceException($"'{instance.Name}' is reserved for the host; choose another name.");
        if (!DbDataKit.Dialect.ReleaseChannelNames.IsChannelName(instance.Channel)) throw new AppInstanceException($"'{instance.Channel}' is not a channel name: use {DbDataKit.Dialect.ReleaseChannelNames.ChannelNameRuleText}.");
        // an instance stored with addresses of its own is read here all the same, so saving it again stores it without them
        if (definitions.Current(InstanceKind, instance.Name, Kept) is { } stored && Read(stored, keptAddresses: true) is var taken)
        {
            if (create)
                throw new AppInstanceException($"The name '{instance.Name}' is taken: the instance {taken.Name} runs the app {taken.App} in {taken.Channel}{(taken.Previews is { } p ? $" as a preview of {p}" : "")}. " +
                    $"Choose another name for this instance of {instance.App} in {instance.Channel}.");
            if ((taken.Previews is null) != (instance.Previews is null))
                throw new AppInstanceException(taken.Previews is null
                    ? $"The instance '{instance.Name}' is not a preview, so it cannot become one; save the preview under another name."
                    : $"The instance '{instance.Name}' is a preview of {taken.Previews}, so it stays one; save the instance under another name.");
        }

        var app = instance.Pin is { } pin ? definitions.Get(AppKind, instance.App, pin) : definitions.Current(AppKind, instance.App, instance.Channel);
        if (app is null) throw new AppInstanceException(instance.Pin is { } p2 ? $"The app '{instance.App}' has no version {p2}." : $"The app '{instance.App}' has not been published to {instance.Channel}.");
        var manifest = AppManifestLoader.Load(AppPackage.Parse(app.Content).ManifestYaml).Manifest!;

        if (instance.Previews is { } previewed) CheckPreview(instance, previewed, manifest);
        else
        {
            if (instance.Settings.ContainsKey(PreviewWritesSetting)) throw new AppInstanceException($"'{PreviewWritesSetting}' is a setting of a preview only; '{instance.Name}' previews no instance.");
            var models = manifest.Models.Select(m => m.Model).ToHashSet(StringComparer.Ordinal);
            foreach (var (model, modelInstance) in instance.Bindings)
            {
                if (!models.Contains(model)) throw new AppInstanceException($"'{model}' is not a model the app '{instance.App}' uses, so the instance cannot bind it. It uses: {(models.Count == 0 ? "none" : string.Join(", ", models.Order(StringComparer.Ordinal)))}.");
                if (!AppManifestLoader.NameRule.IsMatch(modelInstance)) throw new AppInstanceException($"The binding of '{model}' names '{modelInstance}', which is not a valid model instance name.");
            }
            if (instance.PreviewBindings.FirstOrDefault(m => !instance.Bindings.ContainsKey(m)) is { } unbound)
                throw new AppInstanceException($"'{unbound}' is marked as a preview binding and has no binding; name the copy of the data it previews.");
        }
        if (instance.Settings.Count > MaximumSettings) throw new AppInstanceException($"An instance has at most {MaximumSettings} settings.");
        foreach (var (key, value) in instance.Settings)
        {
            if (!AppManifestLoader.NameRule.IsMatch(key.Replace('.', '_'))) throw new AppInstanceException($"A setting's name is lower-case letters, digits, '-', '_' and '.'; '{key}' is not.");
            if (value.Length > MaximumSettingLength) throw new AppInstanceException($"The setting '{key}' is longer than {MaximumSettingLength} characters.");
        }
        if (instance.Settings.TryGetValue(EmbedSetting, out var embed) && EmbedOrigins(embed, out var problem) is null) throw new AppInstanceException(problem!);
        // the app is checked in the instance's own channel above (or at its pinned version); the instance is kept apart from the channels, so it names no dependency the store would look up there
        return definitions.Publish(InstanceKind, instance.Name, Write(instance), by, [], note, Kept, format: InstanceFormat);
    }

    private void CheckPreview(AppInstance preview, string previewed, AppManifest manifest)
    {
        if (AppInstanceOldForm.Problem(previewed) is { } oldForm) throw new AppInstanceException(oldForm);
        if (previewed == preview.Name) throw new AppInstanceException($"The instance '{preview.Name}' cannot preview itself.");
        if (DbDataKit.Dialect.ReleaseChannelNames.IsProduction(Channels, preview.Channel))
            throw new AppInstanceException($"A preview runs on a channel that is not production; '{preview.Name}' names {preview.Channel}, a production channel. Choose the channel its build was published to.");
        if (Get(previewed) is not { } target) throw new AppInstanceException($"There is no instance '{previewed}' to preview. Save it first: a preview is opened by the people who may open the instance it previews.");
        if (target.Previews is { } further) throw new AppInstanceException($"'{previewed}' is itself a preview (of {further}); preview {further} instead.");
        if (target.App != preview.App) throw new AppInstanceException($"'{previewed}' runs the app {target.App}, and the preview '{preview.Name}' runs {preview.App}; a preview runs the app of the instance it previews.");
        if (manifest.Kind == DbDataKit.Apps.AppKind.Portal) throw new AppInstanceException($"The app {preview.App} is a portal, and a portal has no preview.");
        if (preview.Bindings.Count > 0 || preview.PreviewBindings.Count > 0 || preview.Settings.Keys.Any(k => k != PreviewWritesSetting))
            throw new AppInstanceException($"A preview takes its settings and bindings from the instance it previews ({previewed}); its one setting of its own is '{PreviewWritesSetting}'.");
    }

    /// <summary>The instance as it is stored: for a preview, its own fields, without the settings and bindings it takes from the instance it previews (<see cref="Resolve"/> gives those).</summary>
    public AppInstance? Get(string name) =>
        definitions.Current(InstanceKind, name, Kept) is { } version ? Read(version) : null;

    /// <summary>Every instance of the group, whatever channel it runs, as stored.</summary>
    public IReadOnlyList<AppInstance> List() =>
        [.. definitions.CurrentOfKind(InstanceKind, Kept).Select(Read)];

    /// <summary>Why a host name cannot be bound to the instance <paramref name="name"/>, or null when it can: the instance must exist and run a production channel.</summary>
    public string? BindingProblem(string name) =>
        AppInstanceOldForm.Problem(name) ?? (Get(name) is not { } instance ? "it is not a published app instance; save the instance first, or bind the name to another."
            : !DbDataKit.Dialect.ReleaseChannelNames.IsProduction(Channels, instance.Channel) ? $"it runs the channel {instance.Channel}, and only an instance on a production channel is bound to a host name; it is served at its path under the apps module."
            : null);

    /// <summary>
    /// The name a preview of a build of <paramref name="app"/> from the draft <paramref name="draft"/> gets when the person names none: <c>&lt;app&gt;-&lt;draft&gt;</c>, lower-case, with each run of characters a name may not hold
    /// made one '-', and cut to 64 characters (<c>orders</c> and <c>Fix Totals</c> give <c>orders-fix-totals</c>).
    /// </summary>
    public static string PreviewNameOf(string app, string draft)
    {
        var name = System.Text.RegularExpressions.Regex.Replace($"{app}-{draft}".ToLowerInvariant(), "[^a-z0-9_-]+", "-").Trim('-', '_');
        return name.Length <= 64 ? name : name[..64].TrimEnd('-', '_');
    }

    /// <summary>The instances that preview <paramref name="name"/>.</summary>
    public IReadOnlyList<AppInstance> PreviewsOf(string name) => [.. List().Where(i => i.Previews == name)];

    /// <summary>
    /// The instance with the app version it runs (its pin, or its channel's current) and that version's manifest; null when there is no such instance, its app has gone, or it previews an instance that has gone. A preview comes with
    /// the settings and bindings of the instance it previews as they are now, its own <see cref="PreviewWritesSetting"/> in place of that instance's, and that instance's title when it has none.
    /// </summary>
    public ResolvedInstance? Resolve(string name)
    {
        if (definitions.Current(InstanceKind, name, Kept) is not { } stored) return null;
        var instance = Read(stored);
        if (instance.Previews is { } previewed)
        {
            if (Get(previewed) is not { } target) return null;
            var settings = target.Settings.Where(p => p.Key != PreviewWritesSetting).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            if (instance.Settings.TryGetValue(PreviewWritesSetting, out var writes)) settings[PreviewWritesSetting] = writes;
            instance = instance with { Title = instance.Title ?? target.Title, Settings = settings, Bindings = target.Bindings, PreviewBindings = target.PreviewBindings };
        }
        var app = instance.Pin is { } pin ? definitions.Get(AppKind, instance.App, pin) : definitions.Current(AppKind, instance.App, instance.Channel);
        if (app is null) return null;
        var package = AppPackage.Parse(app.Content);
        return new ResolvedInstance(instance, stored.Version, app, AppManifestLoader.Load(package.ManifestYaml).Manifest!, package);
    }

    /// <summary>
    /// Where an instance outside production writes data that production instances use (<see cref="AppDataWarning"/>): for each model its app may write or propose changes to, and whose binding is not a preview binding, the production instances
    /// that use the same copy. None for a production instance, or for a preview, which writes its own draft only. <paramref name="others"/> is every resolved instance, when the caller has them already.
    /// </summary>
    public IReadOnlyList<AppDataWarning> ProductionWrites(AppInstance instance, IEnumerable<ResolvedInstance>? others = null)
    {
        if (instance.Previews is not null || DbDataKit.Dialect.ReleaseChannelNames.IsProduction(Channels, instance.Channel) || ManifestOf(instance) is not { } manifest) return [];
        var production = (others ?? List().Select(i => Resolve(i.Name)).OfType<ResolvedInstance>())
            .Where(r => r.Instance.Name != instance.Name && r.Instance.Previews is null && DbDataKit.Dialect.ReleaseChannelNames.IsProduction(Channels, r.Instance.Channel)).ToList();
        var warnings = new List<AppDataWarning>();
        foreach (var model in manifest.Models.Where(m => m.Entities.Values.Any(o => (o & (DataOperations.Write | DataOperations.ChangeRequest)) != 0)).Select(m => m.Model).Distinct(StringComparer.Ordinal))
        {
            if (instance.StoreWrite(model).Draft is not null) continue;
            var copy = instance.CopyOf(model);
            var users = production.Where(r => r.Instance.CopyOf(model) == copy && r.Manifest.Models.Any(m => m.Model == model)).Select(r => r.Instance.Name).Order(StringComparer.Ordinal).ToList();
            if (users.Count > 0) warnings.Add(new AppDataWarning(model, copy, instance.Bindings.ContainsKey(model), users));
        }
        return warnings;
    }

    /// <summary>The manifest of the app version the instance runs: its pin, or its channel's current one; null when the app has none.</summary>
    private AppManifest? ManifestOf(AppInstance instance) =>
        (instance.Pin is { } pin ? definitions.Get(AppKind, instance.App, pin) : definitions.Current(AppKind, instance.App, instance.Channel)) is { } app
            ? AppManifestLoader.Load(AppPackage.Parse(app.Content).ManifestYaml).Manifest
            : null;

    /// <summary>The apps published to the channel, each with the version it serves.</summary>
    public IReadOnlyList<DefinitionVersion> Apps(string channel = DefinitionStore.Production) => definitions.CurrentOfKind(AppKind, channel);

    /// <summary>Every stored version of an app, oldest first (a retired or rolled-back version stays).</summary>
    public IReadOnlyList<DefinitionVersion> AppVersions(string app) => definitions.Versions(AppKind, app);

    /// <summary>
    /// Moves the channel's current version of an app: to <paramref name="version"/>, or back to the one before the current. Instances that pin a version do not move; the others serve the new current at once
    /// (a trusted app still needs an approval standing for the version's bytes).
    /// </summary>
    public DefinitionVersion MoveApp(string app, string by, int? version = null, string channel = DefinitionStore.Production)
    {
        if (definitions.Current(AppKind, app, channel) is null) throw new AppInstanceException($"The app '{app}' is not published to {channel}.");
        try
        {
            if (version is { } wanted)
            {
                if (definitions.Get(AppKind, app, wanted) is null) throw new AppInstanceException($"The app '{app}' has no version {wanted}.");
                return definitions.Switch(AppKind, app, wanted, by, channel);
            }
            return definitions.Rollback(AppKind, app, by, channel);
        }
        catch (Exception ex) when (ex is DefinitionRejectedException or DefinitionNotFoundException)
        {
            throw new AppInstanceException(ex.Message, ex);
        }
    }

    /// <summary>Stops serving an app in the channel (its versions and approvals stay). Refused while an instance in the channel is an instance of it: remove or move those first.</summary>
    public bool RetireApp(string app, string by, string channel = DefinitionStore.Production)
    {
        var users = List().Where(i => i.App == app && i.Channel == channel).Select(i => i.Name).ToList();
        if (users.Count > 0) throw new AppInstanceException($"The app '{app}' still has instances in {channel}: {string.Join(", ", users)}. Remove them first (apps instance-remove).");
        return definitions.Retire(AppKind, app, by, channel);
    }

    /// <summary>Stops serving an instance (its address answers 404; its history and its storage stay). Refused while a portal mounts it or a preview previews it; navigation sets simply stop showing it.</summary>
    public bool RetireInstance(string name, string by)
    {
        var portals = List().Where(i => i.Name != name).Select(i => Resolve(i.Name)).Where(r => r?.Manifest.Portal?.Mounts.Any(m => m.App == name) == true).Select(r => r!.Instance.Name).ToList();
        if (portals.Count > 0) throw new AppInstanceException($"The instance '{name}' is mounted by the portal instance(s) {string.Join(", ", portals)}. Remove or change those first.");
        var previews = PreviewsOf(name).Select(i => i.Name).ToList();
        if (previews.Count > 0) throw new AppInstanceException($"The instance '{name}' is previewed by {string.Join(", ", previews)}. Remove those previews first.");
        return definitions.Retire(InstanceKind, name, by, Kept);
    }

    /// <summary>Stops serving a navigation set (instances are not touched).</summary>
    public bool RetireNavigation(string name, string by, string channel = DefinitionStore.Production) => definitions.Retire(NavigationKind, name, by, channel);

    /// <summary>The origins of an <c>embed.allowed_origins</c> value, or null with <paramref name="problem"/> set. Each is a bare http(s) origin: no path, no wildcard, nothing that could add a directive to the header.</summary>
    public static IReadOnlyList<string>? EmbedOrigins(string? value, out string? problem)
    {
        problem = null;
        var origins = new List<string>();
        foreach (var part in (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Uri.TryCreate(part, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.AbsolutePath != "/" || part.EndsWith('/') || part.Any(c => c is ';' or ' ' or '*' or '\'' or '"' || char.IsControl(c)) || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0)
            { problem = $"'{part}' is not an origin for {EmbedSetting}: use scheme, host and optional port, such as https://portal.example.com."; return null; }
            origins.Add(uri.GetLeftPart(UriPartial.Authority));
        }
        return origins;
    }

    public DefinitionVersion SaveNavigation(NavigationSet set, string by, string channel = DefinitionStore.Production, string? note = null)
    {
        if (!AppManifestLoader.NameRule.IsMatch(set.Name)) throw new AppInstanceException($"A navigation set's name is lower-case letters, digits, '-' and '_', starting with a letter or digit; '{set.Name}' is not.");
        if (string.IsNullOrWhiteSpace(set.Title)) throw new AppInstanceException("A navigation set needs a title.");
        if (set.Entries.Count == 0) throw new AppInstanceException("A navigation set lists at least one instance.");
        if (set.Entries.Count > MaximumNavigationEntries) throw new AppInstanceException($"A navigation set has at most {MaximumNavigationEntries} entries.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in set.Entries)
        {
            if (!seen.Add(entry.Instance)) throw new AppInstanceException($"'{entry.Instance}' is listed twice in the set '{set.Name}'.");
            if (AppInstanceOldForm.Problem(entry.Instance) is { } oldForm) throw new AppInstanceException(oldForm);
            if (Get(entry.Instance) is null) throw new AppInstanceException($"'{entry.Instance}' is not an instance; save it before listing it in a set.");
        }
        var node = new JsonObject
        {
            ["title"] = set.Title,
            ["entries"] = new JsonArray(set.Entries.Select(e => (JsonNode)new JsonObject { ["instance"] = e.Instance, ["label"] = e.Label, ["icon"] = e.Icon }).ToArray()),
        };
        // each entry is checked above; instances are kept apart from the channels, so the set names no dependency the store would look up in its channel
        return definitions.Publish(NavigationKind, set.Name, node.ToJsonString(), by, [], note, channel);
    }

    public IReadOnlyList<NavigationSet> NavigationSets(string channel = DefinitionStore.Production) =>
        [.. definitions.CurrentOfKind(NavigationKind, channel).Select(v => ReadNavigation(v.Name, v.Content))];

    private static NavigationSet ReadNavigation(string name, string content)
    {
        var node = JsonNode.Parse(content)!;
        return new NavigationSet(name, (string)node["title"]!, [.. node["entries"]!.AsArray().Select(e => new NavigationEntry((string)e!["instance"]!, (string?)e["label"], (string?)e["icon"]))]);
    }

    private static string Write(AppInstance instance)
    {
        var node = new JsonObject { ["app"] = instance.App, ["channel"] = instance.Channel, ["previews"] = instance.Previews, ["pin"] = instance.Pin, ["title"] = instance.Title };
        node["settings"] = new JsonObject(instance.Settings.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value)));
        node["bindings"] = AppBindingsJson.Write(instance.Bindings, instance.PreviewBindings);
        return node.ToJsonString();
    }

    private AppInstance Read(DefinitionVersion version) => Read(version, keptAddresses: false);

    // every instance this program writes names its channel; a hand-made one with none runs the first production channel
    private AppInstance Read(DefinitionVersion version, bool keptAddresses)
    {
        if (version.Format > InstanceFormat)
            throw new AppInstanceException($"The instance '{version.Name}' is in format {version.Format}, and this program reads format {InstanceFormat} of app-instance. Upgrade this program; the definition was written by a newer version.");
        var node = JsonNode.Parse(version.Content)!;
        // an instance that kept its own addresses: the names an instance is served at are host bindings now, and the instance is refused until it is saved again without them
        if (node["addresses"] is not null && !keptAddresses)
            throw new AppInstanceException($"The instance '{version.Name}' was stored with its own addresses, which this program does not read: the names an instance is served at are host bindings, kept in {HostBindings.FileName}. " +
                $"Save the instance again (the Apps screen, `PUT /api/v1/app-instances/{version.Name}` or `apps instance-save`), and bind its names in {HostBindings.WhereEdited}.");
        static Dictionary<string, string> Map(JsonNode? n) => n is JsonObject o ? o.ToDictionary(p => p.Key, p => (string)p.Value!) : [];
        var (bindings, previewBindings) = AppBindingsJson.Read(node["bindings"] as JsonObject);
        return new AppInstance(version.Name, (string)node["app"]!, node["pin"] is { } pin ? (int)pin : null, (string?)node["title"], Map(node["settings"]), bindings,
            (string?)node["channel"] ?? Channels.ProductionChannels[0], (string?)node["previews"]) { PreviewBindings = previewBindings };
    }
}
