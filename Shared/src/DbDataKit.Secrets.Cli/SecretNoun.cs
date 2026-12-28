using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Operations;

namespace DbDataKit.Secrets.Cli;

/// <summary>
/// The shared <c>secret</c> noun over <see cref="SecretCli"/>. A secret is asked for without echo at a terminal, or read from standard input when piped, so the console is the product's own (<see cref="SystemConsole"/>
/// for a terminal) and not the plain writers of a <see cref="CliContext"/>; no verb prints a value.
/// </summary>
public static class SecretNoun
{
    public static Noun Create(SecretCli cli, Func<CliContext, IConsole> console) => Create(() => cli, console);

    /// <summary>The noun over a <see cref="SecretCli"/> made when a verb runs, so a store whose opening makes its key is opened only by a secret command.</summary>
    public static Noun Create(Func<SecretCli> cli, Func<CliContext, IConsole> console) => Create(cli, console, channel: null);

    /// <summary>
    /// The noun of a service that answers its own <c>secret</c> operations on a channel (<see cref="SecretOperations"/>): <c>set</c>, <c>list</c>, <c>delete</c> and <c>check</c> are calls to
    /// the running <paramref name="channel"/>'s service, and every verb that opens the store's files itself needs <c>--recovery</c>, which is refused while the service answers. With no channel
    /// (a service whose channel is off) every verb opens the files and <c>--recovery</c> is taken and ignored.
    /// Design: docs/host-service.md#a-services-own-commands
    /// </summary>
    /// <param name="cli">The store's commands, made when a verb opens the files.</param>
    /// <param name="console">Where a value is asked or read, and where the output goes.</param>
    /// <param name="channel">The running service, and its name as a sentence says it (<c>runner</c>).</param>
    public static Noun Create(Func<SecretCli> cli, Func<CliContext, IConsole> console, (IOperationChannel Channel, string Service)? channel) => new("secret", "Secret references and protected values",
    [
        Forward(cli, console, channel, "set", "Store one secret; the value is asked for without echo, or read from standard input when piped, never an argument", EffectClass.RepoFilesOnly, "<name>"),
        Forward(cli, console, channel, "list", "Names and when each was written, never values", EffectClass.OfflineOnly, "[<prefix>]"),
        Forward(cli, console, channel, "delete", "Remove one secret", EffectClass.RepoFilesOnly, "<name>"),
        Forward(cli, console, channel, "check", "Whether each reference resolves (every one in the configuration when none is named)", EffectClass.OfflineOnly, "[<reference> ...]"),
        Forward(cli, console, channel, "rotate-key", "Re-encrypt every secret under a new key", EffectClass.RepoFilesOnly, ""),
        Forward(cli, console, channel, "export", "Write every secret to a file under a passphrase", EffectClass.OfflineOnly, "<file> [--prefix <prefix>]"),
        Forward(cli, console, channel, "key-backup", "Write the data keys to a file under a passphrase (plan 22a GP21)", EffectClass.OfflineOnly, "<file>"),
        Forward(cli, console, channel, "key-restore", "Read a key backup into this machine's key ring", EffectClass.RepoFilesOnly, "<file> [--activate]"),
        Forward(cli, console, channel, "rewrap-keys", "Write the data keys again under the key ring's protection as it is now, after the host's master key was rotated", EffectClass.RepoFilesOnly, ""),
        Forward(cli, console, channel, "import", "Read secrets from an export file", EffectClass.RepoFilesOnly, "<file> [--overwrite]"),
        Forward(cli, console, channel, "protect", "An inline, encrypted form of one value for a single field", EffectClass.OfflineOnly, ""),
        Forward(cli, console, channel, "kerberos", "Make the keytab of the Kerberos account the state login signs in as, from its password (asked for, or read from standard input when piped)", EffectClass.RepoFilesOnly, "<name> --account <sAMAccountName> --domain <dns name> [--kdc <host[:port]>]..."),
    ]);

    /// <summary>The switch that opens the store's files directly, for a service that is stopped.</summary>
    public const string RecoveryFlag = "--recovery";

    /// <summary>The verbs a running service answers on its channel; every other verb opens the store's files.</summary>
    public static IReadOnlySet<string> ThroughTheService { get; } = new HashSet<string>(StringComparer.Ordinal) { "set", "list", "delete", "check" };

    private static Verb Forward(Func<SecretCli> cli, Func<CliContext, IConsole> console, (IOperationChannel Channel, string Service)? channel, string name, string summary, EffectClass effect, string usage) =>
        new(name, summary, effect, channel is null ? usage : $"{usage} [{RecoveryFlag}]".TrimStart(), (args, context) => RunAsync(cli, console(context), channel, name, args, context), DataSchemas.None);

