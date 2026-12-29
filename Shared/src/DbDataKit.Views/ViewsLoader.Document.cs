using System.Globalization;
using System.Text.RegularExpressions;
using DbDataKit.Config.Yaml;

namespace DbDataKit.Views;

public static partial class ViewsLoader
{
    private static readonly Regex DurationRule = new("^[1-9][0-9]*[smh]$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private sealed partial class Reader
    {
        /// <summary>The kind the caller wants; null accepts either.</summary>
        public ViewKind? Expected { get; init; }

        private ViewKind kind;
        private readonly List<ViewParameter> parameters = [];
        /// <summary>The field groups of the document (or the ones a widgets map is given), by name; null when a widgets map is read alone with none.</summary>
        private IReadOnlyDictionary<string, ViewGroup>? groups;

        // ---- the document ----

        public ViewDocument? Read(YamlNode root)
        {
            if (root is not YamlMapping map) { Bad(ViewsCodes.InvalidValue, root, "", "A page is a mapping with `schema: page/1`, `kind`, `title`, `widgets` and `layouts`."); return null; }

            var fileKind = PageKinds.Parse((map.Get("kind") as YamlScalar)?.Value);
            if (!CheckFormat(map)) return null;
            var kindNode = map.Get("kind");
            if (kindNode is null) { Add(ViewsCodes.MissingKey, map, "Required key `kind` is missing.", $"Add `kind:`, one of: {string.Join(", ", PageKinds.All)}.", "kind"); return null; }
            if (fileKind is null) { Bad(ViewsCodes.InvalidValue, kindNode, "kind", $"`kind` is one of: {string.Join(", ", Choices["kind"])}."); return null; }
            if (Expected is { } want && want != fileKind)
            {
                var is_ = PageKinds.Name(fileKind.Value);
                var wants = PageKinds.Name(want);
                Bad(ViewsCodes.WrongKind, kindNode, "kind", $"'{File}' is a {is_}, not a {wants}.", $"Read it as a {is_} (`{is_} validate`).");
                return null;
            }
            kind = fileKind.Value;
            var self = PageKinds.Name(kind);
            var other = kind == ViewKind.Dashboard ? PageKinds.Report : PageKinds.Dashboard;

            CheckKeysAt(map, Keys[self], $"a {self}", "", e =>
            {
                if (!Keys[other].Contains(e.Key.Value)) return false;
                Bad(ViewsCodes.KeyOfOtherKind, e.Key, e.Key.Value, kind == ViewKind.Report
                    ? $"`{e.Key.Value}` belongs to a dashboard; a report is a run and has no `{e.Key.Value}`."
                    : $"`{e.Key.Value}` belongs to a report; a dashboard has no `{e.Key.Value}`.", $"Keys of a {self}: {string.Join(", ", Keys[self])}.");
                return true;
            });

            var title = map.Get("title") is { } t ? Text(t, "title", "`title`") : MissingKey(map, "title");
            if (map.Get("parameters") is { } p) ReadParameters(p);
            string? font = null;
            if (map.Get("theme") is { } theme && Map(theme, "theme", "`theme`", map) is { } tm)
            {
                CheckKeysAt(tm, Keys["theme"], "`theme`", "theme");
                if (tm.Get("font") is { } f) font = Choice(f, "theme.font", "`theme.font` (a bundled family)", Choices["font"]);
            }

            var locale = map.Get("locale") is { } loc ? Choice(loc, "locale", "`locale` (the language numbers and dates are written in)", Choices["locale"]) : null;

            string? refresh = null, kioskLayout = null; YamlNode? kioskNode = null;
            bool? strict = null, cover = null; int? pages = null, rows = null;
            if (kind == ViewKind.Dashboard)
            {
                if (map.Get("refresh") is { } r && Map(r, "refresh", "`refresh`", map) is { } rm)
                {
                    CheckKeysAt(rm, Keys["refresh"], "`refresh`", "refresh");
                    var every = Required(rm, "every", "refresh");
                    if (every is YamlScalar { Value: var v } && DurationRule.IsMatch(v)) refresh = v;
                    else if (every is not null) Bad(ViewsCodes.InvalidValue, every, "refresh.every", "`every` is a duration: a whole number and s, m or h (30s, 5m, 1h).");
                }
                if (map.Get("kiosk") is { } k && Map(k, "kiosk", "`kiosk`", map) is { } km)
                {
                    CheckKeysAt(km, Keys["kiosk"], "`kiosk`", "kiosk");
                    if (km.Get("layout") is { } kl) { kioskLayout = Name(kl, "kiosk.layout", "`kiosk.layout`"); kioskNode = kl; }
                }
            }
            else
            {
                if (map.Get("strict") is { } s) strict = Flag(s, "strict", "`strict`");
                if (map.Get("limits") is { } l && Map(l, "limits", "`limits`", map) is { } lm)
                {
                    CheckKeysAt(lm, Keys["limits"], "`limits`", "limits");
                    if (lm.Get("pages") is { } lp) pages = Whole(lp, "limits.pages", "`limits.pages`", 1, 500);
                    if (lm.Get("rows") is { } lr) rows = Whole(lr, "limits.rows", "`limits.rows`", 1, 100_000);
                }
                if (map.Get("cover") is { } c && Map(c, "cover", "`cover`", map) is { } cm)
                {
                    CheckKeysAt(cm, Keys["cover"], "`cover`", "cover");
                    if (cm.Get("parameters") is { } cp) cover = Flag(cp, "cover.parameters", "`cover.parameters`");
                }
            }

            if (map.Get("groups") is { } gr) groups = ReadGroups(gr);
            var widgets = map.Get("widgets") is { } w ? ReadWidgets(w) : MissingList<ViewWidget>(map, "widgets");
            if (map.Get("links") is { } lk) ReadLinks(lk, widgets);
            ResolveLinkRefs();
            var layouts = map.Get("layouts") is { } ls ? ReadLayouts(ls, widgets) : MissingList<ViewLayout>(map, "layouts");
            if (kind == ViewKind.Report && widgets is not null)
                foreach (var external in widgets.Where(w => w.Type == ExternalWidget))
                    Diagnostics.Add(DefaultDiagnosticCatalog.Instance.Create(ViewsCodes.ExternalInReport, File, external.Line, external.Column,
                        "A report has no `external` widget: a report is paged and exported, and a frame is neither.", "Put the external widget in a dashboard, or link to the report server's report from a text widget.", J(J("widgets", external.Id), "type")));
            if (title is null || widgets is null || layouts is null || Diagnostics.HasErrors()) return null;

            CheckDocument(map, widgets, layouts, kioskLayout, kioskNode);
            if (Diagnostics.HasErrors()) return null;
            return new ViewDocument(kind, title, parameters, widgets, layouts, font, refresh, kioskLayout, strict, pages, rows, cover, locale, links, groups);
        }

        private string? MissingKey(YamlMapping map, string key)
        {
            Add(ViewsCodes.MissingKey, map, $"Required key `{key}` is missing.", $"Add `{key}:`.", key);
            return null;
        }

        private List<T>? MissingList<T>(YamlMapping map, string key)
        {
            MissingKey(map, key);
            return null;
        }

        /// <summary>
        /// <c>schema</c>: <c>page/N</c> with a number this program reads; a newer one is refused naming the file and both numbers. A file that says <c>schemaVersion</c> is of a format a page
        /// replaced (<c>dashboard/1</c>, <c>report/1</c>) and is refused naming the file and what to write.
        /// </summary>
        private bool CheckFormat(YamlMapping map)
        {
            var node = map.Get(ViewsFormat.HeaderKey);
            if (node is null && map.Get(ViewsFormat.RetiredKey) is { } retired)
            { Bad(ViewsCodes.FormatRetired, retired, ViewsFormat.RetiredKey, ViewsFormat.RetiredRefusal(File, (map.Get("kind") as YamlScalar)?.Value), ViewsFormat.RetiredFix); return false; }
            if (node is null) { Add(ViewsCodes.MissingKey, map, $"Required key `{ViewsFormat.HeaderKey}` is missing.", $"Write `{ViewsFormat.HeaderKey}: {ViewsFormat.Header()}` first.", ViewsFormat.HeaderKey); return false; }
            if (map.Get(ViewsFormat.RetiredKey) is { } both)
            { Bad(ViewsCodes.UnknownKey, both, ViewsFormat.RetiredKey, $"`{ViewsFormat.RetiredKey}` belongs to the formats a page replaced; a page says its format in `{ViewsFormat.HeaderKey}` alone.", $"Remove `{ViewsFormat.RetiredKey}`."); return false; }
            if (node is not YamlScalar s || ViewsFormat.NumberOf(s.Value) is not { } number)
            { Bad(ViewsCodes.FormatInvalid, node, ViewsFormat.HeaderKey, $"`{ViewsFormat.HeaderKey}` is `{ViewsFormat.Name}/` and a positive whole number.", $"Write `{ViewsFormat.HeaderKey}: {ViewsFormat.Header()}`."); return false; }
            if (number > ViewsFormat.Current) { Bad(ViewsCodes.FormatNewer, node, ViewsFormat.HeaderKey, ViewsFormat.Refusal(File, number), "Upgrade this program; the file was written by a newer version."); return false; }
            if (number < ViewsFormat.Previous) { Bad(ViewsCodes.FormatNewer, node, ViewsFormat.HeaderKey, ViewsFormat.Refusal(File, number)); return false; }
            return true;
        }

        // ---- parameters ----

        private void ReadParameters(YamlNode node)
        {
            if (Seq(node, "parameters", "`parameters`", node, 0, MaximumParameters) is not { } list) return;
            for (var i = 0; i < list.Items.Count; i++)
            {
                var path = I("parameters", i);
                if (Map(list.Items[i], path, "A parameter", list) is not { } m) continue;
                CheckKeysAt(m, Keys["parameter"], "a parameter", path);
                var nameNode = Required(m, "name", path);
                var name = nameNode is null ? null : Name(nameNode, J(path, "name"), "A parameter's `name`");
                var typeNode = Required(m, "type", path);
                var type = typeNode is null ? null : Choice(typeNode, J(path, "type"), "A parameter's `type`", Choices["parameterType"]);
                string? @for = m.Get("for") is { } f ? Field(f, J(path, "for"), "`for` (the attribute the parameter is a value of)") : null;
                var many = m.Get("many") is { } mn && Flag(mn, J(path, "many"), "`many`") == true;
                var required = m.Get("required") is { } rq && Flag(rq, J(path, "required"), "`required`") == true;
                var label = m.Get("label") is { } lb ? Text(lb, J(path, "label"), "`label`") : null;
                if (m.Get("default") is { } d && type is not null) CheckDefault(d, many, type, J(path, "default"));
                if (name is null || type is null) continue;
                if (!declared.Add(name)) { Bad(ViewsCodes.DuplicateName, nameNode!, J(path, "name"), $"The parameter `{name}` is declared twice."); continue; }
                parameters.Add(new ViewParameter(name, type, @for, many, required, m.Get("default") is not null, label, m.Line, m.Get("default") is { } dflt ? ViewsLoader.ToJson(dflt) : null));
            }
        }

        private void CheckDefault(YamlNode node, bool many, string type, string path)
        {
            if (many)
            {
                if (node is not YamlSequence list) { Bad(ViewsCodes.InvalidValue, node, path, "A parameter with `many: true` has a list as its default."); return; }
                foreach (var item in list.Items) CheckDefaultValue(item, type, path);
            }
            else if (node is YamlSequence) Bad(ViewsCodes.InvalidValue, node, path, "A default is one value; make the parameter `many: true` for a list.");
            else CheckDefaultValue(node, type, path);
        }

        private void CheckDefaultValue(YamlNode node, string type, string path)
        {
            if (node is not YamlScalar s) { Bad(ViewsCodes.InvalidValue, node, path, "A default value is a plain value."); return; }
            var fits = type switch
            {
                "integer" => !s.Quoted && long.TryParse(s.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _),
                "number" => !s.Quoted && double.TryParse(s.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out _),
                "boolean" => !s.Quoted && s.Value is "true" or "false",
                _ => true,
            };
            if (!fits) Bad(ViewsCodes.InvalidValue, node, path, $"`{s.Value}` is not a value of type {type}.");
        }

    }
}
