using System.Text.Json;
using System.Text.Json.Serialization;
using DbDataKit.Secrets.Store;

namespace DbDataKit.Host;

/// <summary>
/// What a host on Windows needs of the host in its VM to serve the front (<c>dbdatakit front show</c>): each service the host in the VM runs, the
/// ports it publishes, and the keys the front signs its header for that service with. The keys are those of <see cref="HostFrontHeader.KeyFrom"/>,
/// derived from the service's key, never the service's key itself.
/// Design: docs/host-service.md#on-windows-in-the-vm-keepers-vm
/// </summary>
public sealed record HostFrontPlan([property: JsonPropertyName("services")] IReadOnlyList<HostFrontPlanService> Services)
{
    /// <summary>The plan's version, its first field: the host on Windows and the host in its VM may run different releases.</summary>
    public const string Schema = "front-plan/1";

    /// <summary>The version the plan was written in.</summary>
    [JsonPropertyName("schema")]
    [JsonPropertyOrder(-1)]
    public string Version { get; init; } = Schema;

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    /// <summary>The plan of the host <paramref name="settings"/> describe, with each service's key from <paramref name="serviceKey"/>.</summary>
    public static HostFrontPlan Of(HostSettings settings, Func<string, byte[]> serviceKey, Func<string, byte[]?> otherKey) =>
        new([.. settings.Services.Select(s => new HostFrontPlanService(s.Name, s.Publish,
            Convert.ToBase64String(HostFrontHeader.KeyFrom(serviceKey(s.Name))),
            otherKey(s.Name) is { } other ? Convert.ToBase64String(HostFrontHeader.KeyFrom(other)) : null))]);

    /// <summary>The plan as one line of JSON.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>The plan in <paramref name="text"/>, as <see cref="ToJson"/> wrote it; anything else is refused naming what is wrong.</summary>
    public static HostFrontPlan Parse(string text)
    {
        HostFrontPlan? plan;
        try
        {
            plan = JsonSerializer.Deserialize<HostFrontPlan>(text, Json);
        }
        catch (JsonException e)
        {
            throw new HostSettingsException($"The host in the VM answered `front show` with what is not its plan: {e.Message}", e);
        }
        if (plan is not null && plan.Version != Schema)
            throw new HostSettingsException($"The host in the VM answered `front show` with a plan of `{plan.Version}`, and this host reads `{Schema}`: run the same release of the host on Windows and in the VM.");
        if (plan?.Services is null || plan.Services.Any(s => s.Name is null || s.Publish is null || s.Key is null || HostedService.Find(s.Name) is null))
            throw new HostSettingsException("The host in the VM answered `front show` with a plan that names no services, or a service without its name, ports or key.");
        return plan;
    }

    /// <summary>The settings of a host that runs these services, as the front's routes need them: each service and the ports it publishes.</summary>
    public HostSettings Settings(HostSettings windows) =>
        windows with { Services = [.. Services.Select(s => new HostedService(HostedService.Find(s.Name)!, "", s.Publish))] };

    /// <summary>The keys of <paramref name="service"/>'s header: the current one first.</summary>
    public IReadOnlyList<byte[]> KeysOf(string service) => Services.FirstOrDefault(s => s.Name == service) is { } found
        ? [Convert.FromBase64String(found.Key), .. found.Other is null ? Array.Empty<byte[]>() : [Convert.FromBase64String(found.Other)]]
        : [];
}

/// <summary>One service of a <see cref="HostFrontPlan"/>.</summary>
public sealed record HostFrontPlanService(
    [property: JsonPropertyName("service")] string Name,
    [property: JsonPropertyName("publish")] IReadOnlyList<int> Publish,
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("other")] string? Other);
