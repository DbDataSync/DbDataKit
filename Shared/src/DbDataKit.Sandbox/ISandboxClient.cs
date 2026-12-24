namespace DbDataKit.Sandbox;

/// <summary>
/// What the Runner and the Workspace ask for sandboxed runs. Two kinds answer: the sandbox launcher on the machine (<see cref="SandboxClient"/>), and
/// the host service through the service container's endpoint (<see cref="HostSandboxClient"/>). A service uses the same calls with either:
/// <code>
/// await using var run = await sandbox.CreateRunAsync(request, cancel);
/// File.WriteAllText(Path.Combine(run.Folder, "input.json"), input);    // the inputs, before the start
/// var result = await run.StartAsync(cancel);
/// var output = File.ReadAllText(Path.Combine(run.Folder, "out.json"));  // the outputs, before the run is disposed
/// </code>
/// Design: docs/sandbox.md#a-run-and-its-folder
/// </summary>
public interface ISandboxClient
{
    /// <summary>What answers, in a service's messages: "the sandbox launcher" or "the host service".</summary>
    string Name { get; }

    /// <summary>The program that answers, as a person finds it on the machine: <c>dbdatakit-sandbox</c> or <c>dbdatakit</c>.</summary>
    string Program { get; }

    /// <summary>
    /// Where an administrator raises the ceilings of <see cref="LimitsAsync"/>, relative to the answering program's own folders (a container's
    /// mounts make an absolute path misleading), or null when the ceilings have no setting there.
    /// </summary>
    string? CeilingSettings { get; }

    /// <summary>Where the service asks: the launcher's socket or pipe, or the host's endpoint.</summary>
    string Address { get; }

    /// <summary>
    /// True when a run reaches a socket its caller listens on in the run's folder only through the relay in its container: the request names the
    /// socket in <see cref="SandboxRequest.Relay"/>, and the run connects to it at <see cref="SandboxRelay.InsidePath"/>. False when the run reaches
    /// the socket at <c>/work/&lt;name&gt;</c> itself.
    /// </summary>
    bool Relayed { get; }

    /// <summary>The ceilings of a request. Throws <see cref="SandboxUnavailableException"/> when nothing answers, and <see cref="SandboxRefusedException"/> when the question is refused.</summary>
    Task<SandboxLimits> LimitsAsync(CancellationToken cancel);

    /// <summary>
    /// Opens a run. Throws <see cref="SandboxUnavailableException"/> when nothing answers or no container platform runs behind it (the service's
    /// <c>sandbox.missing</c> then decides), and <see cref="SandboxRefusedException"/> when the request is refused or fails.
    /// </summary>
    Task<ISandboxRun> CreateRunAsync(SandboxRequest request, CancellationToken cancel);

    /// <summary>
    /// Shares <paramref name="fill"/>'s files under <paramref name="path"/> once, for runs to name in <see cref="SandboxRequest.ReadOnly"/>; a path
    /// that is shared already is used as it is, and <paramref name="fill"/> is then not called. Returns the shared copy as this caller sees it, so a
    /// caller can check it against the files it was made from when another account may have shared the path first; null when the caller cannot
    /// see it, which is when only this service's own runs read its shares.
    /// </summary>
    Task<string?> ShareOnceAsync(string path, Action<string> fill, CancellationToken cancel);

    /// <summary>
    /// Removes the folder this caller shared under <paramref name="path"/>, unless a run reads it now (the caller asks again once the run ends) or it is not
    /// shared. Throws <see cref="SandboxRefusedException"/> naming why when the path was shared by another account, and
    /// <see cref="SandboxUnavailableException"/> when nothing answers.
    /// </summary>
    Task<SandboxUnshareAnswer> UnshareAsync(string path, CancellationToken cancel);
}

/// <summary>What a removal of a shared folder did.</summary>
public enum SandboxUnshare
{
    /// <summary>The folder is gone.</summary>
    Removed,

    /// <summary>Nothing is shared under the path for this caller: nothing was removed.</summary>
    NotShared,

    /// <summary>A run reads the folder now: nothing was removed, and the caller asks again after the run ends.</summary>
    InUse,
}

/// <summary>The answer to a removal of a shared folder, with the sentence that explains it.</summary>
public sealed record SandboxUnshareAnswer(SandboxUnshare Outcome, string Message)
{
    /// <summary>The value of <c>unshare</c> in an answer on the wire.</summary>
    public static string Name(SandboxUnshare outcome) => outcome switch
    {
        SandboxUnshare.Removed => "removed",
        SandboxUnshare.NotShared => "not_shared",
        _ => "in_use",
    };

    /// <summary>The answer as one line of the launcher's or the host's protocol: <c>{"unshare":"removed","message":"..."}</c>.</summary>
    public System.Text.Json.Nodes.JsonObject ToJson() => new() { ["unshare"] = Name(Outcome), ["message"] = Message };

    /// <summary>The answer an object on the wire carries, or null when it is no answer to a removal.</summary>
    public static SandboxUnshareAnswer? From(System.Text.Json.Nodes.JsonNode? node)
    {
        if (node is not System.Text.Json.Nodes.JsonObject o || o["unshare"] is not System.Text.Json.Nodes.JsonValue v || !v.TryGetValue<string>(out var name)) return null;
        var outcome = Enum.GetValues<SandboxUnshare>().Cast<SandboxUnshare?>().FirstOrDefault(x => Name(x!.Value) == name);
        return outcome is null ? null : new SandboxUnshareAnswer(outcome.Value, o["message"] is System.Text.Json.Nodes.JsonValue m && m.TryGetValue<string>(out var text) ? text : name);
    }
}

/// <summary>An open run: its id, its folder as the caller sees it, and its start. Disposing it ends the run and removes its folder.</summary>
public interface ISandboxRun : IAsyncDisposable
{
    /// <summary>The id the launcher or the host gave the run.</summary>
    string Id { get; }

    /// <summary>The run's folder as the caller sees it: the caller writes the inputs here before the start and reads the outputs after.</summary>
    string Folder { get; }

    /// <summary>Starts the run and waits for its end; a run starts once.</summary>
    Task<SandboxResult> StartAsync(CancellationToken cancel);
}
