using System.Text.Json;
using System.Text.Json.Serialization;

namespace DbDataKit.Containers.Spike;

/// <summary>
/// The spike's settings, written by <c>spike.ps1 install</c> to <c>&lt;data&gt;\spike.json</c> from what the owner filled in
/// (<c>spike.settings.psd1</c>). No secret is in it: the service account's password is asked for when a check needs it and passed to the service in
/// the control call's body.
/// </summary>
public sealed record SpikeSettings
{
    public required string Data { get; init; }

    public string SessionName { get; init; } = "dbdatakit-spike";

    public int SessionMemoryMb { get; init; } = 4096;

    public int SessionCpus { get; init; } = 2;

    /// <summary>The host name containers use for the Windows host's loopback (wslc's host loopback setting).</summary>
    public string HostLoopbackName { get; init; } = "spike-host";

    public SpikePorts Ports { get; init; } = new();

    public SpikeImages Images { get; init; } = new();

    public SpikeDomain Domain { get; init; } = new();

    /// <summary>Whether the checks that need a domain are skipped (<c>spike.ps1 -NoDomain</c>).</summary>
    public bool NoDomain { get; init; }

    [JsonIgnore]
    public string Storage => Path.Combine(Data, "WslcData");

    [JsonIgnore]
    public string Results => Path.Combine(Data, "results");

    [JsonIgnore]
    public string ConfigFolder => Path.Combine(Data, "config");

    [JsonIgnore]
    public string RunsFolder => Path.Combine(Data, "runs");

    [JsonIgnore]
    public string Logs => Path.Combine(Data, "logs");

    [JsonIgnore]
    public string TokenFile => Path.Combine(Data, "control.token");

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static SpikeSettings Load(string data)
    {
        var file = Path.Combine(data, "spike.json");
        if (!File.Exists(file)) throw new FileNotFoundException($"The spike's settings file {file} is missing; run spike.ps1 install first.", file);
        var settings = JsonSerializer.Deserialize<SpikeSettings>(File.ReadAllText(file), Json) ?? throw new InvalidDataException($"{file} holds no settings.");
        return settings with { Data = data };
    }
}

/// <summary>The ports of the spike: the front's on every address of the machine, the rest on the host's loopback or published by wslc.</summary>
public sealed record SpikePorts
{
    public int FrontHttp { get; init; } = 18480;

    public int FrontHttps { get; init; } = 18443;

    /// <summary>The control port spike.ps1 calls, on <c>localhost</c> only.</summary>
    public int Control { get; init; } = 18481;

    /// <summary>A listener on the Windows host's 127.0.0.1 that containers reach through host loopback.</summary>
    public int HostLoopback { get; init; } = 18482;

    public int ServiceAHttp { get; init; } = 18490;

    public int ServiceAH2c { get; init; } = 18491;

    public int ServiceANegotiate { get; init; } = 18492;

    public int ServiceBHttp { get; init; } = 18493;
}

/// <summary>The spike's images, as <c>images\spike-images.tar</c> holds them.</summary>
public sealed record SpikeImages
{
    public string File { get; init; } = "spike-images.tar";

    public string Base { get; init; } = "dbdatakit-spike-base:1";

    public string ServiceA { get; init; } = "dbdatakit-spike-service-a:1";

    public string ServiceB { get; init; } = "dbdatakit-spike-service-b:1";

    public string Run { get; init; } = "dbdatakit-spike-run:1";

    /// <summary>The users the images set (their <c>USER</c>), which the volumes are made for.</summary>
    public int ServiceAUid { get; init; } = 10101;

    public int ServiceBUid { get; init; } = 10102;

    public int ServicesGid { get; init; } = 10100;

    public int RunUid { get; init; } = 65534;
}

/// <summary>The test domain, the service account and the optional servers; a check whose setting is empty is skipped, naming the setting.</summary>
public sealed record SpikeDomain
{
    public string Domain { get; init; } = "";

    public string Realm { get; init; } = "";

    public string ServiceAccount { get; init; } = "";

    public int ServiceAccountKvno { get; init; }

    public string SpnHost { get; init; } = "";

    public string Salt { get; init; } = "";

    public string SqlServer { get; init; } = "";

    public string PostgresHost { get; init; } = "";

    public string PostgresDatabase { get; init; } = "postgres";

    public string PostgresUser { get; init; } = "";

    public string IisUrl { get; init; } = "";

    public string LdapUser { get; init; } = "";

    public string OdbcConnectionString { get; init; } = "";

    public string SsasMdx { get; init; } = "";

    public string SsasDax { get; init; } = "";

    public string SsasDmv { get; init; } = "";

    [JsonIgnore]
    public string EffectiveRealm => Realm.Length > 0 ? Realm.ToUpperInvariant() : Domain.ToUpperInvariant();
}
