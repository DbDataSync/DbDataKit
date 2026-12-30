using System.Globalization;
using System.Text.RegularExpressions;
using DbDataKit.Cli;
using DbDataKit.Config.Yaml;
using DbDataKit.Scripting.Abstractions;

namespace DbDataKit.Actions;

/// <summary>What reading an action's file gave: the definition when it has no error, and every finding with its file and line.</summary>
public sealed record ActionLoadResult(ActionDefinition? Definition, IReadOnlyList<ConfigDiagnostic> Diagnostics)
{
    public bool Ok => Definition is not null;
}

/// <summary>
/// The strict reader of <c>action/1</c>: an unknown key is refused naming it (with the nearest known key), a newer format is refused naming the file and both numbers, and every finding names the file, the line and the
/// column. What a declarative action names in a Store model is checked by <see cref="DeclarativeCheck"/> against the model.
/// Design: Shared/src/DbDataKit.Actions/README.md
/// </summary>
public static partial class ActionDefinitionLoader
{
    public const string BadAction = "DBD-ACT-001";
    public const string FormatNumber = "DBD-ACT-002";

    public static readonly string[] Keys = [ActionDefinition.Kind, "name", "title", "description", "parameters", "output", "role", "code", "declarative"];
    public static readonly string[] ValueKeys = ["name", "type", "required", "description", "options"];
    public static readonly string[] CodeKeys = ["language", "effect", "traits", "connection"];
    public static readonly string[] DeclarativeKeys = ["model", "entity", "key", "where", "state", "from_state", "to_state", "fields"];

    /// <summary>The names of <see cref="ParameterTypes.Values"/> as a file writes them.</summary>
    public static readonly string[] TypeNames = [.. ParameterTypes.Values.Select(ParameterTypes.NameOf)];

    /// <summary>The names of <see cref="ScriptLanguage"/> as a file writes them.</summary>
    public static readonly string[] LanguageNames = [.. Enum.GetNames<ScriptLanguage>().Select(n => n.ToLowerInvariant())];

    [GeneratedRegex("^[a-z][a-z0-9-]{0,62}$")]
    private static partial Regex ActionNameRule();

