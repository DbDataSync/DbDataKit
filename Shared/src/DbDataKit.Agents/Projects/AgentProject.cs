using DbDataKit.Agents.Evaluation;
using DbDataKit.Config.Yaml;
using DbDataKit.Knowledge;
using System.Text.RegularExpressions;

namespace DbDataKit.Agents.Projects;

/// <summary>An agent of a project: its folder's name, its definition (null when the file does not read), its instruction files and the knowledge of its own <c>knowledge/</c> folder.</summary>
public sealed record ProjectAgent(string Name, AgentDefinition? Definition, IReadOnlyList<ContextSource> Instructions, IReadOnlyList<KnowledgeItem> OwnKnowledge);

/// <summary>A scripted conversation of one agent: the agent's folder name, the file and, when it reads, the conversation.</summary>
public sealed record ProjectConversation(string Agent, string File, ScriptedConversation? Conversation);

/// <summary>
/// An agent project as read from its files (path with <c>/</c>, to text), in the console's layout: <c>agents/&lt;name&gt;/agent.yml</c> with the instruction files it names, <c>skills/&lt;name&gt;/SKILL.md</c>, <c>knowledge/</c> (the project's, given to every
/// agent) and <c>agents/&lt;name&gt;/knowledge/</c> (one agent's), and <c>agents/&lt;name&gt;/tests/conversations/*.yml</c> and <c>tests/evaluation/*.yml</c>. Every problem is a diagnostic with its file; nothing throws.
/// Design: docs/agent-tools.md#agent-projects
/// </summary>
public sealed class AgentProject
{
    public const string AgentsFolder = "agents";
    public const string SkillsFolder = "skills";
    public const string KnowledgeFolder = "knowledge";
    public const string DefinitionFile = "agent.yml";
    public const string ConversationsFolder = "tests/conversations";
    public const string EvaluationFolder = "tests/evaluation";

    public const string BadProject = "DBD-AGP-001";

    /// <summary>The name an agent's knowledge sources have in <c>knowledge.from</c>.</summary>
    public const string ProjectSource = "project";
    public const string AgentSource = "agent";

    private AgentProject(IReadOnlyList<ProjectAgent> agents, IReadOnlyList<Skill> skills, IReadOnlyList<KnowledgeItem> knowledge, IReadOnlyList<ProjectConversation> conversations, IReadOnlyList<ConfigDiagnostic> diagnostics)
    {
        Agents = agents;
        Skills = skills;
        Knowledge = knowledge;
        Conversations = conversations;
        Diagnostics = diagnostics;
    }

    public IReadOnlyList<ProjectAgent> Agents { get; }

    public IReadOnlyList<Skill> Skills { get; }

    /// <summary>The items of the project's <c>knowledge/</c> folder.</summary>
    public IReadOnlyList<KnowledgeItem> Knowledge { get; }

    public IReadOnlyList<ProjectConversation> Conversations { get; }

    public IReadOnlyList<ConfigDiagnostic> Diagnostics { get; }

    public ProjectAgent? Agent(string name) => Agents.FirstOrDefault(a => a.Name == name);

    /// <summary>The knowledge an agent of the project draws on, by source.</summary>
    public IReadOnlyList<KnowledgeSource> SourcesOf(ProjectAgent agent) => [new(ProjectSource, Knowledge), new(AgentSource, agent.OwnKnowledge)];

    /// <summary>
    /// The files of a project that are knowledge items: a <c>.md</c> file under the project's <c>knowledge/</c> folder or an agent's, other than a README
    /// (in any case) or a file whose name starts with <c>_</c>. A regular expression over a file's path, written so that .NET and JavaScript read it the
    /// same: the Workspace serves it to its screens (<c>knowledge_files</c> of <c>GET /api/v1/project-kinds</c>).
    /// </summary>
    public const string KnowledgeFilePattern = "^(?:" + AgentsFolder + "/[^/]+/)?" + KnowledgeFolder + "/(?:[^/]+/)*(?!_|[Rr][Ee][Aa][Dd][Mm][Ee]\\.[Mm][Dd]$)[^/]*\\.md$";

    private static readonly Regex KnowledgeFile = new(KnowledgeFilePattern, RegexOptions.CultureInvariant);

    /// <summary>Whether a file of the project is a knowledge item's file (<see cref="KnowledgeFilePattern"/>).</summary>
    public static bool IsKnowledgeFile(string path) => KnowledgeFile.IsMatch(path);

