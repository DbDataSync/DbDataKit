namespace DbDataKit.Scripting.Abstractions;

/// <summary>
/// What kind of value a parameter takes, and therefore what control an operator gets for it.
/// <para>
/// A closed set, deliberately. The point of declaring a parameter is that the SPA can render it
/// without knowing what it is *for*; an open-ended "type" string would put that knowledge back in the
/// SPA, which is what this replaces.
/// </para>
/// </summary>
public enum ParameterType
{
    /// <summary>The default, and what every parameter declared before this system existed reads back
    /// as — which is what makes adopting it additive rather than a migration.</summary>
    Text,
    Number,
    Bool,
    Date,
    DateTime,

    /// <summary>One of the parameter's choices.</summary>
    Dropdown,

    /// <summary>
    /// A column of the table mapping this parameter is being filled in for — resolved against the
    /// mapping's *column mappings* rather than against raw source or target columns, so an aliased
    /// column stays one selection rather than becoming two things to keep in step.
    /// </summary>
    ColumnPicker,

    /// <summary>A key and a value. A connection's free-form properties bag is a vararg of these,
    /// declared by the driver like anything else rather than assumed by the screen.</summary>
    Property,

    /// <summary>
    /// A credential. Rendered masked, and — the part that matters — **never sent back to the client**:
    /// a form loads with it blank, and blank on save means "keep what is stored". The connection
    /// password has worked that way; naming it as a type is what stops the next secret
    /// parameter reinventing the contract, or forgetting it.
    /// </summary>
    Secret,

    /// <summary>
    /// A SQL statement, rendered as a real editor rather than a one-line text box.
    /// <para>
    /// Named for the *value*, like every other member here, rather than for the control — a
    /// hypothetical <c>CodeEditor</c> would be the SPA's word for it, and this enum exists precisely
    /// so a declaration says what a setting is and the SPA decides what to show for it.
    /// </para>
    /// <para>
    /// Added when a reader's whole configuration became a query somebody writes
    /// (<c>DbDataKit.Sync.Drivers.DuckDb.DuckDbQueryReader</c>). Every SQL an operator had written until then
    /// — a column transform, a source filter, a hook body — had a hand-built editor of its own on the
    /// screen that owned it; this is the same thing said declaratively, so the next reader with a
    /// statement-shaped setting needs no SPA release.
    /// </para>
    /// </summary>
    Sql,
}

/// <summary>The kinds of value a caller of a script or an action gives or receives, as its file names them.</summary>
public static class ParameterTypes
{
    /// <summary>The types a value of a caller takes; the other members of <see cref="ParameterType"/> are settings an operator fills in (a column, a property, a secret, a statement).</summary>
    public static IReadOnlyList<ParameterType> Values { get; } = [ParameterType.Text, ParameterType.Number, ParameterType.Bool, ParameterType.Date, ParameterType.DateTime, ParameterType.Dropdown];

    /// <summary>The name a file writes for a type (<c>text</c>, <c>datetime</c>).</summary>
    public static string NameOf(ParameterType type) => type.ToString().ToLowerInvariant();
}
