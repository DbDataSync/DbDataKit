using System.Text.Json;
using System.Text.Json.Serialization;
using DbDataKit.Web.Trust;

namespace DbDataKit.Host;

/// <summary>A name the Windows front answers on and the SHA-256 thumbprint (<c>sha256:&lt;hex&gt;</c>) of the certificate it serves for it.</summary>
public sealed record HostFrontCertificate([property: JsonPropertyName("name")] string Name, [property: JsonPropertyName("thumbprint")] string Thumbprint);

/// <summary>
/// The certificates the host on Windows serves in front of the host in its VM, which the host on Windows tells the host in the VM
/// (<c>dbdatakit front served</c>) when its front starts and when it binds a renewed certificate. The host in the VM keeps them in
/// <c>&lt;folders&gt;/front-certificates.json</c> and gives them in its configuration report, so the console names the certificate a client on
/// another machine is served, not its own, in the join command it prints.
/// Design: docs/host-service.md#the-configuration-report
/// </summary>
public static class HostFrontCertificates
{
    /// <summary>The file's version, its first field.</summary>
    public const string Schema = "front-certificates/1";

    /// <summary>The file's name in the host's folders.</summary>
    public const string FileName = "front-certificates.json";

    private sealed record Document(
        [property: JsonPropertyName("schema")] string? Schema,
        [property: JsonPropertyName("served")] IReadOnlyList<HostFrontCertificate>? Served);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>The file in <paramref name="folders"/>.</summary>
    public static string PathIn(string folders) => Path.Combine(folders, FileName);

    /// <summary>The certificates the file in <paramref name="folders"/> names; none when there is no file. A file of another schema is refused naming both.</summary>
    public static IReadOnlyList<HostFrontCertificate> Load(string folders)
    {
        var path = PathIn(folders);
        if (!File.Exists(path)) return [];
        Document? document;
        try
        {
            document = JsonSerializer.Deserialize<Document>(File.ReadAllText(path), Json);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path} is not the front's certificates as the host writes them: {e.Message}", e);
        }
        if (document?.Schema != Schema) throw new InvalidDataException($"{path} is of the schema {document?.Schema ?? "(none)"}; this host reads {Schema}.");
        return document.Served ?? [];
    }

    /// <summary>Writes <paramref name="served"/> into the file in <paramref name="folders"/>, in place of what it named.</summary>
    public static void Save(string folders, IReadOnlyList<HostFrontCertificate> served)
    {
        var path = PathIn(folders);
        var partial = path + ".writing";
        File.WriteAllText(partial, JsonSerializer.Serialize(new Document(Schema, served), Json));
        File.Move(partial, path, overwrite: true);
    }

    /// <summary>
    /// The certificate of a word of <c>front served</c>: <c>&lt;name&gt;=sha256:&lt;64 hex digits&gt;</c>. Throws <see cref="ArgumentException"/>
    /// naming what is wrong.
    /// </summary>
    public static HostFrontCertificate Parse(string word)
    {
        var at = word.IndexOf('=', StringComparison.Ordinal);
        var name = at > 0 ? word[..at] : "";
        if (Uri.CheckHostName(name) is UriHostNameType.Unknown or UriHostNameType.Basic || Thumbprints.Parse(word[(at + 1)..]) is not { } hex)
            throw new ArgumentException($"'{word}' is not a name the front answers on and its certificate's thumbprint, such as suite.example.com=sha256:<64 hex digits>.");
        return new HostFrontCertificate(name.ToLowerInvariant(), Thumbprints.Format(hex));
    }
}