    [GeneratedRegex("^[a-z][a-z0-9_]{0,62}$")]
    private static partial Regex ValueNameRule();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,127}$")]
    private static partial Regex WordRule();

    [GeneratedRegex(@"^\s*([A-Za-z_][A-Za-z0-9_]*)\s*(=|!=)\s*(caller\.[a-z][a-z0-9_]*|input\.[a-z][a-z0-9_]*|'[^']*'|-?[0-9]+(?:\.[0-9]+)?)\s*$")]
    private static partial Regex ConditionRule();

    [GeneratedRegex(@"\s+and\s+", RegexOptions.IgnoreCase)]
    private static partial Regex AndRule();

    /// <summary>Whether a text is a name an action may have: lower-case letters, digits and <c>-</c>, starting with a letter (it is also the command's verb and the file's name).</summary>
    public static bool IsName(string text) => ActionNameRule().IsMatch(text);

    /// <summary>The JSON schema of the file (the Workspace's form of <c>actions/*.yaml</c>).</summary>
    public static string Schema()
    {
        using var stream = typeof(ActionDefinitionLoader).Assembly.GetManifestResourceStream("DbDataKit.Actions.schemas.action.schema.json")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>The <c>action: N</c> a text says, or null when it does not say.</summary>
    public static int? FormatOf(string text)
    {
        var diagnostics = new List<ConfigDiagnostic>();
        return StrictYamlReader.Read(text.TrimStart('\uFEFF'), "action.yaml", diagnostics) is YamlMapping map && map.Get(ActionDefinition.Kind) is YamlScalar { Quoted: false } s
            && int.TryParse(s.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 1 ? number : null;
    }

    public static ActionLoadResult Load(string yaml, string file)
    {
        var diags = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(yaml.TrimStart('\uFEFF'), file, diags);
        if (root is null && !diags.HasErrors()) diags.Add(DefaultDiagnosticCatalog.Instance.Create(BadAction, file, 1, 1, "The action file is empty.", "Write `action: 1`, a `name`, and a `code` or a `declarative` section."));
        if (root is null || diags.HasErrors()) return new(null, diags);
        var definition = new Reader(file, diags).Read(root);
        return new(diags.HasErrors() ? null : definition, diags);
    }

    private sealed class Reader(string fileName, List<ConfigDiagnostic> diags) : YamlFieldReader(fileName, diags)
    {
        private void Bad(YamlNode at, string message, string? fix = null) => Add(BadAction, at, message, fix);

        public ActionDefinition? Read(YamlNode root)
        {
            if (root is not YamlMapping map) { Bad(root, "An action is a mapping with `action: 1`, a `name`, and a `code` or a `declarative` section."); return null; }
            if (!CheckFormat(map)) return null;
            CheckKeys(map, Keys, "an action");

            var name = Scalar(map, "name", required: true, map);
            if (name is not null && !IsName(name.Value)) { Bad(name, $"`{name.Value}` is not an action's name: lower-case letters, digits and '-', starting with a letter, at most 63.", "Example: `submit-claim`."); name = null; }
            var parameters = Values(map, "parameters") ?? [];
            var output = Values(map, "output");
            var role = Scalar(map, "role", required: false, map);
            if (role is not null && !ActionNameRule().IsMatch(role.Value)) { Bad(role, $"`{role.Value}` is not a role's name: lower-case letters, digits and '-'.", "Example: `viewer`."); role = null; }

            var codeNode = map.Get("code");
            var declarativeNode = map.Get("declarative");
            if (codeNode is null && declarativeNode is null) { Bad(map, "The action has no body: write a `code` section (C# or SQL in a file beside this one) or a `declarative` section (a change of one Store row)."); return null; }
            if (codeNode is not null && declarativeNode is not null) { Bad(declarativeNode, "An action has one body: a `code` section or a `declarative` section, not both."); return null; }
            var code = codeNode is null ? null : Code(codeNode);
            var declarative = declarativeNode is null ? null : Declarative(declarativeNode, parameters);
            if (name is null || (code is null && declarative is null)) return null;
            return new ActionDefinition(name.Value, Text(map, "title"), Text(map, "description"), parameters, output, role?.Value, code, declarative);
        }

        private bool CheckFormat(YamlMapping map)
        {
            var node = map.Get(ActionDefinition.Kind);
            if (node is null) { Add(FormatNumber, map, "`action` is missing: the file says which format of action it is in.", "Add `action: 1`."); return false; }
            if (node is not YamlScalar { Value: var text } || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var format) || format < 1)
            { Add(FormatNumber, node, "`action` must be a positive whole number."); return false; }
            if (format == ActionDefinition.Version) return true;
            Add(FormatNumber, node, format > ActionDefinition.Version
                ? $"The action '{File}' is in format {format}, and this program reads format {ActionDefinition.Version} of action. Upgrade this program; the file was written by a newer version."
                : $"The action '{File}' is in format {format}, which this program does not read (it reads format {ActionDefinition.Version} of action).",
                format > ActionDefinition.Version ? $"Upgrade the tool, or write the file in format {ActionDefinition.Version}." : null);
            return false;
        }

        private string? Text(YamlMapping map, string key)
        {
            if (map.Get(key) is not { } node) return null;
            if (node is YamlScalar { Value.Length: > 0 and <= 2000 } s && !s.Value.Any(c => char.IsControl(c) && c != '\n')) return s.Value;
            Bad(node, $"`{key}` is text of at most 2000 characters.");
            return null;
        }

        private List<ActionValue>? Values(YamlMapping map, string key)
        {
            if (map.Get(key) is not { } node) return null;
            if (node is not YamlSequence seq) { Bad(node, $"`{key}` is a list of values, each with a `name` and a `type`.", $"Example: `{key}: [{{name: claim_id, type: number, required: true}}]`."); return null; }
            var values = new List<ActionValue>();
            foreach (var item in seq.Items)
            {
                if (item is not YamlMapping m) { Bad(item, $"Each entry of `{key}` is a mapping with a `name` and a `type`."); continue; }
                CheckKeys(m, ValueKeys, $"an entry of `{key}`");
                var name = Scalar(m, "name", required: true, m);
                if (name is not null && !ValueNameRule().IsMatch(name.Value)) { Bad(name, $"`{name.Value}` is not a value's name: lower-case letters, digits and '_', starting with a letter.", "Example: `claim_id`."); name = null; }
                if (name is not null && values.Any(v => v.Name.Value == name.Value)) { Bad(name, $"`{name.Value}` is listed twice in `{key}`."); name = null; }
                var typeNode = Scalar(m, "type", required: false, m);
                var type = ParameterType.Text;
                if (typeNode is not null)
                {
                    var index = Array.IndexOf(TypeNames, typeNode.Value);
                    if (index < 0) { Bad(typeNode, $"`{typeNode.Value}` is not a type.", $"Use one of: {string.Join(", ", TypeNames)}."); continue; }
                    type = ParameterTypes.Values[index];
                }
                var required = false;
                if (m.Get("required") is { } r)
                {
                    if (r is YamlScalar { Value: "true" or "false" } rs) required = rs.Value == "true";
                    else Bad(r, "`required` is true or false.");
                }
                var options = StringList(m, "options", required: false, allowEmpty: false, unique: true)?.Select(s => s.Value).ToList();
                if (type == ParameterType.Dropdown && options is null) Bad(typeNode ?? (YamlNode)m, "A dropdown names its choices in `options`.", "Example: `options: [Approved, Rejected]`.");
                if (type != ParameterType.Dropdown && options is not null) Bad(m.Get("options")!, "`options` are the choices of a dropdown; this value's type is not `dropdown`.");
                var description = Text(m, "description");
                if (name is not null) values.Add(new ActionValue(Named(name), type, required, description, options));
            }
            return values;
        }

        private static ActionName Named(YamlScalar s) => new(s.Value, s.Line, s.Column);

        private ActionCode? Code(YamlNode node)
        {
            if (node is not YamlMapping m) { Bad(node, "`code` is a mapping with the `language` and the `effect` of the body."); return null; }
            CheckKeys(m, CodeKeys, "`code`");
            var language = Scalar(m, "language", required: true, m);
            var languageIndex = language is null ? -1 : Array.IndexOf(LanguageNames, language.Value);
            if (language is not null && languageIndex < 0) Bad(language, $"`{language.Value}` is not a language of an action.", $"Use one of: {string.Join(", ", LanguageNames)}.");
            var effectNode = Scalar(m, "effect", required: true, m);
            EffectClass? effect = null;
            if (effectNode is not null && (effect = DbDataKit.Operations.OperationDescriptions.EffectOf(effectNode.Value)) is null)
                Bad(effectNode, $"`{effectNode.Value}` is not an effect class.", $"Use one of: {string.Join(", ", Enum.GetValues<EffectClass>().Select(DbDataKit.Operations.OperationDescriptions.EffectName))}.");
            var traits = Traits.None;
            foreach (var t in StringList(m, "traits", required: false, unique: true) ?? [])
            {
                if (TraitTable.Parse(t.Value) is not { } trait) { Bad(t, $"`{t.Value}` is not a trait.", $"Use the names of `--help`: {string.Join(", ", Enum.GetValues<Traits>().Where(x => x != Traits.None).Select(x => x.Names()[0]))}."); continue; }
                if (trait == Traits.Elevated) { Bad(t, "An action runs as the person who calls it: `elevated` is not a trait an action can declare."); continue; }
                traits |= trait;
            }
            var connection = Scalar(m, "connection", required: false, m);
            if (connection is not null && !WordRule().IsMatch(connection.Value)) { Bad(connection, $"`{connection.Value}` is not a slot's name: letters, digits and '_'."); connection = null; }
            if (languageIndex == (int)ScriptLanguage.Sql && connection is null && m.Get("connection") is null)
                Add(SharedCodes.MissingKey, m, "A SQL action names the connection slot it runs on in `connection`.", "Add `connection: <slot>`; each channel binds the slot to a connection.");
            if (languageIndex < 0 || effect is null) return null;
            return new ActionCode((ScriptLanguage)languageIndex, effect.Value, traits, connection is null ? null : Named(connection));
        }

        private ActionDeclarative? Declarative(YamlNode node, IReadOnlyList<ActionValue> parameters)
        {
            if (node is not YamlMapping m) { Bad(node, "`declarative` is a mapping that names the Store `model` and `entity` and what the action changes."); return null; }
            CheckKeys(m, DeclarativeKeys, "`declarative`");
            var before = Diagnostics.Count(d => d.Severity == ConfigSeverity.Error);
            var model = Word(m, "model", required: true);
            var entity = Word(m, "entity", required: true);
            var key = Words(m, "key");
            var where = Where(m);
            var state = Word(m, "state", required: false);
            var from = States(m, "from_state");
            var to = Word(m, "to_state", required: false, anyText: true);
            var fields = Words(m, "fields");
            if ((from.Count > 0 || to is not null) && state is null)
                Add(SharedCodes.MissingKey, m, "An action that moves a row between states names the attribute that holds the state in `state`.", "Add `state: <attribute>`, such as `state: status`.");
            if (to is null && fields.Count == 0)
                Bad(m, "The action changes nothing: give `to_state`, `fields` or both.");
            if (state is not null && to is not null && fields.FirstOrDefault(f => f.Value == state.Value) is { } both)
                Bad(new YamlScalar(both.Value, both.Line, both.Column), $"`{both.Value}` is the state the action sets with `to_state`; leave it out of `fields`.");
            // each field is written from the parameter of the same name, each key is read from one, and a condition on `input.` reads one
            foreach (var needed in fields.Concat(key))
                if (parameters.All(p => p.Name.Value != needed.Value))
                    Bad(new YamlScalar(needed.Value, needed.Line, needed.Column), $"`{needed.Value}` has no parameter of the same name, which gives its value.", $"Add `{needed.Value}` to `parameters`.");
            foreach (var condition in where)
                if (condition.Value.StartsWith("input.", StringComparison.Ordinal) && parameters.All(p => "input." + p.Name.Value != condition.Value))
                    Bad(new YamlScalar(condition.Value, condition.Attribute.Line, condition.Attribute.Column), $"`{condition.Value}` names no parameter of this action.", "Name a parameter after `input.`.");
            if (model is null || entity is null || Diagnostics.Count(d => d.Severity == ConfigSeverity.Error) > before) return null;
            return new ActionDeclarative(model, entity, key, where, state, from, to, fields);
        }

        private ActionName? Word(YamlMapping m, string key, bool required, bool anyText = false)
        {
            var s = Scalar(m, key, required, m);
            if (s is null) return null;
            if (anyText ? s.Value.Length <= 200 && !s.Value.Any(char.IsControl) : WordRule().IsMatch(s.Value)) return Named(s);
            Bad(s, anyText ? $"`{key}` is one value of at most 200 characters." : $"`{s.Value}` is not a name: letters, digits and '_', starting with a letter or '_'.");
            return null;
        }

        private List<ActionName> Words(YamlMapping m, string key)
        {
            var list = new List<ActionName>();
            foreach (var s in StringList(m, key, required: false, unique: true) ?? [])
                if (WordRule().IsMatch(s.Value)) list.Add(Named(s));
                else Bad(s, $"`{s.Value}` is not a name: letters, digits and '_', starting with a letter or '_'.");
            return list;
        }

        // `from_state: Draft` or `from_state: [Draft, Returned]`
        private List<ActionName> States(YamlMapping m, string key)
        {
            if (m.Get(key) is not { } node) return [];
            if (node is YamlScalar { Value.Length: > 0 } one) return [Named(one)];
            return [.. (StringList(m, key, required: false, allowEmpty: false, unique: true) ?? []).Select(Named)];
        }

        private List<ActionCondition> Where(YamlMapping m)
        {
            if (m.Get("where") is not { } node) return [];
            if (node is not YamlScalar { Value.Length: > 0 } s) { Bad(node, "`where` is one line of comparisons joined by `and`.", "Example: `where: owner = caller.id and team = caller.team`."); return []; }
            var conditions = new List<ActionCondition>();
            foreach (var part in AndRule().Split(s.Value))
            {
                var match = ConditionRule().Match(part);
                if (!match.Success)
                {
                    Bad(s, $"`{part.Trim()}` is not a comparison `where` understands.", "Write `<attribute> = <value>` or `!=`, where the value is `caller.<attribute>`, `input.<parameter>`, `'text'` or a number, joined by `and`.");
                    continue;
                }
                var column = s.Column + Math.Max(0, s.Value.IndexOf(part, StringComparison.Ordinal)) + match.Groups[1].Index;
                conditions.Add(new ActionCondition(new ActionName(match.Groups[1].Value, s.Line, column), match.Groups[2].Value, match.Groups[3].Value));
            }
            return conditions;
        }
    }
}
