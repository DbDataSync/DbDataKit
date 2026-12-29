using DbDataKit.Cli;

namespace DbDataKit.Actions;

/// <summary>The kind of value a parameter or an output field takes; the names are those of a Sync script's parameters (<c>text</c>, <c>number</c>, <c>bool</c>, <c>date</c>, <c>datetime</c>, <c>dropdown</c>).</summary>
public enum ActionValueType
{
    Text,
    Number,
    Bool,
    Date,
    DateTime,

    /// <summary>One of <see cref="ActionValue.Options"/>.</summary>
    Dropdown,
}

/// <summary>A name as the file wrote it, with where: what a finding about it points at.</summary>
public sealed record ActionName(string Value, int Line, int Column)
{
    public override string ToString() => Value;
}

/// <summary>A parameter of an action, or a field of its output: its name (lower-case, digits and <c>_</c>), type, whether the caller must give it, what it is, and the choices of a dropdown.</summary>
public sealed record ActionValue(ActionName Name, ActionValueType Type, bool Required = false, string? Description = null, IReadOnlyList<string>? Options = null);

/// <summary>The language a code action's body is written in: a <c>.csx</c> script or a SQL statement, in the file beside the manifest.</summary>
public enum ActionLanguage
{
    CSharp,
    Sql,
}

/// <summary>
/// The body of a code action: its language (the file <c>&lt;name&gt;.csx</c> or <c>&lt;name&gt;.sql</c> beside the manifest), its effect class and the traits it adds, and the connection slot it reaches a database
/// through (required for SQL), which a channel's binding fills. The body is given nothing else: no secret, no network and no file.
/// </summary>
public sealed record ActionCode(ActionLanguage Language, EffectClass Effect, Traits AddedTraits, ActionName? Connection)
{
    /// <summary>The extension of the body's file: <c>.csx</c> or <c>.sql</c>.</summary>
    public string Extension => Language == ActionLanguage.CSharp ? ".csx" : ".sql";
}

/// <summary>One comparison of a declarative action's <c>where</c>: an attribute of the row, <c>=</c> or <c>!=</c>, and what it is compared with (<c>caller.id</c>, <c>input.claim_id</c>, <c>'text'</c> or a number).</summary>
public sealed record ActionCondition(ActionName Attribute, string Operator, string Value);

/// <summary>
/// The declarative form of an action: one row of a Store entity, found by its key from the parameters of the same name, checked by <see cref="Where"/> and, when the action moves it between states, by
/// <see cref="FromStates"/>; then <see cref="ToState"/> is written to the <see cref="State"/> attribute and each of <see cref="Fields"/> from the parameter of the same name.
/// </summary>
public sealed record ActionDeclarative(ActionName Model, ActionName Entity, IReadOnlyList<ActionName> Key, IReadOnlyList<ActionCondition> Where, ActionName? State, IReadOnlyList<ActionName> FromStates, ActionName? ToState, IReadOnlyList<ActionName> Fields);

/// <summary>
/// An action (<c>action/1</c>): a typed operation that an app, an agent or a person calls to do something. It has a name, words for people, its parameters and output, the role a caller holds to call it, and a
/// body: <see cref="Code"/> (C# or SQL in a file beside it) or <see cref="Declarative"/> (a change of one Store row), exactly one of them.
/// Design: Shared/src/DbDataKit.Actions/README.md
/// </summary>
public sealed record ActionDefinition(string Name, string? Title, string? Description, IReadOnlyList<ActionValue> Parameters, IReadOnlyList<ActionValue>? Output, string? Role, ActionCode? Code, ActionDeclarative? Declarative)
{
    /// <summary>The format this program reads and writes.</summary>
    public const int Version = 1;

    /// <summary>The key that says the format, and the published kind.</summary>
    public const string Kind = "action";

    public ActionValue? Parameter(string name) => Parameters.FirstOrDefault(p => p.Name.Value == name);

    /// <summary>The effect class: a code action's own, or <see cref="EffectClass.TargetDataWrites"/> for a declarative one, which writes one row.</summary>
    public EffectClass Effect => Code?.Effect ?? EffectClass.TargetDataWrites;

    /// <summary>The traits: those of the effect class and those the code adds.</summary>
    public Traits Traits => TraitTable.For(Effect) | (Code?.AddedTraits ?? Traits.None);

    /// <summary>
    /// The role a caller holds to call it: the file's <c>role</c>; otherwise <c>viewer</c> for a declarative action, which writes through the Store as the person, so the Store's own rules decide, and for a code
    /// action the role its effect class needs, as for a command (<see cref="DbDataKit.Operations.OperationRoles.For"/>).
    /// </summary>
    public string CallerRole => Role ?? (Declarative is not null ? DbDataKit.Operations.OperationRoles.Viewer : DbDataKit.Operations.OperationRoles.For(Effect));

    /// <summary>The path of the body's file in a project (<c>actions/submit-claim.csx</c>), or null for a declarative action.</summary>
    public string? CodeFile => Code is null ? null : ActionProject.Folder + "/" + Name + Code.Extension;
}
