using System.Globalization;
using System.Text.Json.Nodes;
using DbDataKit.Agents.Evaluation;
using DbDataKit.Config.Yaml;
using DbDataKit.Knowledge;

namespace DbDataKit.Agents.Projects;

/// <summary>One answer of the scripted model in a turn: text (<see cref="Say"/>) or a call of a tool (<see cref="Call"/>, with its arguments).</summary>
public sealed record ScriptedReply(string? Say, string? Call, JsonObject? Arguments);

/// <summary>One thing a turn must have: <see cref="Kind"/> is one of <see cref="ScriptedConversationLoader.CheckKinds"/>, <see cref="Names"/> the tools or knowledge items it names.</summary>
public sealed record ConversationCheck(string Kind, IReadOnlyList<string> Names, int Line)
{
    public string Describe() => $"{Kind}: {string.Join(", ", Names)}";
}

/// <summary>One turn: what the person says, what the model answers (in order) and what must hold.</summary>
public sealed record ScriptedTurn(string User, IReadOnlyList<ScriptedReply> Model, IReadOnlyList<ConversationCheck> Expect);

/// <summary>A scripted test conversation, <c>conversation/1</c>: the files <c>tests/conversations/*.yml</c> of an agent.</summary>
/// <param name="File">The file it was read from.</param>
/// <param name="Title">What it is about, in words.</param>
/// <param name="InPlay">Subjects in play from the start besides the agent's scopes, as a key writes them (<c>semantic-model:Sales</c>).</param>
/// <param name="Fixtures">What each tool returns, by the tool's name.</param>
/// <param name="Turns">What is said and answered, in order.</param>
public sealed record ScriptedConversation(string File, string? Title, IReadOnlyList<KnowledgeSubject> InPlay, IReadOnlyList<KeyValuePair<string, string>> Fixtures, IReadOnlyList<ScriptedTurn> Turns);

public sealed class ScriptedConversationResult(ScriptedConversation? conversation, IReadOnlyList<ConfigDiagnostic> diagnostics)
{
    public ScriptedConversation? Conversation { get; } = conversation;

    public IReadOnlyList<ConfigDiagnostic> Diagnostics { get; } = diagnostics;

    public bool Ok => Conversation is not null && !Diagnostics.HasErrors();
}

/// <summary>
/// Strict reader of a scripted test conversation, <c>conversation/1</c>: <c>conversation: 1</c>, <c>title</c>, <c>in-play</c>, <c>fixtures</c> (what each tool returns) and <c>turns</c>, each with what the person says (<c>user</c>), what the scripted model
/// answers (<c>model</c>: <c>say</c>, or <c>call</c> with <c>with</c>) and what must hold (<c>expect</c>, one-key entries: <c>tools-called</c>, <c>tools-not-called</c>, <c>tools-failed</c>, <c>given</c>, <c>not-given</c>). The model's replies are written in
/// the file, so no model is called and the conversation gives the same result for whoever runs it. Every problem is a diagnostic with file, line and column (<c>DBD-CNV-001</c>); a newer format is refused naming the file and both numbers.
/// Design: docs/agent-tools.md#scripted-test-conversations
/// </summary>
public static class ScriptedConversationLoader
{
    public const string BadConversation = "DBD-CNV-001";
    public const int Version = 1;
    public const string Kind = "conversation";
    public const int MaximumTurns = 20;
    public const int MaximumReplies = 20;
    public const int MaximumText = 4000;
    public const int MaximumFixtures = 50;

    public static readonly string[] Keys = ["conversation", "title", "in-play", "fixtures", "turns"];

    public static readonly string[] TurnKeys = ["user", "model", "expect"];

    public static readonly string[] ReplyKeys = ["say", "call", "with"];

    public static readonly string[] CheckKinds = ["tools-called", "tools-not-called", "tools-failed", "given", "not-given"];

