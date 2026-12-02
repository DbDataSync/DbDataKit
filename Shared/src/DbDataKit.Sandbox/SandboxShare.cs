using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Sandbox;

/// <summary>
/// How a caller puts files into the launcher's <c>shared</c> folder, which runs read and callers cannot write. The caller asks to share a path
/// (<c>{"share":"packages/orders/1.4.0"}</c>); the launcher makes a staging folder for the caller's group under <c>runs</c>; the caller fills it
/// and sends <c>{"seal":true}</c>. The launcher then takes the folder from the caller (its owner, group and modes become the launcher's, so the
/// caller can change nothing in it any more), refuses it when it holds a link or anything that is not a file or a folder, and moves it to
/// <c>shared/&lt;path&gt;</c>, where it stays as it is: a path already shared is refused. A connection that closes before the seal deletes
/// the staging folder.
/// </summary>
public static class SandboxShare
{
    internal static bool IsShare(string line, out string? path)
    {
        path = null;
        try
        {
            if (JsonNode.Parse(line) is JsonObject { Count: 1 } o && o["share"] is JsonValue v && v.TryGetValue<string>(out var p))
            {
                path = p;
                return true;
            }
        }
        catch (JsonException)
        {
        }
        return false;
    }

    internal static bool IsSeal(string line)
    {
        try
        {
            return JsonNode.Parse(line) is JsonObject { Count: 1 } o && o["seal"] is JsonValue v && v.TryGetValue<bool>(out var seal) && seal;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Makes the staging folder for a share of <paramref name="path"/>, or says why not.</summary>
    public static (string? Id, string? Folder, string? Refusal) Open(SandboxLauncherSettings settings, string path, int callerGid) =>
        Open(settings, path, new SandboxCaller(-1, callerGid));

    /// <summary>Makes the staging folder for a share of <paramref name="path"/> that <paramref name="caller"/> fills, or says why not.</summary>
    public static (string? Id, string? Folder, string? Refusal) Open(SandboxLauncherSettings settings, string path, SandboxCaller caller)
    {
        if (SandboxRequestCheck.CheckSharedPath(settings.Root, path) is { } why) return (null, null, why);
        if (Directory.Exists(settings.SharedFolder + "/" + path) || File.Exists(settings.SharedFolder + "/" + path))
            return (null, null, $"The folder '{path}' is shared already; a shared folder does not change.");
        var id = RandomNumberGenerator.GetHexString(24, lowercase: true);
        var folder = settings.RunsFolder + "/" + id;
        SandboxFolders.CreateRunFolder(folder, caller);
        return (id, folder, null);
    }

    /// <summary>
    /// Takes the staging folder from the caller and copies it to <c>shared/&lt;path&gt;</c>; null when it is shared, else why not. The folder is
    /// first made the launcher's alone (mode 0700, then each entry the launcher's; on Windows an access list of the launcher's), so the caller can
    /// change nothing in it while it is read; then
    /// each entry is copied into a folder the launcher makes, so a file the caller still holds open is not the file that is shared.
    /// </summary>
    public static string? Seal(SandboxLauncherSettings settings, string staging, string path, ILogger log)
    {
        SandboxFolders.TakeOver(staging, (UnixFileMode)0x1C0);
        var entries = new List<(string Relative, SandboxFolders.EntryKind Kind, bool Executable)>();
        var pending = new Stack<string>([staging]);
        while (pending.TryPop(out var folder))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions { AttributesToSkip = 0 }))
            {
                var (kind, executable) = SandboxFolders.Stat(entry);
                var relative = Path.GetRelativePath(staging, entry);
                if (kind == SandboxFolders.EntryKind.Other)
                    return $"The folder to share holds {relative}, which is a link or not a file or a folder; a shared folder holds only files and folders.";
                SandboxFolders.TakeOver(entry, kind == SandboxFolders.EntryKind.Folder ? (UnixFileMode)0x1C0 : (UnixFileMode)0x180);
                entries.Add((relative, kind, executable));
                if (kind == SandboxFolders.EntryKind.Folder) pending.Push(entry);
            }
        }
        var target = settings.SharedFolder + "/" + path;
        if (Directory.Exists(target) || File.Exists(target)) return $"The folder '{path}' is shared already; a shared folder does not change.";
        var copy = settings.SharedFolder + "/.sharing-" + Path.GetFileName(staging);
        Directory.CreateDirectory(copy);
        try
        {
            foreach (var (relative, kind, executable) in entries.OrderBy(e => e.Relative.Count(c => c is '/' or '\\')))
            {
                var to = copy + "/" + relative;
                if (kind == SandboxFolders.EntryKind.Folder)
                {
                    Directory.CreateDirectory(to);
                    continue;
                }
                File.Copy(staging + "/" + relative, to);
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(to, executable ? (UnixFileMode)0x1ED : (UnixFileMode)0x1A4);
            }
            if (!OperatingSystem.IsWindows())
            {
                foreach (var (relative, kind, _) in entries.Where(e => e.Kind == SandboxFolders.EntryKind.Folder))
                    File.SetUnixFileMode(copy + "/" + relative, (UnixFileMode)0x1ED);
                File.SetUnixFileMode(copy, (UnixFileMode)0x1ED);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(copy, target);
        }
        finally
        {
            if (Directory.Exists(copy)) SandboxFolders.Delete(copy, log);
        }
        log.LogInformation("Shared the folder {Path} ({Entries} entries).", path, entries.Count);
        return null;
    }
}
