using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Web.Trust;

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
/// Joins the services the host starts beside its console, with nothing typed. The host knows a service by its instance id, which the service makes
/// at its first start and tells with its own <c>server id</c> in its running container; it asks the console, by running the console's own command
/// in the console's container as the console's account, whether it lists that id. A server the console lists at an address that names the
/// service, under another id, is another machine's and counts for nothing; a service the console lists under its id is joined wherever its address
/// is now. When the console does not list the id, or the service has not started yet and has none, the host has the console make a single-use join token (<c>setup invite</c>) and writes the join request the console gives back into the
/// service's host folder, owned by the service's account and readable by it alone. The service joins the console at its start, at the console's
/// listener for members (<c>https://console:7802</c>, which the console puts in the request), and the console calls it back at its container's host name, the service's name.
/// Design: docs/host-service.md#joining-the-services
/// </summary>
public sealed class ServiceJoins(IServiceContainers platform, TimeProvider? clock = null)
{
    /// <summary>The address the services reach the console at: its container's host name on their shared network, and the port its image listens on.</summary>
    public const string ConsoleAddress = "https://console:7800";

    /// <summary>Where the services join: the console's listener for members, which the console names in each join request it writes.</summary>
    public static string ConsoleMembersAddress => $"https://console:{DbDataKit.Hosting.Startup.SuiteServices.ConsoleMembersPort}";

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
    /// Makes sure <paramref name="service"/> joins the console when it starts: nothing when the console lists its instance <paramref name="id"/> or
    /// a request the host wrote is still waiting in <paramref name="folder"/>; otherwise a new request, written as <paramref name="uid"/>:<paramref name="gid"/>
    /// with mode 0600. <paramref name="console"/> is the console's running container; <paramref name="id"/> is null for a service that has none yet.
    /// </summary>
    /// <exception cref="ServiceJoinException">The console's command failed or answered something the host cannot use.</exception>
    public async Task<JoinStep> PrepareAsync(string console, HostedService service, string? id, string folder, long uid, long gid, CancellationToken cancel)
    {
        var request = Path.Combine(folder, RequestFileName);
        // a request still waiting is the service's to take: a new token would leave the first one listed on the console until it ends
        if (File.Exists(request) && clock.GetUtcNow() - File.GetLastWriteTimeUtc(request) < TimeSpan.FromMinutes(TokenMinutes)) return JoinStep.Waiting;

        if (id is not null)
        {
            var listed = await RunAsync(console, ConsoleProgram, ["instance", "list", "--offline", "--format", "json"], "console", cancel);
            foreach (var instance in listed?["instances"] as JsonArray ?? [])
                if (string.Equals((string?)instance?["id"], id, StringComparison.Ordinal)) return JoinStep.Joined;
        }

        // a Runner of another group than main joins with a token for its group, so the console hands it the key it keeps for that group
        string[] group = service.Group is { } named && named != DbDataKit.Hosting.Startup.ServerGroup.Default ? ["--group", named] : [];
        var invited = await RunAsync(console, ConsoleProgram, ["setup", "invite", service.Name, .. group, "--url", ConsoleAddress, "--minutes", TokenMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture), "--format", "json"], "console", cancel);
        if ((string?)invited?["request"] is not { Length: > 0 and <= MaxRequestBytes } text)
            throw new ServiceJoinException($"The console's `setup invite {service.Name}` gave no join request the host can write.");
        // a host folder on Windows is judged by its access list, which this host does not handle yet
        if (OperatingSystem.IsWindows()) throw new ServiceJoinException("This host writes join requests on Linux only.");
        HostFolders.WriteOwnedFile(request, Encoding.UTF8.GetBytes(text), uid, gid);
        return JoinStep.Written;
    }

    /// <summary>
    /// The instance id of <paramref name="service"/>, asked of its own <c>server id</c> in its running container <paramref name="container"/>; null
    /// while it has none (before its first start finished).
    /// </summary>
    /// <exception cref="ServiceJoinException">The service's command failed otherwise, or answered something the host cannot use.</exception>
    public async Task<string?> IdAsync(string container, HostedService service, CancellationToken cancel)
    {
        string[] arguments = ["server", "id", "--format", "json"];
        var (exit, stdout, stderr) = await platform.ExecAsync(container, [service.Service.Program, .. arguments], cancel);
        // the service's command exits with 1 while the service has no id
        if (exit == 1) return null;
        var answer = Data(exit, stdout, stderr, arguments, service.Name);
        return (string?)answer?["id"] is { Length: > 0 } id ? id : throw new ServiceJoinException($"The {service.Name}'s `server id` answered no id.");
    }

    // runs a program's command in a container and returns the `data` of its JSON document
    private async Task<JsonNode?> RunAsync(string container, string program, string[] arguments, string who, CancellationToken cancel)
    {
        var (exit, stdout, stderr) = await platform.ExecAsync(container, [program, .. arguments], cancel);
        return Data(exit, stdout, stderr, arguments, who);
    }

    // the `data` of a command's JSON document; `who` names the program's service in the error
    private static JsonNode? Data(int exit, string stdout, string stderr, string[] arguments, string who)
    {
        JsonNode? document = null;
        try
        {
            document = JsonNode.Parse(stdout);
        }
        catch (JsonException e) when (exit == 0)
        {
            throw new ServiceJoinException($"The {who}'s `{string.Join(' ', arguments.Take(2))}` did not answer with JSON: {Shorten(stdout)} {Shorten(stderr)}", e);
        }
        catch (JsonException)
        {
            // the command failed before it wrote its document; its own words follow
        }
        if (exit != 0)
        {
            var errors = document?["errors"] is JsonArray lines ? string.Join(" ", lines.Select(l => (string?)l)) : Shorten(stderr + " " + stdout);
            throw new ServiceJoinException($"The {who}'s `{string.Join(' ', arguments.Take(2))}` exited with {exit}: {errors}");
        }
        return document?["data"];
    }

    private static string Shorten(string text) => text.Trim() is { Length: > 400 } longer ? longer[..400] + "..." : text.Trim();
}

