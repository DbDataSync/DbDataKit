using System.Text.RegularExpressions;

namespace DbDataKit.State;

/// <summary>How widely one copy of a module is shared (plan 29 section 3.2): the whole install, one serving or runner group, or one service.</summary>
public enum StateScopeKind
{
    Install,
    Group,
    Service,
}

/// <summary>Which group and which service the process opening the database is, so the modules that are kept per group or per service find their copy.</summary>
/// <param name="Group">The group's name; needed when a module of <see cref="StateScopeKind.Group"/> is opened.</param>
/// <param name="Service">The service's name; needed when a module of <see cref="StateScopeKind.Service"/> is opened.</param>
public sealed record StateScope(string? Group = null, string? Service = null)
{
    public static StateScope Install { get; } = new();

    /// <summary>A single instance on its own database: one group and one service, both named <c>main</c>. What a SQLite state is, and what a test that has no second group needs.</summary>
    public static StateScope Standalone { get; } = new(Group: "main", Service: "main");

    /// <summary>The name the scope contributes to a namespace, or null for the install scope.</summary>
    public string? NameFor(StateScopeKind kind, string module) => kind switch
    {
        StateScopeKind.Install => null,
        StateScopeKind.Group => Group is { Length: > 0 } g ? g : throw new InvalidOperationException($"The module '{module}' is kept per group, and no group name was given."),
        _ => Service is { Length: > 0 } s ? s : throw new InvalidOperationException($"The module '{module}' is kept per service, and no service name was given."),
    };
}

/// <summary>
/// A set of tables owned by one library, with its own version and its own append-only list of migrations (plan 29 section 3.1). A database holds several modules; each
/// is applied and versioned on its own, so a library adds a migration to its module without any product changing, and no product interleaves scripts.
/// <para>
/// A migration is a template (<c>{{text}}</c>, <c>{{key}}</c>, ... for the column types, see <see cref="StateTemplates"/>) that never writes a table or index name.
/// It writes <c>{table:users}</c> (its own module's table) or <c>{table:identity.users}</c> (a declared dependency's), and <c>{index:users_by_name}</c>, and the namespace's schema and
/// prefix decide the real names. Never edit or reorder a migration that has shipped; append.
/// </para>
/// </summary>
public sealed partial class StateModule
{
    [GeneratedRegex("^[a-z][a-z0-9_]*$")]
    private static partial Regex NamePattern { get; }

    public StateModule(
        string name,
        StateScopeKind scope,
        IReadOnlyList<string> migrations,
        IEnumerable<StateModule>? dependsOn = null,
        IReadOnlyList<RetentionRule>? retention = null,
        IReadOnlyList<PayloadOwner>? payloadOwners = null,
        IEnumerable<EngineFeature>? requiresFeatures = null,
        int compatibleWithPrevious = 0,
        IReadOnlyList<StateModuleBreak>? breaks = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(compatibleWithPrevious);
        CompatibleWithPrevious = compatibleWithPrevious;
        if (name == "default")
            throw new ArgumentException("'default' is the namespace settings' word for every module, so no module is named that.", nameof(name));
        if (!NamePattern.IsMatch(name))
            throw new ArgumentException($"A module name is lower case letters, digits and underscores, starting with a letter; '{name}' is not.", nameof(name));
        ArgumentNullException.ThrowIfNull(migrations);

        Name = name;
        Scope = scope;
        Migrations = [.. migrations];
        DependsOn = [.. dependsOn ?? []];
        Retention = [.. retention ?? []];
        PayloadOwners = [.. payloadOwners ?? []];
        RequiresFeatures = [.. (requiresFeatures ?? []).Distinct()];
        Breaks = [.. breaks ?? []];
        foreach (var at in Breaks)
            if (at.Version < 2 || at.Version > Migrations.Count)
                throw new ArgumentException($"A break of the module '{name}' is at one of its migrations after the first (2 to {Migrations.Count}); {at.Version} is not.", nameof(breaks));

        foreach (var dependency in DependsOn)
        {
            if (dependency.Scope > scope)
                throw new ArgumentException($"The module '{name}' is kept per {scope.ToString().ToLowerInvariant()} and cannot depend on '{dependency.Name}', which is kept per {dependency.Scope.ToString().ToLowerInvariant()}: a narrower module is not one copy of a wider one's data.", nameof(dependsOn));
        }
    }

    public string Name { get; }

    public StateScopeKind Scope { get; }

    /// <summary>The migrations in order; the module's version is how many of them a database has applied.</summary>
    public IReadOnlyList<string> Migrations { get; }

    /// <summary>The modules whose tables this one refers to (by <c>{table:module.name}</c>) and that must be applied first. Object references, so there is no cycle to detect and no name to misspell.</summary>
    public IReadOnlyList<StateModule> DependsOn { get; }

    /// <summary>What history this module keeps and for how long (plan 29 section 3.3); empty for a module that holds only current state.</summary>
    public IReadOnlyList<RetentionRule> Retention { get; }

    /// <summary>The tables of this module whose rows own payloads, so retention can remove the payloads of rows that are gone.</summary>
    public IReadOnlyList<PayloadOwner> PayloadOwners { get; }

    /// <summary>The engine features this module cannot work without (plan 29b, U01); empty for every module so far. An engine that lacks one is refused before any DDL of the module runs, with a message naming the module, the feature and the fix.</summary>
    public IReadOnlyList<EngineFeature> RequiresFeatures { get; }

    /// <summary>
    /// How many versions back an instance can still work with the schema of this module (plan 29b U02, plan 24's N and N-1 rule): 0, the default, says an instance one version behind cannot, so a migration is refused while
    /// one is live; 1 says the previous version still works (the migration only added what older code ignores). The module's author declares it, for every migration they append, and `scripts/check_state_migrations.py` (plan 24a UC06) checks the declaration: the last N migrations of a module that says N may only add (a table, an index, a nullable or defaulted column); a removal or a rename needs a SQL comment line `-- Contract: &lt;release&gt; &lt;what&gt;` naming the release in which the previous code stopped using it.
    /// </summary>
    public int CompatibleWithPrevious { get; }

    /// <summary>
    /// The migrations that drop what the module held and do not convert it (a clean break). Applying one to a database that already had the module gives its notice
    /// (<see cref="StateDatabase.Notices"/>), so the service says which module lost what and what to do; a new database gets no notice.
    /// </summary>
    public IReadOnlyList<StateModuleBreak> Breaks { get; }

    /// <summary>The version a database is at when every migration of this module has been applied.</summary>
    public int Version => Migrations.Count;

    public override string ToString() => Name;
}

/// <summary>A migration of a module that drops what the module held and does not convert it.</summary>
/// <param name="Version">The module's version once the migration is applied (the migration's number, from 1).</param>
/// <param name="Notice">What was not carried over and what the administrator does about it.</param>
public sealed record StateModuleBreak(int Version, string Notice);