    public static AgentProject Read(IReadOnlyDictionary<string, string> files)
    {
        var diagnostics = new List<ConfigDiagnostic>();
        var skills = new List<Skill>();
        foreach (var (path, text) in Ordered(files, SkillsFolder).Where(f => f.Key.Split('/') is [_, _, "SKILL.md"]))
        {
            var (skill, problem) = SkillReader.Read(text, path);
            if (skill is null) diagnostics.Add(Say(path, problem!));
            else if (skill.Name != path.Split('/')[1]) diagnostics.Add(Say(path, $"The skill says its name is `{skill.Name}` and it is in the folder `{path.Split('/')[1]}`."));
            else skills.Add(skill);
        }

        var knowledge = KnowledgeIn(files, KnowledgeFolder, diagnostics);
        var names = files.Keys.Select(k => k.Split('/')).Where(p => p.Length > 2 && p[0] == AgentsFolder).Select(p => p[1]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var agents = new List<ProjectAgent>();
        var conversations = new List<ProjectConversation>();
        foreach (var name in names)
        {
            var folder = $"{AgentsFolder}/{name}";
            var file = $"{folder}/{DefinitionFile}";
            AgentDefinition? definition = null;
            var instructions = new List<ContextSource>();
            if (!files.TryGetValue(file, out var yaml)) diagnostics.Add(Say(file, $"The folder `{folder}` has no `{DefinitionFile}`."));
            else
            {
                var loaded = AgentDefinitionLoader.Load(yaml, file);
                diagnostics.AddRange(loaded.Diagnostics);
                definition = loaded.Definition;
            }
            if (definition is not null)
            {
                if (definition.Name != name) diagnostics.Add(Say(file, $"The agent says its name is `{definition.Name}` and it is in the folder `{name}`."));
                foreach (var instruction in definition.Instructions)
                    if (files.TryGetValue($"{folder}/{instruction}", out var text)) instructions.Add(ContextSource.Of("instructions", instruction, text));
                    else diagnostics.Add(Say(file, $"The instruction file `{instruction}` is not in the agent's folder `{folder}`."));
                foreach (var skill in definition.Skills.Where(s => skills.All(k => k.Name != s)))
                    diagnostics.Add(Say(file, $"The agent names the skill `{skill}`, and the project has no `{SkillsFolder}/{skill}/SKILL.md`."));
                foreach (var sub in definition.Subagents.Where(s => !names.Contains(s, StringComparer.Ordinal)))
                    diagnostics.Add(Say(file, $"The agent names the subagent `{sub}`, and the project has no `{AgentsFolder}/{sub}/{DefinitionFile}`."));
            }
            agents.Add(new ProjectAgent(name, definition, instructions, KnowledgeIn(files, $"{folder}/{KnowledgeFolder}", diagnostics)));

            foreach (var (path, text) in Ordered(files, $"{folder}/{ConversationsFolder}").Where(f => IsYaml(f.Key)))
            {
                var loaded = ScriptedConversationLoader.Load(text, path);
                diagnostics.AddRange(loaded.Diagnostics);
                conversations.Add(new ProjectConversation(name, path, loaded.Conversation));
            }
            foreach (var (path, text) in Ordered(files, $"{folder}/{EvaluationFolder}").Where(f => IsYaml(f.Key)))
                diagnostics.AddRange(EvaluationCaseLoader.Load(text, path).Diagnostics);
        }
        if (agents.Count == 0) diagnostics.Add(Say(AgentsFolder, $"This draft has no agent: an agent project keeps one folder per agent in {AgentsFolder}/, with its {DefinitionFile}."));
        return new AgentProject(agents, skills, knowledge, conversations, diagnostics);
    }

    private static IReadOnlyList<KnowledgeItem> KnowledgeIn(IReadOnlyDictionary<string, string> files, string folder, List<ConfigDiagnostic> diagnostics)
    {
        var inside = Ordered(files, folder).ToDictionary(f => f.Key[(folder.Length + 1)..], f => f.Value, StringComparer.Ordinal);
        if (inside.Count == 0) return [];
        var project = KnowledgeProject.LoadFiles(folder, inside);
        diagnostics.AddRange(project.Diagnostics.Select(d => d with { Path = $"{folder}/{d.Path}" }));
        return project.Items;
    }

    private static IEnumerable<KeyValuePair<string, string>> Ordered(IReadOnlyDictionary<string, string> files, string folder) =>
        files.Where(f => f.Key.StartsWith(folder + "/", StringComparison.Ordinal)).OrderBy(f => f.Key, StringComparer.Ordinal);

    private static bool IsYaml(string path) => path.EndsWith(".yml", StringComparison.Ordinal) || path.EndsWith(".yaml", StringComparison.Ordinal);

    private static ConfigDiagnostic Say(string path, string message) => new(BadProject, ConfigSeverity.Error, path, 0, 0, message);
}