/// <summary>
/// Joins the services of a machine whose console runs on another machine (<see cref="HostSettings.Console"/>), with nothing typed after
/// <c>dbdatakit join</c>. For each service the host asks the console, signed with the machine's key (<see cref="HostMasterKey.MachineKey"/>), over TLS
/// pinned to the console's thumbprint, whether it lists the service's instance id, and otherwise for a join token for that service; the console
/// gives one only for a service, and a Runner's group, that the machine's token named. The host writes the join request into the service's host
/// folder as <see cref="ServiceJoins"/> does, with the address the console calls the service back at: this machine at the service's management port.
/// Design: docs/host-service.md#joining-a-console-on-another-machine
/// </summary>
public sealed class RemoteServiceJoins(HostConsole console, Func<HostedService, string?, CancellationToken, Task<HostTokenAnswer>> ask, TimeProvider? clock = null)
{
    private readonly TimeProvider clock = clock ?? TimeProvider.System;

    /// <summary>The joins of a machine whose requests are signed with <paramref name="key"/>.</summary>
    public static RemoteServiceJoins For(HostConsole console, Func<ConsoleSigningKey> key, TimeProvider? clock = null) =>
        new(console, (service, id, cancel) => HostJoinClient.TokenAsync(console.Address, console.SuiteRoot, key(), service.Name, service.Group, id, cancel, clock), clock);

    /// <summary>
    /// Makes sure <paramref name="service"/> joins the console when it starts, as <see cref="ServiceJoins.PrepareAsync"/> does for a console on this
    /// machine.
    /// </summary>
    /// <exception cref="ServiceJoinException">The console refused, could not be reached, or presented another certificate; the message says which.</exception>
    public async Task<JoinStep> PrepareAsync(HostedService service, string? id, string folder, long uid, long gid, CancellationToken cancel)
    {
        var request = Path.Combine(folder, ServiceJoins.RequestFileName);
        if (File.Exists(request) && clock.GetUtcNow() - File.GetLastWriteTimeUtc(request) < TimeSpan.FromMinutes(ServiceJoins.TokenMinutes)) return JoinStep.Waiting;
        HostTokenAnswer answer;
        try
        {
            answer = await ask(service, id, cancel);
        }
        catch (HostJoinException e)
        {
            throw new ServiceJoinException($"The console at {console.Address.GetLeftPart(UriPartial.Authority)} gave no join token for the {service.Name}: {e.Message}", e);
        }
        if (answer.Listed) return JoinStep.Joined;
        string text;
        try
        {
            text = JoinRequestFile.From(console.Address.GetLeftPart(UriPartial.Authority), Thumbprints.Format(console.SuiteRoot), answer.Token!, console.AddressOf(service.Service)).Text();
        }
        catch (ArgumentException e)
        {
            throw new ServiceJoinException($"The console at {console.Address.GetLeftPart(UriPartial.Authority)} answered the {service.Name}'s request with a join request the host cannot write: {e.Message}", e);
        }
        if (OperatingSystem.IsWindows()) throw new ServiceJoinException("This host writes join requests on Linux only.");
        HostFolders.WriteOwnedFile(request, Encoding.UTF8.GetBytes(text), uid, gid);
        return JoinStep.Written;
    }
}
