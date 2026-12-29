using System.Text;
using DbDataKit.Agents;
using DbDataKit.Agents.Evaluation;
using DbDataKit.Agents.Projects;
using DbDataKit.Authoring;
using DbDataKit.Config.Yaml;

namespace DbDataKit.Authoring.Server;

/// <summary>
/// The <c>agent</c> kind: agents authored as files in a git workspace (<see cref="AgentProject"/> says the layout), checked with the agent runtime's own readers and tested by scripted conversations that call no model. It publishes nothing: no server
/// takes agent definitions from a Workspace yet. Design: docs/agent-tools.md#agent-projects
/// </summary>
public sealed class AgentProjectKind : IProjectKind
{
    public const string KindName = ProjectKindNames.Agent;

    public const string AgentSchema = "agent.schema.json";
    public const string EvaluationSchema = "evaluation.schema.json";
    public const string ConversationSchema = "conversation.schema.json";

    private static readonly UTF8Encoding Utf8 = new(false, true);

    public string Name => KindName;
    public string Title => "Agents";
    public string Description => "Agent definitions with their instructions, skills and knowledge, tested by scripted conversations. Checked with the agent runtime's own readers.";
    public bool Buildable => false;
    public string? GitIgnore => null;
    public IReadOnlyList<ProjectPublishRoute> Publishes { get; } = [];
    public string? KnowledgeFilePattern => AgentProject.KnowledgeFilePattern;

    public IReadOnlyList<ProjectFileSchema> FileSchemas { get; } =
    [
        new($"{AgentProject.AgentsFolder}/*/{AgentProject.DefinitionFile}", AgentSchema, "agent"),
        new($"{AgentProject.AgentsFolder}/*/{AgentProject.EvaluationFolder}/*.yml", EvaluationSchema, "evaluation case"),
        new($"{AgentProject.AgentsFolder}/*/{AgentProject.ConversationsFolder}/*.yml", ConversationSchema, "scripted conversation"),
    ];

    public IReadOnlyDictionary<string, string> Schemas { get; } = new Dictionary<string, string>
    {
        [AgentSchema] = AgentDefinitionLoader.Schema(),
        [EvaluationSchema] = EvaluationCaseLoader.Schema(),
        [ConversationSchema] = ScriptedConversationLoader.Schema(),
    };

    public IReadOnlyList<ProjectKindFile> Template(string id, string? title)
    {
        var folder = $"{AgentProject.AgentsFolder}/{id}";
        static ProjectKindFile File(string path, params string[] lines) => new(path, Utf8.GetBytes(string.Join('\n', lines) + "\n"));
        return
        [
            File($"{folder}/{AgentProject.DefinitionFile}",
                $"agent: {AgentDefinitionLoader.Version}", $"name: {id}", $"title: {Quote(title ?? id)}", "audience: back-end", "model: {slot: default}", "instructions: [instructions.md]",
                "tools:", "  - command: user list"),
            File($"{folder}/instructions.md", "# What you do", "", "You answer questions about who can sign in."),
            File($"{AgentProject.KnowledgeFolder}/naming.md",
                "---", "knowledge: 1", "title: Name people by their name", "role: instruction", "owner: administrators", "---", "Call a person by their name, never by their id."),
            File($"{folder}/{AgentProject.ConversationsFolder}/who.yml",
                $"conversation: {ScriptedConversationLoader.Version}", "title: Who can sign in", "fixtures:", "  user_list:", "    users:", "      - {name: Ana, role: admin}",
                "turns:", "  - user: Who can sign in?", "    model:", "      - call: user_list", "      - say: Ana can sign in.",
                "    expect:", "      - tools-called: user_list", "      - given: naming.md"),
            File("README.md", $"# {title ?? id}", "",
                $"Agents of this project, one folder each in `{AgentProject.AgentsFolder}/`: `{AgentProject.DefinitionFile}`, its instruction files and `{AgentProject.ConversationsFolder}/`. Knowledge every agent reads is in `{AgentProject.KnowledgeFolder}/`; skills are in `{AgentProject.SkillsFolder}/<name>/SKILL.md`."),
        ];
    }

    private static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    /// <summary>The files of a draft that make an agent project, path (with <c>/</c>) to text. A symbolic link is not followed, and a file that is too large or not text is left out: the Files area says why.</summary>
    public static IReadOnlyDictionary<string, string> ReadFiles(string root)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in WorkspaceFiles.List(root))
        {
            if (!(file.Path.StartsWith(AgentProject.AgentsFolder + "/", StringComparison.Ordinal) || file.Path.StartsWith(AgentProject.SkillsFolder + "/", StringComparison.Ordinal) || file.Path.StartsWith(AgentProject.KnowledgeFolder + "/", StringComparison.Ordinal))) continue;
            if (file.Size > WorkspaceFiles.MaxFileBytes) continue;
            try { files[file.Path] = WorkspaceFiles.Read(root, file.Path); }
            // recovery: a file that is not text is left out; the Files area answers the same refusal when it is opened
            catch (WorkspaceFileException) { }
        }
        return files;
    }

    public Task<IReadOnlyList<ProjectDiagnostic>> CheckAsync(string root, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProjectDiagnostic>>([.. AgentProject.Read(ReadFiles(root)).Diagnostics.Select(Say)]);

    /// <summary>A diagnostic of the agent runtime's readers in the Workspace's shape.</summary>
    public static ProjectDiagnostic Say(ConfigDiagnostic d) =>
        new(d.Severity switch { ConfigSeverity.Error => "error", ConfigSeverity.Warning => "warning", _ => "info" }, d.Code, d.Message, d.Path, d.Line > 0 ? d.Line : null);
}
