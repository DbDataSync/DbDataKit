using DbDataKit.Cli;

namespace DbDataKit.Web.Trust;

/// <summary>Where a server keeps what pairing needs; the product says, the verbs do the rest.</summary>
/// <param name="ServerYaml">The server's <c>server.yaml</c>.</param>
/// <param name="CodesFile">Where the pairing codes wait; <c>pairing-codes.json</c> beside <paramref name="ServerYaml"/> unless a server keeps its settings in a folder under version control and its codes elsewhere.</param>
/// <param name="Group">The group's state, for a server whose instances share one (plan 20 O04): its paired clients and pairing codes are kept there, so a pairing made through any instance holds for all of them; null keeps
/// them in the files.</param>
public sealed record PairingFiles(string ServerYaml, string? CodesFile = null, DbDataKit.State.StateDatabase? Group = null)
{
    public IPairedClientStore Clients() => Group is { } state ? new StatePairedClients(state, new PairedClientsFile(ServerYaml)) : new PairedClientsFile(ServerYaml);

    public IPairingCodeStore Codes() => Group is { } state ? new StatePairingCodes(state) : new PairingCodes(CodesFile ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ServerYaml))!, "pairing-codes.json"));

    /// <summary>
    /// The instance id the server has made, without making one: the group's when it keeps one, else its <c>server.yaml</c>'s; null before the
    /// server's first start.
    /// </summary>
    public string? KnownInstanceId() =>
        (Group is { } state ? new GroupSettings(state).Get(GroupIdentity.InstanceIdSetting) : null) ?? ServerIdentity.Read(ServerYaml);

    /// <summary>The server's instance id: its <c>server.yaml</c>'s, or the group's (<see cref="GroupIdentity.InstanceId(DbDataKit.State.StateDatabase, string, string, string)"/>).</summary>
    public string InstanceId(string prefix, string pairingCommand) =>
        Group is { } state ? GroupIdentity.InstanceId(state, ServerYaml, prefix, pairingCommand) : ServerIdentity.InstanceId(ServerYaml, prefix, pairingCommand);
}

/// <summary>
/// The <c>server pair</c>, <c>server clients</c>, <c>server unpair</c> and <c>server id</c> verbs (plan 13, W12), the same in every product: a product adds them to its <c>server</c> noun with
/// <see cref="Noun.With"/> and says where its <c>server.yaml</c> is. Running them needs the rights to write that file, which is the proof that the person owns the server.
/// </summary>
public static class PairingVerbs
{
    public static Verb[] Create(Func<string[], PairingFiles> files) =>
    [
        new Verb("pair", "Make a single-use code that pairs a console, another server or a command line with this server", EffectClass.RepoFilesOnly,
            "[--max-role <role>[,<role>...]] [--name <label>] [--minutes <n>] [--repo <path>]",
            (args, context) => Task.FromResult(Pair(args, context, files)),
            DataSchemas.Object([("code", DataSchemas.String), ("expires", DataSchemas.String), ("max_role", DataSchemas.StringList)], "code", "expires", "max_role")),
        new Verb("clients", "The paired clients: kind, name, id, key fingerprint, ceiling, when paired", EffectClass.OfflineOnly, "[--repo <path>]",
            (args, context) => Task.FromResult(Clients(args, context, files)),
            DataSchemas.Object([("clients", DataSchemas.ListOf(DataSchemas.Object(
                [("kind", DataSchemas.String), ("name", DataSchemas.String), ("id", DataSchemas.String), ("fingerprint", DataSchemas.String), ("ceiling", DataSchemas.StringList), ("paired", DataSchemas.String)],
                "kind", "name", "id", "fingerprint", "ceiling")))], "clients")),
        new Verb("unpair", "Remove a pairing, effective on the client's next call", EffectClass.RepoFilesOnly, "<client> [--repo <path>]",
            (args, context) => Task.FromResult(Unpair(args, context, files)),
            DataSchemas.Object([("unpaired", DataSchemas.String)], "unpaired")),
        new Verb("id", "The instance id this server is paired and joined by, which a console lists it under", EffectClass.OfflineOnly, "[--repo <path>]",
            (args, context) => Task.FromResult(Id(args, context, files)),
            DataSchemas.Object([("id", DataSchemas.String)], "id")),
    ];

    private static readonly IReadOnlySet<string> NoFlags = new HashSet<string>();

