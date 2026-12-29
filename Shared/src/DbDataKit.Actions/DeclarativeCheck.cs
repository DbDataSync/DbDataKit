using DbDataKit.Config.Yaml;

namespace DbDataKit.Actions;

/// <summary>
/// Checks a declarative action against the Store model it changes: the entity exists; every attribute it names (its key, <c>where</c>, <c>state</c> and <c>fields</c>) is an attribute of the entity; and the
/// states it names are values the state attribute allows (its <c>allowed</c> list in the model). Each finding names the attribute or the state, the file and the line.
/// Design: Shared/src/DbDataKit.Actions/README.md
/// </summary>
public static class DeclarativeCheck
{
    public const string UnknownField = "DBD-ACT-003";
    public const string UnknownState = "DBD-ACT-004";

    public static IReadOnlyList<ConfigDiagnostic> Check(ActionDefinition definition, DbDataKit.DataModel.DataModel model, string file)
    {
        var action = definition.Declarative ?? throw new ArgumentException($"The action '{definition.Name}' is not declarative.", nameof(definition));
        var found = new List<ConfigDiagnostic>();
        void Add(string code, ActionName at, string message, string? fix = null) => found.Add(DefaultDiagnosticCatalog.Instance.Create(code, file, at.Line, at.Column, message, fix));

        if (model.Entity(action.Entity.Value) is not { } entity)
        {
            Add(UnknownField, action.Entity, $"The model `{model.Name}` has no entity `{action.Entity.Value}`.", $"Its entities are {string.Join(", ", model.Entities.Select(e => e.Name))}.");
            return found;
        }

        var attributes = entity.Attributes.Select(a => a.Name).ToList();
        void Known(ActionName name, string role)
        {
            if (entity.Attribute(name.Value) is not null) return;
            var near = DidYouMean.Closest(name.Value, attributes);
            Add(UnknownField, name, $"The entity `{entity.Name}` of the model `{model.Name}` has no attribute `{name.Value}` ({role}).{(near is null ? "" : $" Did you mean `{near}`?")}", $"Its attributes are {string.Join(", ", attributes)}.");
        }

        foreach (var key in action.Key) Known(key, "named in `key`");
        if (action.Key.Count > 0 && !action.Key.Select(k => k.Value).Order(StringComparer.Ordinal).SequenceEqual(entity.Key.Order(StringComparer.Ordinal), StringComparer.Ordinal) && action.Key.All(k => entity.Attribute(k.Value) is not null))
            Add(UnknownField, action.Key[0], $"`key` names {string.Join(", ", action.Key.Select(k => k.Value))}, and the key of `{entity.Name}` is {string.Join(", ", entity.Key)}.", "Name the entity's key, or leave `key` out.");
        // the entity's own key is read from the parameters of the same name when the action names no key of its own
        if (action.Key.Count == 0)
            foreach (var key in entity.Key.Where(k => definition.Parameter(k) is null))
                Add(UnknownField, action.Entity, $"The key `{key}` of `{entity.Name}` has no parameter of the same name, which says which row the action changes.", $"Add `{key}` to `parameters`.");
        foreach (var condition in action.Where) Known(condition.Attribute, "named in `where`");
        foreach (var field in action.Fields) Known(field, "named in `fields`");

        if (action.State is { } state)
        {
            Known(state, "named in `state`");
            if (entity.Attribute(state.Value) is { } attribute)
            {
                var allowed = attribute.Allowed ?? [];
                if (allowed.Count == 0)
                    Add(UnknownState, state, $"The attribute `{state.Value}` of `{entity.Name}` lists no allowed values, so its states are not known.", $"List its states in the model: `allowed: [...]` on `{state.Value}`.");
                else
                    foreach (var named in action.FromStates.Concat(action.ToState is null ? [] : [action.ToState]))
                        if (!allowed.Contains(named.Value, StringComparer.Ordinal))
                            Add(UnknownState, named, $"`{named.Value}` is not a state of `{entity.Name}`: `{state.Value}` allows {string.Join(", ", allowed)}.", DidYouMean.Closest(named.Value, allowed) is { } near ? $"Did you mean `{near}`?" : null);
            }
        }
        return found;
    }
}
