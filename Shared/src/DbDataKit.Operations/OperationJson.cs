using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace DbDataKit.Operations;

/// <summary>
/// How an operation's input and output are written as JSON, and their schemas made from their types. Property names and enum values are snake_case, as in the commands' documents; a property the type does not
/// have is refused; a nullable annotation is respected; a constructor parameter without a default is required.
/// </summary>
public static class OperationJson
{
    public static JsonSerializerOptions Options { get; } = Make();

    private static JsonSerializerOptions Make()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
        options.MakeReadOnly();
        return options;
    }

    /// <summary>
    /// The JSON Schema of a type as <see cref="Options"/> writes it: every object closed (<c>additionalProperties: false</c>), and a <see cref="DescriptionAttribute"/> on a property or a type as its
    /// <c>description</c>. A <see cref="JsonNode"/> member stays open: it is where an operation says it takes or gives any JSON.
    /// </summary>
    public static JsonObject SchemaOf(Type type)
    {
        var exporter = new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (context, node) =>
            {
                if (node is not JsonObject schema) return node;
                if (context.TypeInfo.Kind == JsonTypeInfoKind.Object && !schema.ContainsKey("$ref"))
                    schema["additionalProperties"] = false;
                var described = context.PropertyInfo?.AttributeProvider ?? (context.PropertyInfo is null ? context.TypeInfo.Type : null);
                if (described?.GetCustomAttributes(typeof(DescriptionAttribute), inherit: false).OfType<DescriptionAttribute>().FirstOrDefault() is { } description)
                    schema["description"] = description.Description;
                return schema;
            },
        };
        return JsonSchemaExporter.GetJsonSchemaAsNode(Options, type, exporter) as JsonObject
            ?? throw new ArgumentException($"The type {type.Name} has no JSON Schema of an object; an operation's input and output are objects.");
    }

    /// <summary>Where a schema is open, one JSON pointer each (<c>/properties/request</c>): an object that allows properties it does not list, or a part that allows anything.</summary>
    public static IReadOnlyList<string> OpenParts(JsonNode? schema)
    {
        var open = new List<string>();
        Walk(schema, "", open);
        return open;
    }

    private static void Walk(JsonNode? node, string at, List<string> open)
    {
        switch (node)
        {
            case JsonValue value when value.TryGetValue<bool>(out var allowed):
                if (allowed) open.Add(at.Length == 0 ? "/" : at);
                return;
            case JsonObject schema:
                if (schema.Count == 0 || (schema.Count == 1 && schema.ContainsKey("description"))) { open.Add(at.Length == 0 ? "/" : at); return; }
                var types = schema["type"] switch
                {
                    JsonValue one when one.TryGetValue<string>(out var t) => [t],
                    JsonArray many => many.Select(t => (string?)t).ToArray(),
                    _ => Array.Empty<string?>(),
                };
                if (types.Contains("object") && !schema.ContainsKey("$ref"))
                {
                    var extra = schema["additionalProperties"];
                    if (extra is null || (extra is JsonValue flag && flag.TryGetValue<bool>(out var allows) && allows)) open.Add(at + "/additionalProperties");
                    else if (extra is JsonObject) Walk(extra, at + "/additionalProperties", open);
                }
                if (schema["properties"] is JsonObject properties)
                    foreach (var (name, child) in properties) Walk(child, $"{at}/properties/{name}", open);
                if (schema["items"] is { } items) Walk(items, at + "/items", open);
                foreach (var key in new[] { "anyOf", "oneOf", "allOf" })
                    if (schema[key] is JsonArray choices)
                        for (var i = 0; i < choices.Count; i++) Walk(choices[i], $"{at}/{key}/{i}", open);
                return;
        }
    }
}
