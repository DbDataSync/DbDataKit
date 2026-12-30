using System.Text.Json.Nodes;
using DbDataKit.Sandbox;

namespace DbDataKit.Host;

/// <summary>
/// The AppArmor profile of the containers the host starts on rootful Podman where Podman uses AppArmor. Every service, state, vault, egress and run container has
/// <c>no-new-privileges</c>, so on such a machine Podman runs each process under the container's profile stacked on crun's. Podman's own profile then
/// refuses every signal between two processes of one container; this profile has its rules and allows those signals. install.sh writes it to
/// <see cref="ProfilePath"/> and loads it, and the host names it in each container's security options.
/// Design: docs/host-service.md#what-the-platform-needs
/// </summary>
public static class HostAppArmor
{
    /// <summary>The profile's name, which each container's security option names.</summary>
    public const string ProfileName = "dbdatakit-container";

    /// <summary>Where install.sh writes the profile; the system's AppArmor service loads every profile of the folder at each boot.</summary>
    // the absolute path of the machine's own AppArmor folder, which the commands a person types on the machine name
    public const string ProfilePath = "/etc/apparmor.d/" + ProfileName;

    /// <summary>The security option of a container that runs under the profile.</summary>
    public const string SecurityOption = "apparmor=" + ProfileName;

    /// <summary>The profile's text, as install.sh writes it (<c>dbdatakit container apparmor</c> prints it).</summary>
    public static string Profile { get; } = ReadProfile();

    private static string ReadProfile()
    {
        using var stream = typeof(HostAppArmor).Assembly.GetManifestResourceStream(ProfileName + ".apparmor")
            ?? throw new InvalidOperationException($"The host's program carries no AppArmor profile {ProfileName}.apparmor.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// The security option every container the host starts on <paramref name="api"/> gets: <see cref="SecurityOption"/> on Podman that reports
    /// AppArmor enabled (<c>host.security.apparmorEnabled</c>), and null on Docker and on Podman without AppArmor, which refuses a named profile.
    /// </summary>
    public static async Task<string?> OptionAsync(DockerApi api, CancellationToken cancel)
    {
        if (!DockerApi.IsPodman(await api.VersionAsync(cancel))) return null;
        var info = await api.PodmanInfoAsync(cancel);
        return info["host"]?["security"]?["apparmorEnabled"] is JsonValue enabled && enabled.TryGetValue<bool>(out var on) && on ? SecurityOption : null;
    }

    /// <summary>
    /// The command of the short container <see cref="ProblemAsync"/> starts: a process ends another of the same container with a signal. Under a
    /// profile that refuses it, <c>kill</c> says "Permission denied" and the container exits with 3.
    /// </summary>
    internal static readonly string[] CheckCommand = ["sh", "-c", "sleep 30 & pid=$!; kill $pid || exit 3; wait $pid; exit 0"];

    /// <summary>
    /// Starts a short container of <paramref name="image"/> under the profile, with the options every service container has, and returns why the
    /// profile cannot be used: Podman's error when the profile is not loaded, or what <c>kill</c> said when a signal between two of its processes was
    /// refused. Null when the signal reached the other process.
    /// </summary>
    public static async Task<string?> ProblemAsync(DockerApi api, string image, string name, CancellationToken cancel)
    {
        var body = new JsonObject
        {
            ["Image"] = image,
            ["Entrypoint"] = new JsonArray([.. CheckCommand.Select(word => (JsonNode?)word)]),
            ["Cmd"] = new JsonArray(),
            ["Env"] = new JsonArray(),
            ["NetworkDisabled"] = true,
            ["HostConfig"] = new JsonObject
            {
                ["NetworkMode"] = "none",
                ["ReadonlyRootfs"] = true,
                ["Tmpfs"] = new JsonObject { ["/tmp"] = "rw,nosuid,nodev,size=1m,mode=1777" },
                ["Privileged"] = false,
                ["CapDrop"] = new JsonArray("ALL"),
                ["SecurityOpt"] = new JsonArray("no-new-privileges", SecurityOption),
                ["IpcMode"] = "private",
                ["RestartPolicy"] = new JsonObject { ["Name"] = "no" },
            },
        };
        // a check an earlier command left, stopped before it removed its container
        await api.RemoveAsync(name, cancel);
        string id;
        try
        {
            id = await api.CreateAsync(body, cancel, name);
        }
        catch (InvalidOperationException e)
        {
            // recovery: Podman's refusal of the profile is the check's answer, with its words
            return NotLoaded(e.Message);
        }
        string? problem;
        try
        {
            try
            {
                await api.StartAsync(id, cancel);
            }
            catch (InvalidOperationException e)
            {
                // recovery: Podman's refusal of the profile is the check's answer, with its words
                problem = NotLoaded(e.Message);
                return await RemoveAsync(api, id) is { } left ? $"{problem} {left}" : problem;
            }
            var exit = await api.WaitAsync(id, cancel);
            var (stdout, stderr, _) = exit == 0 ? ("", "", false) : await api.LogsAsync(id, 4096, cancel);
            var said = (stderr + stdout).Trim();
            problem = exit == 0 ? null
                : $"Under the AppArmor profile {ProfileName}, a process of a container could not end another process of the same container with a signal " +
                  $"(exit code {exit}{(said.Length > 0 ? $": {said}" : "")}). The profile loaded on this machine is not the one this host carries: " +
                  $"load it again with `dbdatakit container apparmor > {ProfilePath}` and `apparmor_parser -r {ProfilePath}`.";
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidOperationException or OperationCanceledException)
        {
            // the check's own failure goes on; a container that could not be removed is named on it
            if (await RemoveAsync(api, id) is { } left) e.Data["container"] = left;
            throw;
        }
        return await RemoveAsync(api, id) is { } notRemoved ? (problem is null ? notRemoved : $"{problem} {notRemoved}") : problem;
    }

    private static string NotLoaded(string said) =>
        $"Podman could not start a container under the AppArmor profile {ProfileName}: {said} " +
        $"Write and load the profile with install.sh, or with `dbdatakit container apparmor > {ProfilePath}` and `apparmor_parser -r {ProfilePath}`.";

    // removes the check's container, and says so when the platform would not
    private static async Task<string?> RemoveAsync(DockerApi api, string id)
    {
        try
        {
            await api.RemoveAsync(id, CancellationToken.None);
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidOperationException)
        {
            // recovery: the check's answer names the container left behind, with the platform's words
            return $"The check's container {id} could not be removed ({e.Message}); remove it with `podman rm -f {id}`.";
        }
    }
}
