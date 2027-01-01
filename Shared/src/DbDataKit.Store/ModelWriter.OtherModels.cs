using DbDataKit.DataModel;

namespace DbDataKit.Store;

/// <summary>
/// Looks up the row a value points at in an entity of another model (<c>references: {model: ..., entity: ...}</c>): null when the row is there; otherwise the words of why the reference does not hold (no such row, or the other model
/// cannot be read where the write is made). <paramref name="attribute"/> is the attribute the reference names, null for the entity's key.
/// </summary>
public delegate Task<string?> OtherModelReference(string model, string entity, string? attribute, object value, CancellationToken cancellationToken);

public sealed partial class ModelWriter
{
    /// <summary>
    /// How a write checks a reference to an entity of another model, which no foreign key covers: the host that serves the models reads the other model's rows. A writer with none refuses such a value, naming the reference, since
    /// nothing could say the row is there. Design: DbDataStore/README.md#the-model-model1
    /// </summary>
    public OtherModelReference? OtherModels { get; set; }

    /// <summary>Whether the entity has an open row whose <paramref name="attribute"/> (the key when null) is <paramref name="value"/>: how a write in another model checks a reference to this one. The real data is read, never a draft.</summary>
    public async Task<bool> HoldsAsync(string entityName, string? attribute, object value, CancellationToken cancellationToken = default)
    {
        var entity = RequireEntity(entityName);
        var column = attribute ?? (entity.Key is [var only] ? only : throw new StoreNotSupportedException($"`{entity.Name}` has a key of {entity.Key.Count} attributes; a reference from another model names one attribute."));
        if (entity.Attribute(column) is null) throw new StoreNotSupportedException($"`{entity.Name}` has no attribute `{column}`.");
        return Convert.ToInt64(await ScalarAsync(null, $"SELECT COUNT(*) FROM {Table(entity.Name)} WHERE {Col(column)} = @p0 AND {OpenOnly(entity)}", [value], cancellationToken).ConfigureAwait(false)) > 0;
    }

    // a value that points at another model's entity: the host's lookup says whether the row is there
    private async Task CheckOtherModelAsync(ModelEntity entity, ModelAttribute attribute, AttributeReference reference, object value, IReadOnlyDictionary<string, object?> key, List<RuleViolation> violations, CancellationToken ct)
    {
        var problem = OtherModels is null
            ? $"it points at `{reference.Model}.{reference.Entity}`, an entity of another model that cannot be read here, so the row it points at cannot be found."
            : await OtherModels(reference.Model!, reference.Entity, reference.Attribute, value, ct).ConfigureAwait(false);
        if (problem is not null) violations.Add(new("reference", entity.Name, attribute.Name, key, $"`{entity.Name}.{attribute.Name}` is `{Display(value)}`, and {problem}"));
    }
}
