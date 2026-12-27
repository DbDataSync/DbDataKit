using DbDataKit.Apps;
using DbDataKit.Config.Git;
using DbDataGateway.Server.Tls;

namespace DbDataGateway.Server.Serving;

/// <summary>
/// The group's host bindings as this instance uses them: <c>gateway/host-bindings.yaml</c> of its configuration folder (<see cref="HostBindings"/>), read again when the file changes and at least every <see cref="Lifetime"/>, so bindings the
/// console sends, or a file edited by hand, are routed at once. A file that does not read leaves the last bindings read in use and says why (<see cref="LastProblem"/>); before the first read succeeds there are none. A change saved here is
/// recorded in the person's name, for the console to take into its repository and send to the group's other instances.
/// Design: docs/apps.md#host-bindings
/// </summary>
public sealed class GatewayHostBindings(string configDirectory, GatewayHostNames names, IConfigChangeLog? changes = null, TimeProvider? clock = null)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(3);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private HostBindingList _list = HostBindingList.Empty;
    private DateTimeOffset _readAt = DateTimeOffset.MinValue;
    private (DateTime, long) _stamp;

    /// <summary>The file the bindings are kept in.</summary>
    public string FilePath { get; } = Path.Combine(configDirectory, HostBindings.FileName);

    /// <summary>The bindings as the file holds them, read again when the copy held is older than <see cref="Lifetime"/> or the file changed.</summary>
    public HostBindingList Current()
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            var stamp = Stamp();
            if (now - _readAt < Lifetime && stamp == _stamp) return _list;
            _stamp = stamp;
            try
            {
                _list = HostBindings.ReadFile(configDirectory);
                LastProblem = null;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                // recovery: the file does not read; the last bindings read stay in use, and the next call tries again after the lifetime
                LastProblem = ex.Message;
            }
            _readAt = now;
            return _list;
        }
    }

    /// <summary>
    /// The bindings that are served: those whose name the host-name list holds or covers. A binding left behind by a name taken off the list (a file edited by hand) is not served, so a name never answers for an app without the
    /// administrator having put it on the list.
    /// </summary>
    public HostBindingList Served()
    {
        var list = names.Current();
        var current = Current();
        return current.Bindings.All(b => list.Covers(b.Name)) ? current : new HostBindingList([.. current.Bindings.Where(b => list.Covers(b.Name))]);
    }

    /// <summary>Why the last read failed, or null.</summary>
    public string? LastProblem { get; private set; }

    // when the file was last written and its length: a file the console just put in place is read at once, not after the lifetime
    private (DateTime, long) Stamp()
    {
        var file = new FileInfo(FilePath);
        return file.Exists ? (file.LastWriteTimeUtc, file.Length) : default;
    }

    /// <summary>Writes <paramref name="list"/> into the file, records the change in <paramref name="author"/>'s name and uses it here at once.</summary>
    public void Save(HostBindingList list, GitAuthor author)
    {
        ArgumentNullException.ThrowIfNull(author);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, HostBindings.ToFile(list));
        File.Move(temporary, FilePath, overwrite: true);
        changes?.CommitChanges([FilePath], $"Set the host bindings ({(list.Bindings.Count == 0 ? "none" : string.Join(", ", list.Bindings.Select(b => $"{b.Name} to {b.Instance}")))})", author);
        lock (_gate)
        {
            _list = list;
            _stamp = Stamp();
            _readAt = _clock.GetUtcNow();
            LastProblem = null;
        }
    }
}
