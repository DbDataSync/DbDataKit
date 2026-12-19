using DbDataKit.Config.Git;
using DbDataKit.State.Api;
using DbDataKit.Web.Trust;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The group's signature settings: <c>gateway/signatures.yaml</c> (format <c>gateway-signatures/1</c>) of the Gateway's configuration folder, its local copy of
/// its part of the console's configuration. <c>required</c> lists the kinds whose versions must be signed, <c>optional</c> the kinds an administrator let go
/// unsigned, and <c>test_group</c> marks a test group, where a kind on neither list needs no signature. A kind on both lists is refused naming the file.
/// <code>
/// schema: gateway-signatures/1
/// required:
///   - semantic-model
/// optional:
///   - data-source
/// test_group: false
/// </code>
/// A change made through the management API is recorded in the person's name, for the console to take into its repository.
/// Design: docs/publishing.md#signatures-in-a-gateways-configuration
/// </summary>
public sealed class GatewaySignatures(LocalConfigCopy copy) : ISignatureSettings
{
    /// <summary>The file's path in the configuration folder.</summary>
    public const string FileName = "gateway/signatures.yaml";

    /// <summary>The format the file names.</summary>
    public const string Format = "gateway-signatures/1";

    public const string RequiredKey = "required";
    public const string OptionalKey = "optional";
    public const string TestGroupKey = "test_group";

    /// <summary>Every setting of the file.</summary>
    public static IReadOnlyDictionary<string, GroupConfigKind> Keys { get; } = new Dictionary<string, GroupConfigKind>(StringComparer.Ordinal)
    {
        [RequiredKey] = GroupConfigKind.List,
        [OptionalKey] = GroupConfigKind.List,
        [TestGroupKey] = GroupConfigKind.Flag,
    };

    private readonly GroupConfigFile _file = new(copy, FileName, Format, Keys);

    /// <summary>Why <paramref name="text"/> is not a <c>gateway/signatures.yaml</c> the Gateway can run from, naming the file and the line; null when it is.</summary>
    public static string? Check(string text, string source)
    {
        var (values, problem) = GroupConfigFile.Parse(text, source, Format, Keys);
        if (problem is not null) return problem;
        var required = values.GetValueOrDefault(RequiredKey) as IReadOnlyList<string> ?? [];
        var optional = values.GetValueOrDefault(OptionalKey) as IReadOnlyList<string> ?? [];
        var both = required.Intersect(optional, StringComparer.Ordinal).ToList();
        return both.Count == 0 ? null : $"{source}: {string.Join(", ", both)} {(both.Count == 1 ? "is" : "are")} under both `required` and `optional`; keep each kind under one.";
    }

    public string? Of(string kind)
    {
        var values = Values();
        if ((values.GetValueOrDefault(RequiredKey) as IReadOnlyList<string>)?.Contains(kind, StringComparer.Ordinal) == true) return "required";
        if ((values.GetValueOrDefault(OptionalKey) as IReadOnlyList<string>)?.Contains(kind, StringComparer.Ordinal) == true) return "optional";
        return null;
    }

    public bool TestGroup => Values().GetValueOrDefault(TestGroupKey) is true;

    public void Set(string kind, bool required, DefinitionsCaller? caller)
    {
        var values = Values();
        var on = (values.GetValueOrDefault(RequiredKey) as IReadOnlyList<string> ?? []).Where(k => k != kind).ToList();
        var off = (values.GetValueOrDefault(OptionalKey) as IReadOnlyList<string> ?? []).Where(k => k != kind).ToList();
        (required ? on : off).Add(kind);
        var author = AuthorOf(caller);
        Write(() =>
        {
            _file.SetList(required ? OptionalKey : RequiredKey, (required ? off : on) is { Count: > 0 } other ? other : null, $"Signatures of {kind}: {(required ? "required" : "optional")}", author);
            _file.SetList(required ? RequiredKey : OptionalKey, required ? on : off, $"Signatures of {kind}: {(required ? "required" : "optional")}", author);
        });
    }

    public void SetTestGroup(bool test, DefinitionsCaller? caller) =>
        Write(() => _file.SetFlag(TestGroupKey, test, test ? "Mark the group a test group" : "Mark the group a production group", AuthorOf(caller)));

    // the names an earlier release kept these settings under in the group's state: signatures/<kind> and group/mode
    private const string StateKindPrefix = "signatures/";
    private const string StateModeSetting = "group/mode";

    /// <summary>
    /// Removes the signature settings an earlier release kept in the group's state, and says their values and where they are kept now: the values are not
    /// carried over, so a person sets them again. Returns the line said, or null when the state held none.
    /// </summary>
    public static string? DropFromState(GroupSettings settings, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var names = settings.Names(StateKindPrefix).Append(StateModeSetting).ToList();
        var found = new List<string>();
        foreach (var name in names)
            if (settings.Get(name) is { } value && settings.Remove(name)) found.Add($"{name}={value}");
        if (found.Count == 0) return null;
        var line = $"The group's state held signature settings ({string.Join(", ", found)}), which this release no longer reads: they are {FileName} of the Gateway's configuration. " +
            "They were removed from the state; set them again on the Gateway's Trust screen in the console, with `PUT /api/v1/settings/signatures/<kind>`, or in the console's configuration repository.";
        log(line);
        return line;
    }

    private IReadOnlyDictionary<string, object?> Values()
    {
        try
        {
            var values = _file.Read();
            var text = File.Exists(_file.FilePath) ? File.ReadAllText(_file.FilePath) : null;
            if (text is not null && Check(text, _file.FilePath) is { } problem) throw new DefinitionsRefusalException(409, problem);
            return values;
        }
        catch (GroupConfigException ex) { throw new DefinitionsRefusalException(409, ex.Message, ex); }
    }

    private static void Write(Action write)
    {
        try { write(); }
        catch (GroupConfigException ex) { throw new DefinitionsRefusalException(409, ex.Message, ex); }
    }

    // the person a change is recorded under; a change without one is the Gateway's own
    private static GitAuthor AuthorOf(DefinitionsCaller? caller) =>
        caller?.Context is ManagementCaller management ? management.Author : new GitAuthor("the Gateway", "gateway@server.invalid");
}
