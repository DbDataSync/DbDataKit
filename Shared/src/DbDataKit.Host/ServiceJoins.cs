using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.Host;

/// <summary>What <see cref="ServiceJoins.PrepareAsync"/> found or did for a service before its start.</summary>
public enum JoinStep
{
    /// <summary>The console lists the service already: nothing to do.</summary>
    Joined,

    /// <summary>A join request the host wrote earlier is in the service's host folder and its token still works.</summary>
    Waiting,

    /// <summary>The host wrote a new join request into the service's host folder.</summary>
    Written,
}

/// <summary>The console could not make a service's join request; the message says what the console answered.</summary>
public sealed class ServiceJoinException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Joins the services the host starts beside its console, with nothing typed. Before the host starts a service other than the console, it asks the
/// console, by running the console's own command in the console's container as the console's account, whether it lists the service. When it does
/// not, the host has the console make a single-use join token (<c>setup invite</c>) and writes the join request the console gives back into the
/// service's host folder, owned by the service's account and readable by it alone. The service joins the console at its start, at the address
/// <c>https://console:7800</c>, and the console calls it back at its container's host name, the service's name.
/// Design: docs/host-service.md#joining-the-services
/// </summary>
public sealed class ServiceJoins(IServiceContainers platform, TimeProvider? clock = null)
{
    /// <summary>The address the services reach the console at: its container's host name on their shared network, and the port its image listens on.</summary>
    public const string ConsoleAddress = "https://console:7800";

    /// <summary>How long a token the host has made works, in minutes. A request older than this is replaced at the service's next start.</summary>
    public const int TokenMinutes = 15;

    /// <summary>The name of the join request in a service's host folder, as the services read it.</summary>
    public const string RequestFileName = "join-request.yaml";

    /// <summary>The longest join request the host takes from the console; a request is a few hundred bytes.</summary>
    public const int MaxRequestBytes = 4096;

    /// <summary>The console's program in its image.</summary>
    public const string ConsoleProgram = "dbdatakit-console";

    private readonly TimeProvider clock = clock ?? TimeProvider.System;

    /// <summary>
    /// Makes sure <paramref name="service"/> joins the console when it starts: nothing when the console lists it or a request the host wrote is still
    /// waiting in <paramref name="folder"/>; otherwise a new request, written as <paramref name="uid"/>:<paramref name="gid"/> with mode 0600.
    /// <paramref name="console"/> is the console's running container.
    /// </summary>
    /// <exception cref="ServiceJoinException">The console's command failed or answered something the host cannot use.</exception>
    public async Task<JoinStep> PrepareAsync(string console, HostedService service, string folder, long uid, long gid, CancellationToken cancel)
    {
        var request = Path.Combine(folder, RequestFileName);
        // a request still waiting is the service's to take: a new token would leave the first one listed on the console until it ends
        if (File.Exists(request) && clock.GetUtcNow() - File.GetLastWriteTimeUtc(request) < TimeSpan.FromMinutes(TokenMinutes)) return JoinStep.Waiting;

        var listed = await ConsoleAsync(console, ["instance", "list", "--offline", "--format", "json"], cancel);
        foreach (var instance in listed?["instances"] as JsonArray ?? [])
            if (Uri.TryCreate((string?)instance?["url"], UriKind.Absolute, out var url) && string.Equals(url.Host, service.Name, StringComparison.OrdinalIgnoreCase))
                return JoinStep.Joined;

        var invited = await ConsoleAsync(console, ["setup", "invite", service.Name, "--url", ConsoleAddress, "--minutes", TokenMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture), "--format", "json"], cancel);
        if ((string?)invited?["request"] is not { Length: > 0 and <= MaxRequestBytes } text)
            throw new ServiceJoinException($"The console's `setup invite {service.Name}` gave no join request the host can write.");
        // a host folder on Windows is judged by its access list, which this host does not handle yet
        if (OperatingSystem.IsWindows()) throw new ServiceJoinException("This host writes join requests on Linux only.");
        HostFolders.WriteOwnedFile(request, Encoding.UTF8.GetBytes(text), uid, gid);
        return JoinStep.Written;
    }

    // runs the console's command in its container and returns the `data` of its JSON document
    private async Task<JsonNode?> ConsoleAsync(string console, string[] arguments, CancellationToken cancel)
    {
        var command = (string[])[ConsoleProgram, .. arguments];
        var (exit, stdout, stderr) = await platform.ExecAsync(console, command, cancel);
        JsonNode? document = null;
        try
        {
            document = JsonNode.Parse(stdout);
        }
        catch (JsonException e) when (exit == 0)
        {
            throw new ServiceJoinException($"The console's `{string.Join(' ', arguments.Take(2))}` did not answer with JSON: {Shorten(stdout)} {Shorten(stderr)}", e);
        }
        catch (JsonException)
        {
            // the command failed before it wrote its document; its own words follow
        }
        if (exit != 0)
        {
            var errors = document?["errors"] is JsonArray lines ? string.Join(" ", lines.Select(l => (string?)l)) : Shorten(stderr + " " + stdout);
            throw new ServiceJoinException($"The console's `{string.Join(' ', arguments.Take(2))}` exited with {exit}: {errors}");
        }
        return document?["data"];
    }

    private static string Shorten(string text) => text.Trim() is { Length: > 400 } longer ? longer[..400] + "..." : text.Trim();
}
