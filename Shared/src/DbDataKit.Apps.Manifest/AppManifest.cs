namespace DbDataKit.Apps;

/// <summary>Where an app's code runs (plan 26 section 2): in a sandboxed document of the host (no cookies, no storage), or on an origin of its own (a subdomain or custom domain of its instance).</summary>
public enum AppOrigin { Sandbox, Own }

/// <summary>Whether the host draws its header and navigation around the app.</summary>
public enum AppChrome { Shell, None }

/// <summary>What an app is (plan 26 section 4a): an app, or a portal, the host other apps are mounted into.</summary>
public enum AppKind { App, Portal }

/// <summary>What the manifest asks for (plan 26 section 2b): sandboxed (the default), or trusted, which an administrator must approve for the exact version before it runs.</summary>
public enum AppTrust { Sandbox, Trusted }

/// <summary>The outside origins an app asks to reach, by what it uses them for. Everything else is refused by the browser. Each entry is an origin (<c>https://api.contoso.com</c>, or <c>wss://</c> for a connection, with an optional <c>*.</c> in front of the host); the manifest only asks, an administrator approves.</summary>
public sealed record AppEgress(
    IReadOnlyList<string> Connect,
    IReadOnlyList<string> Script,
    IReadOnlyList<string> Style,
    IReadOnlyList<string> Img,
    IReadOnlyList<string> Font,
    IReadOnlyList<string> Media,
    IReadOnlyList<string> Frame,
    IReadOnlyList<string> Form)
{
    public static readonly AppEgress None = new([], [], [], [], [], [], [], []);

    /// <summary>The directives and their lists, in the order the policy writes them.</summary>
    public IEnumerable<(string Key, string Directive, IReadOnlyList<string> Origins)> Directives()
    {
        yield return ("connect", "connect-src", Connect);
        yield return ("script", "script-src", Script);
        yield return ("style", "style-src", Style);
        yield return ("img", "img-src", Img);
        yield return ("font", "font-src", Font);
        yield return ("media", "media-src", Media);
        yield return ("frame", "frame-src", Frame);
        yield return ("form", "form-action", Form);
    }

    public IEnumerable<string> All => Directives().SelectMany(d => d.Origins).Distinct(StringComparer.Ordinal);
}

/// <summary>
/// What an app may do with an entity. <see cref="ChangeRequest"/> (plan 26 AP19) is proposing a change that waits for approval and is never applied by the app's own call, even where the model would apply a write at once;
/// it is read plus propose. <see cref="Write"/> includes both, so an entity with write needs no <c>change request</c>.
/// </summary>
[Flags]
public enum DataOperations { None = 0, Read = 1, Write = 2, ChangeRequest = 4 }

public static class DataOperationsText
{
    /// <summary>The words the about page, the approval list and the screens use: "read", "read and write", "read and change request" or "nothing".</summary>
    public static string Describe(this DataOperations operations) =>
        operations.HasFlag(DataOperations.Write) ? "read and write"
        : operations.HasFlag(DataOperations.ChangeRequest) ? "read and change request"
        : operations.HasFlag(DataOperations.Read) ? "read" : "nothing";
}

/// <summary>The entities of one Store model an app uses, and what it may do with each. The app's scoped token is the intersection of this and what the signed-in person may do.</summary>
public sealed record AppModelUse(string Model, IReadOnlyDictionary<string, DataOperations> Entities);

/// <summary>The app storage an app asks for (plan 26 section 2a): per person and per instance, within <see cref="QuotaMb"/> for the instance. An app that declares none gets none.</summary>
public sealed record AppStorageUse(bool User, bool Instance, int QuotaMb)
{
    public const int DefaultQuotaMb = 10;
    public const int MaximumQuotaMb = 1024;
    public static readonly AppStorageUse None = new(false, false, DefaultQuotaMb);
}

/// <summary>An app's manifest (<c>app/1</c>). <see cref="Entry"/> is the code app's entry point; <see cref="Views"/> are declarative view specs; an app has at least one of them.</summary>
public sealed record AppManifest(
    string Name,
    string? Title,
    string? Description,
    string Version,
    string? Entry,
    IReadOnlyList<string> Views,
    AppOrigin Origin,
    AppChrome Chrome,
    IReadOnlyList<AppModelUse> Models,
    IReadOnlyList<string> SemanticModels,
    IReadOnlyList<string> Roles,
    AppTrust Trust = AppTrust.Sandbox,
    AppEgress? Egress = null,
    AppKind Kind = AppKind.App,
    PortalSpec? Portal = null,
    AppStorageUse? Storage = null,
    IReadOnlyList<CustomView>? CustomViewList = null,
    IReadOnlyList<string>? RunnerTaskList = null)
{
    /// <summary>
    /// The tasks of the linked Runner group a <c>task</c> action of the app's views may start, as <c>package/task</c> (<c>billing/resend-invoice</c>); empty when it lists none. The task runs in the channel the
    /// app's views are served from. Design: docs/apps.md#tasks-an-app-may-start
    /// </summary>
    public IReadOnlyList<string> RunnerTasks => RunnerTaskList ?? [];

    /// <summary>Whether the manifest lists <paramref name="package"/>/<paramref name="task"/> under <c>runner</c>.</summary>
    public bool ListsTask(string package, string task) => RunnerTasks.Contains($"{package}/{task}", StringComparer.Ordinal);

    /// <summary>The custom views the manifest declares under <c>views</c> (a widget or a page that is code of the app), in the order written; empty when it has none.</summary>
    public IReadOnlyList<CustomView> CustomViews => CustomViewList ?? [];

    public AppStorageUse StorageUse => Storage ?? AppStorageUse.None;

    public const string FormatId = "app/1";
}