    [DbDataKit.Failures.FailureEdge("a secret command, before it exits")]
    private static async Task<int> RunAsync(Func<SecretCli> cli, IConsole console, (IOperationChannel Channel, string Service)? channel, string verb, string[] args, CliContext context)
    {
        var recovery = args.Contains(RecoveryFlag, StringComparer.Ordinal);
        string[] rest = [.. args.Where(a => a != RecoveryFlag)];
        if (channel is not { } running) return await cli().ExecuteAsync([verb, .. rest], console, context.Cancellation).ConfigureAwait(false);
        var (service, named) = running;
        if (!recovery)
        {
            if (!ThroughTheService.Contains(verb))
            {
                console.WriteError($"secret {verb} opens the {named}'s store files itself, so it runs only with {RecoveryFlag} while the {named} is stopped.");
                return CliExit.Usage;
            }
            try { return await CallAsync(service, console, verb, rest, context).ConfigureAwait(false); }
            catch (OperationChannelUnavailableException ex)
            {
                console.WriteError(ex.Message);
                return CliExit.Failure;
            }
        }
        if (await service.AnswersAsync(context.Cancellation).ConfigureAwait(false))
        {
            console.WriteError(ThroughTheService.Contains(verb)
                ? $"The {named} is running, so {RecoveryFlag} would change its store under it: run `secret {verb}` without {RecoveryFlag}, and the running {named} does it."
                : $"The {named} is running, so {RecoveryFlag} would change its store under it: stop the {named}, then run `secret {verb} {RecoveryFlag}`.");
            return CliExit.Failure;
        }
        return await cli().ExecuteAsync([verb, .. rest], console, context.Cancellation).ConfigureAwait(false);
    }

    // one call to the running service; the arguments are read as the store's own commands read them
    private static async Task<int> CallAsync(IOperationChannel service, IConsole console, string verb, string[] args, CliContext context)
    {
        if (args.FirstOrDefault(a => a.StartsWith("--", StringComparison.Ordinal)) is { } flag)
        {
            console.WriteError($"secret {verb} does not take {flag}.");
            return CliExit.Usage;
        }
        JsonObject input;
        switch (verb)
        {
            case "set":
                if (args.Length != 1)
                {
                    console.WriteError("set takes only a name. The value is asked for without echo, or read from stdin when piped; it is never accepted on the command line.");
                    return CliExit.Usage;
                }
                var value = SecretCli.ReadValue(console, SecretCli.PromptFor(["set"])!);
                if (value is null) return CliExit.Failure;
                if (value.Length == 0) { console.WriteError("empty value; nothing stored."); return CliExit.Failure; }
                input = new JsonObject { ["name"] = args[0], ["value"] = value };
                break;
            case "list":
                if (args.Length > 1) { console.WriteError("list takes at most one prefix."); return CliExit.Usage; }
                input = args.Length == 1 ? new JsonObject { ["prefix"] = args[0] } : [];
                break;
            case "delete":
                if (args.Length != 1) { console.WriteError("delete needs one secret name."); return CliExit.Usage; }
                input = new JsonObject { ["name"] = args[0] };
                break;
            default:
                input = args.Length == 0 ? [] : new JsonObject { ["references"] = new JsonArray([.. args.Select(a => (JsonNode)JsonValue.Create(a))]) };
                break;
        }
        var answer = await service.CallAsync($"secret {verb}", input, context.Cancellation).ConfigureAwait(false);
        if (answer.Error is { } error)
        {
            console.WriteError(error.Text);
            return error.Kind == OperationErrorKinds.Input ? CliExit.Usage : CliExit.Failure;
        }
        foreach (var (property, node) in answer.Output!) context.Data[property] = node?.DeepClone();
        switch (verb)
        {
            case "list":
                var listed = answer.Output!["secrets"]?.Deserialize<List<SecretListed>>(OperationJson.Options) ?? [];
                foreach (var line in listed.Select(SecretCli.ListLine)) console.WriteLine(line);
                if (listed.Count == 0) console.WriteError("no secrets found.");
                return CliExit.Ok;
            case "check":
                return SecretCli.WriteChecked(answer.Output!["references"]?.Deserialize<List<SecretChecked>>(OperationJson.Options) ?? [], console);
            default:
                console.WriteLine(answer.Text ?? answer.Output!.ToJsonString());
                return CliExit.Ok;
        }
    }

    /// <summary>
    /// A console whose output goes to the context (so the JSON form captures it) and whose input, hidden prompt and redirection come from <paramref name="input"/> (normally a <see cref="SystemConsole"/>):
    /// the product gives this as the noun's console.
    /// </summary>
    public static IConsole Captured(CliContext context, IConsole input) => new CapturedConsole(context, input);

    private sealed class CapturedConsole(CliContext context, IConsole input) : IConsole
    {
        public void WriteLine(string text) => context.Out.WriteLine(text);

        public void WriteError(string text) => context.Error.WriteLine(text);

        public bool IsInputRedirected => input.IsInputRedirected;

        public string ReadStdin() => input.ReadStdin();

        public string? ReadSecret(string prompt) => input.ReadSecret(prompt);
    }
}

/// <summary>
/// The console a command's <see cref="CliContext"/> gives: a value is read from the context's standard input when that is redirected or is not the process's own (a test's, a host's pipe), and asked
/// without echo on the terminal otherwise. Output goes to the process's streams; <see cref="SecretNoun.Captured"/> sends it to the context.
/// </summary>
public sealed class InputConsole(TextReader input) : IConsole
{
    private bool OwnTerminal => ReferenceEquals(input, Console.In) && !Console.IsInputRedirected;

    public void WriteLine(string text) => Console.Out.WriteLine(text);

    public void WriteError(string text) => Console.Error.WriteLine(text);

    public bool IsInputRedirected => !OwnTerminal;

    public string ReadStdin() => input.ReadToEnd();

    public string? ReadSecret(string prompt) => OwnTerminal ? HiddenInput.Read(prompt) : null;
}