    public static string Schema()
    {
        using var stream = typeof(ScriptedConversationLoader).Assembly.GetManifestResourceStream("DbDataKit.Agents.schemas.conversation.schema.json")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static string Refusal(string file, int format) => format > Version
        ? $"the {Kind} file '{file}' is in format {format}, and this program reads format {Version} of {Kind}. Upgrade this program; the file was written by a newer version."
        : $"the {Kind} file '{file}' is in format {format}, which this program does not read (it reads format {Version} of {Kind}).";

    public static ScriptedConversationResult Load(string text, string file)
    {
        var diags = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(text.TrimStart('﻿'), file, diags);
        if (root is null && !diags.HasErrors()) diags.Add(DefaultDiagnosticCatalog.Instance.Create(BadConversation, file, 1, 1, "The file is empty.", "Write `conversation: 1` and a list of `turns`."));
        if (root is null || diags.HasErrors()) return new(null, diags);
        var conversation = new Reader(file, diags).Read(root);
        return new(diags.HasErrors() ? null : conversation, diags);
    }

    private sealed class Reader(string fileName, List<ConfigDiagnostic> diags) : YamlFieldReader(fileName, diags)
    {
        private void Bad(YamlNode at, string message, string? fix = null) => Add(BadConversation, at, message, fix);

        public ScriptedConversation? Read(YamlNode root)
        {
            if (root is not YamlMapping map) { Bad(root, "A conversation is a mapping with `conversation: 1` and a list of `turns`."); return null; }
            if (!CheckFormat(map)) return null;
            CheckKeys(map, Keys, "a scripted conversation");

            var title = map.Get("title") is { } t ? Text(t, "title") : null;
            var inPlay = new List<KnowledgeSubject>();
            foreach (var s in StringList(map, "in-play", required: false, unique: true) ?? [])
                if (KnowledgeSubject.TryParse(s.Value) is { } subject) inPlay.Add(subject);
                else Bad(s, $"`{s.Value}` is not a subject.", "Write it as `semantic-model:Sales` or `semantic-model:Sales/measure:revenue`.");
            var fixtures = FixtureReader.Read(map.Get("fixtures"), MaximumFixtures, Bad);

            var turns = new List<ScriptedTurn>();
            if (map.Get("turns") is not { } node) Add(SharedCodes.MissingKey, map, "Required key `turns` is missing.", "Add `turns:` with at least one turn.");
            else if (node is not YamlSequence { Items.Count: > 0 } list || list.Items.Count > MaximumTurns) Bad(node, $"`turns` is a list of one to {MaximumTurns} turns.");
            else
                foreach (var item in list.Items)
                    if (ReadTurn(item) is { } turn) turns.Add(turn);
            return turns.Count == 0 ? null : new ScriptedConversation(File, title, inPlay, fixtures, turns);
        }

        private string? Text(YamlNode node, string key)
        {
            if (node is YamlScalar { Value.Length: > 0 } s && s.Value.Length <= MaximumText) return s.Value.TrimEnd('\n');
            Bad(node, $"`{key}` is text of at most {MaximumText} characters.");
            return null;
        }

        private ScriptedTurn? ReadTurn(YamlNode node)
        {
            if (node is not YamlMapping map) { Bad(node, "A turn is a mapping with `user`, `model` and optionally `expect`."); return null; }
            CheckKeys(map, TurnKeys, "a turn");
            var user = map.Get("user") is { } u ? Text(u, "user") : null;
            if (map.Get("user") is null) Add(SharedCodes.MissingKey, map, "Required key `user` is missing: what the person says.");

            var replies = new List<ScriptedReply>();
            if (map.Get("model") is not { } model) Add(SharedCodes.MissingKey, map, "Required key `model` is missing: what the scripted model answers, in order.", "Add `model:` with `- say:` or `- call:` entries.");
            else if (model is not YamlSequence { Items.Count: > 0 } seq || seq.Items.Count > MaximumReplies) Bad(model, $"`model` is a list of one to {MaximumReplies} replies.");
            else
                foreach (var item in seq.Items)
                    if (ReadReply(item) is { } reply) replies.Add(reply);

            var expect = new List<ConversationCheck>();
            if (map.Get("expect") is { } checks)
            {
                if (checks is not YamlSequence list) Bad(checks, $"`expect` is a list of checks, each a mapping with one key: {string.Join(", ", CheckKinds)}.");
                else
                    foreach (var item in list.Items)
                        if (ReadCheck(item) is { } check) expect.Add(check);
            }
            return user is null || replies.Count == 0 ? null : new ScriptedTurn(user, replies, expect);
        }

        private ScriptedReply? ReadReply(YamlNode node)
        {
            if (node is not YamlMapping map) { Bad(node, "A reply is `say: <text>` or `call: <tool>` with optional `with:`."); return null; }
            CheckKeys(map, ReplyKeys, "a reply");
            var say = map.Get("say");
            var call = map.Get("call");
            if ((say is null) == (call is null)) { Bad(node, "A reply has exactly one of `say` and `call`."); return null; }
            if (say is not null) return Text(say, "say") is { } text ? new ScriptedReply(text, null, null) : null;
            if (call is not YamlScalar { Value.Length: > 0 } name || !FixtureReader.ToolName().IsMatch(name.Value)) { Bad(call!, "`call` names a tool, as the agent's tools are named (`user_list`)."); return null; }
            JsonObject? arguments = null;
            if (map.Get("with") is { } with)
            {
                if (with is not YamlMapping wm) { Bad(with, "`with` is the arguments of the call: a mapping."); return null; }
                arguments = (JsonObject)FixtureReader.ToJson(wm)!;
            }
            return new ScriptedReply(null, name.Value, arguments);
        }

        private ConversationCheck? ReadCheck(YamlNode node)
        {
            if (node is not YamlMapping { Entries.Count: 1 } map) { Bad(node, $"A check is a mapping with one key: {string.Join(", ", CheckKinds)}.", "Example: `- tools-called: [user_list]`."); return null; }
            var key = map.Entries[0].Key;
            if (!CheckKinds.Contains(key.Value))
            {
                var near = DidYouMean.Closest(key.Value, CheckKinds);
                Bad(key, $"`{key.Value}` is not a kind of check." + (near is not null ? $" Did you mean `{near}`?" : ""), $"Kinds: {string.Join(", ", CheckKinds)}.");
                return null;
            }
            var names = new List<string>();
            var value = map.Entries[0].Value;
            foreach (var item in value is YamlSequence seq ? seq.Items : [value])
            {
                if (item is YamlScalar { Value.Length: > 0 } s) names.Add(s.Value);
                else { Bad(item, $"`{key.Value}` names tools or knowledge items, each on one line."); return null; }
            }
            if (names.Count == 0) { Bad(value, $"`{key.Value}` names at least one."); return null; }
            return new ConversationCheck(key.Value, names, key.Line);
        }

        private bool CheckFormat(YamlMapping map)
        {
            var node = map.Get("conversation");
            if (node is null) { Add(SharedCodes.MissingKey, map, $"`conversation` is missing: the file says which format of {Kind} it is in.", "Add `conversation: 1`."); return false; }
            if (node is not YamlScalar { Value: var text } || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var format) || format < 1) { Bad(node, "`conversation` must be a positive whole number."); return false; }
            if (format == Version) return true;
            Add(BadConversation, node, Refusal(File, format), format > Version ? $"Upgrade the tool, or write the file in format {Version}." : null);
            return false;
        }
    }
}