    private static int Pair(string[] args, CliContext context, Func<string[], PairingFiles> files)
    {
        var parsed = CliArgs.Parse(args, NoFlags, new HashSet<string> { "max-role", "name", "minutes", "repo" });
        if (Bad(parsed, context) is { } bad) return bad;
        var ceiling = ServerRole.Admin;
        if (parsed.Get("max-role") is { } roles && (!ServerRoles.TryParse(roles.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), out ceiling) || ceiling == ServerRole.None))
        {
            context.Error.WriteLine($"'{roles}' is not a list of roles (viewer, operator, author, approver, admin, publisher).");
            return CliExit.Usage;
        }
        var lifetime = PairingCodes.DefaultLifetime;
        if (parsed.Get("minutes") is { } minutes)
        {
            if (!int.TryParse(minutes, out var m) || m is < 1 or > 1440) { context.Error.WriteLine("--minutes is a whole number from 1 to 1440."); return CliExit.Usage; }
            lifetime = TimeSpan.FromMinutes(m);
        }
        var code = files(args).Codes().Create(ServerRoles.Close(ceiling), parsed.Get("name"), lifetime);
        var names = ServerRoles.Names(ServerRoles.Close(ceiling));
        context.Out.WriteLine($"Pairing code: {code.Code}");
        context.Out.WriteLine($"It works once, until {code.ExpiresAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC, and lets the client grant at most: {string.Join(", ", names)}.");
        context.Data["code"] = code.Code;
        context.Data["expires"] = code.ExpiresAt.UtcDateTime.ToString("O");
        context.Data["max_role"] = names;
        return CliExit.Ok;
    }

    private static int Clients(string[] args, CliContext context, Func<string[], PairingFiles> files)
    {
        var parsed = CliArgs.Parse(args, NoFlags, new HashSet<string> { "repo" });
        if (Bad(parsed, context) is { } bad) return bad;
        var file = files(args).Clients();
        var all = file.All();
        foreach (var problem in file.Problems) context.Error.WriteLine(problem);
        if (all.Count == 0) context.Out.WriteLine("No client is paired. Make a code with 'server pair'.");
        foreach (var c in all)
            context.Out.WriteLine($"{c.Kind.ToString().ToLowerInvariant(),-8} {c.Name}  id {c.Id}  key {Fingerprints.Of(c.PublicKey)}  may grant {string.Join(",", ServerRoles.Names(c.Ceiling))}  paired {c.PairedAt?.UtcDateTime:yyyy-MM-dd}");
        context.Data["clients"] = all.Select(c => new Dictionary<string, object?>
        {
            ["kind"] = c.Kind.ToString().ToLowerInvariant(), ["name"] = c.Name, ["id"] = c.Id, ["fingerprint"] = Fingerprints.Of(c.PublicKey),
            ["ceiling"] = ServerRoles.Names(c.Ceiling), ["paired"] = c.PairedAt?.UtcDateTime.ToString("O"),
        }).ToList();
        return CliExit.Ok;
    }

    private static int Unpair(string[] args, CliContext context, Func<string[], PairingFiles> files)
    {
        var parsed = CliArgs.Parse(args, NoFlags, new HashSet<string> { "repo" });
        if (Bad(parsed, context) is { } bad) return bad;
        if (parsed.Words.Count != 1) { context.Error.WriteLine("Usage: unpair <client id or name>"); return CliExit.Usage; }
        var file = files(args).Clients();
        var wanted = parsed.Words[0];
        var matches = file.All().Where(c => c.Id == wanted).ToList();
        if (matches.Count == 0) matches = file.All().Where(c => string.Equals(c.Name, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0) { context.Error.WriteLine($"No paired client is called '{wanted}'. 'server clients' lists them."); return CliExit.Failure; }
        if (matches.Count > 1) { context.Error.WriteLine($"{matches.Count} clients are called '{wanted}'; name one by id: {string.Join(", ", matches.Select(c => c.Id))}."); return CliExit.Failure; }
        file.Remove(matches[0].Id);
        context.Out.WriteLine($"Unpaired {matches[0].Name} ({matches[0].Id}). Its next call is refused.");
        context.Data["unpaired"] = matches[0].Id;
        return CliExit.Ok;
    }

    private static int Id(string[] args, CliContext context, Func<string[], PairingFiles> files)
    {
        var parsed = CliArgs.Parse(args, NoFlags, new HashSet<string> { "repo" });
        if (Bad(parsed, context) is { } bad) return bad;
        if (parsed.Words.Count != 0) { context.Error.WriteLine("Usage: id [--repo <path>]"); return CliExit.Usage; }
        if (files(args).KnownInstanceId() is not { } id)
        {
            context.Error.WriteLine("This server has no instance id yet; it makes one at its first start.");
            return CliExit.Failure;
        }
        context.Out.WriteLine(id);
        context.Data["id"] = id;
        return CliExit.Ok;
    }

    private static int? Bad(CliArgs parsed, CliContext context)
    {
        if (parsed.Unknown.Count == 0) return null;
        context.Error.WriteLine("Unknown or incomplete option: " + string.Join(", ", parsed.Unknown));
        return CliExit.Usage;
    }
}
