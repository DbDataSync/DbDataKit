namespace DbDataKit.Views;

/// <summary>
/// The format of a page, <c>page/1</c>: one document format for every kind of page (<see cref="PageKinds"/>), whose first key is <c>schema: page/1</c>. The shared core (widget types, query forms,
/// layout types, selector conditions) is versioned with it: a change to any of them is the next number, and a document is written in the lowest number that can say it.
/// Design: docs/pages.md#one-format-with-a-kind
/// </summary>
public static class ViewsFormat
{
    /// <summary>The format's name, the part of the header before the slash.</summary>
    public const string Name = "page";

    /// <summary>The key that holds the header (<c>schema: page/1</c>).</summary>
    public const string HeaderKey = "schema";

    /// <summary>The key of the formats a page replaced (<c>dashboard/1</c>, <c>report/1</c>): a file that has it is refused naming the file.</summary>
    public const string RetiredKey = "schemaVersion";

    /// <summary>The number this program writes and reads.</summary>
    public const int Current = 1;

    /// <summary>The oldest number this program still reads (N and N-1, plan 24 section 2.4).</summary>
    public const int Previous = 1;

    /// <summary>The header of a number: <c>page/1</c>.</summary>
    public static string Header(int number = Current) => $"{Name}/{number.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>The number a header names (<c>page/3</c> is 3); null when the text is not a header of this format.</summary>
    public static int? NumberOf(string header) =>
        header.StartsWith(Name + "/", StringComparison.Ordinal) && int.TryParse(header.AsSpan(Name.Length + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) && number >= 1
            ? number : null;

    /// <summary>The words of a refusal for a page in a number this program does not read, naming the file and both numbers.</summary>
    public static string Refusal(string file, int number) =>
        number > Current
            ? $"the page '{file}' is in format {Header(number)}, and this program reads {Header(Current)}. Upgrade this program; the file was written by a newer version."
            : $"the page '{file}' is in format {Header(number)}, which this program does not read (it reads {Header(Previous)} to {Header(Current)}).";

    /// <summary>
    /// The words of a refusal for a file in a format a page replaced: a <c>dashboard/1</c> or <c>report/1</c> file (it says <c>schemaVersion</c>), named with what to write instead.
    /// </summary>
    public static string RetiredRefusal(string file, string? kind) =>
        $"'{file}' is a {(kind is PageKinds.Report ? "report/1" : kind is PageKinds.Dashboard ? "dashboard/1" : "dashboard/1 or report/1")} file, which this program no longer reads: dashboards and reports are {Header()} documents now.";

    /// <summary>What to change in a retired file to make it a page.</summary>
    public const string RetiredFix = "Write `schema: page/1` in place of `schemaVersion: 1`, keep `kind`, and write `type: external` for each `embed` widget.";
}

/// <summary>The kinds of a page: what it is for. The catalog, the create flows and the registry list and filter by it. Design: docs/pages.md#one-format-with-a-kind</summary>
public static class PageKinds
{
    public const string Dashboard = "dashboard";
    public const string Report = "report";

    /// <summary>Every kind, in the order the create flows offer them.</summary>
    public static IReadOnlyList<string> All { get; } = [Dashboard, Report];

    /// <summary>The kind's name as a document says it.</summary>
    public static string Name(ViewKind kind) => kind == ViewKind.Report ? Report : Dashboard;

    /// <summary>The folder of a Build project or an app's source that holds the pages of kind <c>dashboard</c>.</summary>
    public const string DashboardsFolder = "dashboards";

    /// <summary>The folder of a Build project or an app's source that holds the pages of kind <c>report</c>.</summary>
    public const string ReportsFolder = "reports";

    /// <summary>The project folder of a kind: <c>dashboards</c> or <c>reports</c>.</summary>
    public static string ProjectFolder(ViewKind kind) => kind == ViewKind.Report ? ReportsFolder : DashboardsFolder;

    /// <summary>The kind a page's text says at its top (<c>kind:</c>), read without the rest of the checks; null when the text does not read or names no kind.</summary>
    public static string? OfText(string text)
    {
        var diagnostics = new List<DbDataKit.Config.Yaml.ConfigDiagnostic>();
        var root = DbDataKit.Config.Yaml.JsonInput.ReadByExtension(text, text.AsSpan().TrimStart().StartsWith("{") ? "page.json" : "page.yaml", diagnostics);
        return root is DbDataKit.Config.Yaml.YamlMapping map && map.Get("kind") is DbDataKit.Config.Yaml.YamlScalar { Value: var kind } && Parse(kind) is not null ? kind : null;
    }

    /// <summary>The kind a document's name says; null for a word that is no kind.</summary>
    public static ViewKind? Parse(string? kind) => kind switch { Dashboard => ViewKind.Dashboard, Report => ViewKind.Report, _ => null };
}
