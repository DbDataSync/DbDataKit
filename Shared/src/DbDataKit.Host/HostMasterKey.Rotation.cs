using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DbDataKit.Security.Acl;

namespace DbDataKit.Host;

/// <summary>A rotation of the host's master key that has not finished.</summary>
/// <param name="From">The master key the services' key rings were wrapped under when it started.</param>
/// <param name="To">The new master key.</param>
/// <param name="Started">When it started.</param>
/// <param name="Rewrapped">The services whose key ring is wrapped under <paramref name="To"/> now.</param>
public sealed record HostKeyRotationRunning(string From, string To, DateTimeOffset Started, IReadOnlyList<string> Rewrapped);

/// <summary>The record of the master key's rotations: when the last one finished, and the one that runs.</summary>
/// <param name="LastRotated">When the last rotation finished; null when the key was never rotated.</param>
/// <param name="Running">The rotation that has not finished, or null.</param>
public sealed record HostKeyRotationState(DateTimeOffset? LastRotated, HostKeyRotationRunning? Running);

public sealed partial class HostMasterKey
{
    /// <summary>The file in the master key's folder that records the rotations: JSON, readable by root alone.</summary>
    public const string RotationFile = DbDataKit.Hosting.Startup.HostFolderNames.RotationFile;

    private static readonly JsonSerializerOptions RotationJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private string RotationPath => Path.Combine(Folder, RotationFile);

    /// <summary>The record of the rotations; no rotation and no date when the file is not there.</summary>
    public HostKeyRotationState ReadRotation()
    {
        if (!File.Exists(RotationPath)) return new HostKeyRotationState(null, null);
        try
        {
            return JsonSerializer.Deserialize<HostKeyRotationState>(File.ReadAllText(RotationPath), RotationJson)
                ?? throw new InvalidDataException($"{RotationPath} is empty.");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{RotationPath} is not a record of the master key's rotations: {e.Message} Restore it, or delete it if no rotation runs.", e);
        }
    }

    /// <summary>
    /// Starts a rotation, or returns the one that has not finished. The new key's id is written to <see cref="RotationFile"/> before the key is made,
    /// so a stop between the two leaves no key nobody knows of: the next run makes it. The key in use stays the active one until
    /// <see cref="FinishRotation"/>.
    /// </summary>
    public HostKeyRotationRunning BeginRotation(DateTimeOffset now)
    {
        var state = ReadRotation();
        var running = state.Running;
        if (running is null)
        {
            running = new HostKeyRotationRunning(ring.ActiveKeyId, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)), now, []);
            WriteRotation(state with { Running = running });
        }
        if (!ring.KeyIds().Contains(running.To, StringComparer.Ordinal))
        {
            if (running.Rewrapped.Count > 0)
                throw new InvalidDataException($"{RotationPath} says the key rings of {string.Join(", ", running.Rewrapped)} are wrapped under the master key {running.To}, which is not in {Folder}. Import its export (`dbdatakit key import`) or restore the folder.");
            var key = RandomNumberGenerator.GetBytes(DbDataKit.Secrets.Store.KeyRing.KeyLength);
            try
            {
                ring.AddKey(running.To, key, activate: false);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
        return running;
    }

    /// <summary>
    /// The keys a container of <paramref name="service"/> is given while its key ring is written again: the new master key's, which it wraps with,
    /// and the old one's as the other key, so every file opens whichever one it is under.
    /// </summary>
    public (byte[] Key, byte[]? Other) RewrapKeys(string service)
    {
        var running = ReadRotation().Running ?? throw new InvalidOperationException("No rotation of the master key runs.");
        return (Derive(running.To, service), ring.KeyIds().Contains(running.From, StringComparer.Ordinal) ? Derive(running.From, service) : null);
    }

    /// <summary>Records that the key ring of <paramref name="service"/> is wrapped under the new master key now.</summary>
    public void MarkRewrapped(string service)
    {
        var state = ReadRotation();
        if (state.Running is not { } running || running.Rewrapped.Contains(service)) return;
        WriteRotation(state with { Running = running with { Rewrapped = [.. running.Rewrapped, service] } });
    }

    /// <summary>
    /// Ends the rotation once every service's ring is under the new master key: the new key becomes the active one, the old one is deleted, and the
    /// date is kept. Run again after a stop, it does what is left.
    /// </summary>
    public DateTimeOffset FinishRotation(DateTimeOffset now)
    {
        var state = ReadRotation();
        if (state.Running is not { } running) return state.LastRotated ?? throw new InvalidOperationException("No rotation of the master key runs.");
        ring.Activate(running.To);
        if (running.From != running.To && ring.KeyIds().Contains(running.From, StringComparer.Ordinal)) ring.DeleteKey(running.From);
        lock (gate)
        {
            if (opened.Remove(running.From, out var held)) CryptographicOperations.ZeroMemory(held);
        }
        WriteRotation(new HostKeyRotationState(now, null));
        return now;
    }

    // written restricted to root in a file of its own, then moved over the record, so a stop never leaves half a record
    private void WriteRotation(HostKeyRotationState state)
    {
        var temp = RotationPath + "." + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4)) + ".tmp";
        try
        {
            AclHelper.WriteAllBytesRestricted(temp, JsonSerializer.SerializeToUtf8Bytes(state, RotationJson), []);
            File.Move(temp, RotationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
