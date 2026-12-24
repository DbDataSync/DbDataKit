using DbDataKit.Cli;
using DbDataKit.Secrets.Store;

namespace DbDataKit.Secrets.Cli;

/// <summary>Console abstraction so the command set is testable and independent of any CLI framework.</summary>
public interface IConsole
{
    void WriteLine(string text);
    void WriteError(string text);
    /// <summary>True when stdin is piped or redirected, so the value is read from it, not asked for.</summary>
    bool IsInputRedirected { get; }
    /// <summary>Reads all of stdin.</summary>
    string ReadStdin();
    /// <summary>Prompts with echo disabled; null when no interactive terminal is available.</summary>
    string? ReadSecret(string prompt);
}

/// <summary>The process's own console: a prompt reads the terminal without echo (<see cref="HiddenInput"/>).</summary>
public sealed class SystemConsole : IConsole
{
    public void WriteLine(string text) => Console.Out.WriteLine(text);
    public void WriteError(string text) => Console.Error.WriteLine(text);
    public bool IsInputRedirected => Console.IsInputRedirected;
    public string ReadStdin() => Console.In.ReadToEnd();

    public string? ReadSecret(string prompt) => HiddenInput.Read(prompt);
}

/// <summary>One secret as <c>secret list</c> gives it: the name, and with the store's inventory when it was written and the key it is under. Never its value.</summary>
public sealed record SecretListed(string Name, DateTimeOffset? Written, string? Key);

/// <summary>One reference as <c>secret check</c> gives it: as the audit writes it, and whether it resolves.</summary>
public sealed record SecretChecked(string Reference, bool Found);

/// <summary>What a <c>secret</c> command asks for before it runs: the prompt, and whether the value is asked twice because it is being chosen.</summary>
public sealed record SecretPrompt(string Prompt, bool Confirm, string Noun);

/// <summary>
/// The shared <c>secret</c> commands. A plain class: a product mounts it under its <c>secret</c> noun by passing the arguments after <c>secret</c> to <see cref="Execute"/>. Exit codes: 0 ok, 1 failed
/// or something did not resolve, 2 usage error. <b>No command prints a secret's value, and none accepts one on the command line</b>: at a terminal a value or a passphrase is asked for without
/// echo, and when standard input is piped it is read from there.
/// Design: docs/install-hardening.md#passwords-and-secrets-on-the-command-line
/// </summary>
/// <param name="resolver">Resolves references for <c>check</c>.</param>
/// <param name="store">Writes and deletes secrets.</param>
/// <param name="admin">Inventory, rotation, export and import; without it <c>list</c> shows names only and those verbs say they are not available.</param>
/// <param name="references">The references the product's configuration holds, for <c>check</c> without arguments.</param>
/// <param name="protect">Makes the inline form of a value for a single field (<c>dpapi:</c> on Windows); without it <c>protect</c> says it is not available on this platform.</param>
public sealed class SecretCli(
    ISecretResolver resolver,
    ISecretStore store,
    ISecretAdmin? admin = null,
    Func<IEnumerable<SecretRef>>? references = null,
    Func<SecretValue, string>? protect = null)
{
    public const string Usage =
        "usage: secret <command>\n" +
        "  set <name>                      store a secret; the value is asked for without echo (twice), or read from stdin when piped\n" +
        "  list [prefix]                   list secret names with when each was written (never values)\n" +
        "  delete <name>                   delete a secret\n" +
        "  check [ref...]                  resolve each reference (those given, or every one in the configuration) and say which do not\n" +
        "  rotate-key                      a new data key; every value is encrypted again under it and the old key is deleted\n" +
        "  export <file> [--prefix p]   write the secrets, encrypted under a passphrase, to move a server\n" +
        "  key-backup <file>   write the data keys, encrypted under a passphrase (keep the file out of git and the passphrase apart from it)\n" +
        "  key-restore <file> [--activate]   read a key backup into this machine's key ring (re-keys a key another machine protected)\n" +
        "  rewrap-keys                     write the data keys again under the key ring's protection as it is now (the host runs it after `dbdatakit key rotate`)\n" +
        "  import <file> [--overwrite]  read an export made by `export`\n" +
        "  protect                         an inline, encrypted form of one value for a single field (Windows: dpapi:)\n" +
        "  kerberos <name> --account <sAMAccountName> --domain <dns name> [--kdc <host[:port]>]...\n" +
        "                                  make the keytab of the Kerberos account the state login names (Kerberos Account=<name>) from its password (asked, or read from stdin when piped)\n" +
        "names look like dbdatakit:<service>:<kind>:<name>[:<part>]; refs like secret:<name>, env:X, file:/p. There is no command that prints a value.\n" +
        "a passphrase (export, import, key-backup, key-restore) is asked for at a terminal, or is the first line of stdin when piped.";

    /// <summary>The switches that read a value from standard input before it was read whenever input is piped; each is refused, naming why.</summary>
    private static readonly string[] Retired = ["--stdin", "--passphrase-stdin"];

    public int Execute(string[] args, IConsole console, CancellationToken ct = default) =>
        ExecuteAsync(args, console, ct).GetAwaiter().GetResult();

    public async Task<int> ExecuteAsync(string[] args, IConsole console, CancellationToken ct = default)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help") { console.WriteLine(Usage); return args.Length == 0 ? 2 : 0; }
        var rest = args.Skip(1).ToArray();
        var flags = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var positional = new List<string>();
        for (var i = 0; i < rest.Length; i++)
        {
            if (!rest[i].StartsWith("--", StringComparison.Ordinal)) { positional.Add(rest[i]); continue; }
            // --prefix takes the next argument; the others are switches
            flags[rest[i]] = rest[i].Equals("--prefix", StringComparison.OrdinalIgnoreCase) && i + 1 < rest.Length ? rest[++i] : null;
        }
        if (rest.FirstOrDefault(a => Retired.Contains(a, StringComparer.OrdinalIgnoreCase)) is { } retired)
            return Usage_(console, $"secret {args[0]} does not take {retired}: the value is asked for without echo at a terminal, and read from standard input when it is piped in.");
        try
        {
            return args[0].ToLowerInvariant() switch
            {
                "set" => await SetAsync(positional, console, ct).ConfigureAwait(false),
                "list" => await ListAsync(positional, console, ct).ConfigureAwait(false),
                "delete" or "rm" or "remove" => await DeleteAsync(positional, console, ct).ConfigureAwait(false),
                "check" or "test" => await CheckAsync(positional, console, ct).ConfigureAwait(false),
                "rotate-key" => await RotateAsync(positional, console, ct).ConfigureAwait(false),
                "export" => await ExportAsync(positional, flags, console, ct).ConfigureAwait(false),
                "import" => await ImportAsync(positional, flags, console, ct).ConfigureAwait(false),
                "key-backup" => KeyBackup(positional, console),
                "key-restore" => await KeyRestoreAsync(positional, flags, console, ct).ConfigureAwait(false),
                "rewrap-keys" => RewrapKeys(positional, console),
                "protect" => Protect(positional, console),
                "kerberos" => await KerberosAsync(rest, console, ct).ConfigureAwait(false),
                _ => Usage_(console, $"unknown command '{args[0]}'"),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            console.WriteError($"error: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static int Usage_(IConsole console, string message)
    {
        console.WriteError(message);
        console.WriteError(Usage);
        return 2;
    }

    /// <summary>
    /// What the <c>secret</c> command <paramref name="args"/> (the words after <c>secret</c>) asks for before it runs, or null when it asks for nothing.
    /// A caller that runs the command where no terminal is, such as the host service passing a <c>secret</c> command to the console's container,
    /// asks with this prompt itself and pipes the answer in.
    /// </summary>
    public static SecretPrompt? PromptFor(IReadOnlyList<string> args)
    {
        if (args.Count == 0) return null;
        switch (args[0].ToLowerInvariant())
        {
            case "set": return new("Secret value: ", true, "value");
            case "protect": return new("Value to protect: ", true, "value");
            case "export" or "key-backup": return new("Passphrase: ", true, "passphrase");
            case "import" or "key-restore": return new("Passphrase: ", false, "passphrase");
            case "kerberos":
                string? account = null, domain = null;
                for (var i = 1; i + 1 < args.Count; i++)
                {
                    if (args[i].Equals("--account", StringComparison.OrdinalIgnoreCase)) account = args[++i];
                    else if (args[i].Equals("--domain", StringComparison.OrdinalIgnoreCase)) domain = args[++i];
                }
                return new($"Password of {account}@{domain?.ToUpperInvariant()}: ", false, "password");
            default: return null;
        }
    }

    /// <summary>
    /// Asks <paramref name="prompt"/> on <paramref name="console"/>'s terminal, twice when it confirms; null, with the reason written, when there is no
    /// terminal or the two answers differ.
    /// </summary>
    public static string? Ask(IConsole console, SecretPrompt prompt)
    {
        var text = console.ReadSecret(prompt.Prompt);
        if (text is null) { console.WriteError($"no terminal to ask for the {prompt.Noun} on; pipe it in instead."); return null; }
        if (prompt.Confirm && console.ReadSecret($"Confirm {prompt.Noun}: ") != text) { console.WriteError($"the {prompt.Noun}s do not match; nothing done."); return null; }
        return text;
    }

    /// <summary>The value: all of stdin without its last line break when input is piped, otherwise asked for without echo.</summary>
    internal static string? ReadValue(IConsole console, SecretPrompt prompt)
    {
        if (!console.IsInputRedirected) return Ask(console, prompt);
        var text = console.ReadStdin();
        if (text.EndsWith("\r\n", StringComparison.Ordinal)) text = text[..^2];
        else if (text.EndsWith('\n')) text = text[..^1];
        return text;
    }

    /// <summary>The passphrase of an export, an import or a key backup: the first line of stdin when input is piped, otherwise asked for without echo (twice when it is being chosen).</summary>
    private static SecretValue? ReadPassphrase(IConsole console, bool confirm)
    {
        var text = console.IsInputRedirected
            ? console.ReadStdin().Split('\n')[0].TrimEnd('\r')
            : Ask(console, new SecretPrompt("Passphrase: ", confirm, "passphrase"));
        return text is null ? null : SecretValue.From(text);
    }

    private async Task<int> SetAsync(List<string> positional, IConsole console, CancellationToken ct)
    {
        if (positional.Count > 1)
            return Usage_(console, "set takes only a name. The value is asked for without echo, or read from stdin when piped; it is never accepted on the command line.");
        if (positional.Count == 0 || !SecretName.TryParse(positional[0], out _))
            return Usage_(console, "set needs a secret name like dbdatakit:<service>:<kind>:<name>[:<part>].");

        var text = ReadValue(console, PromptFor(["set"])!);
        if (text is null) return 1;
        if (text.Length == 0) { console.WriteError("empty value; nothing stored."); return 1; }

        console.WriteLine($"stored {await StoreAsync(positional[0], text, ct).ConfigureAwait(false)}");
        return 0;
    }

    /// <summary>Stores <paramref name="value"/> under the name <paramref name="nameText"/>; the one way <c>secret set</c> stores, from the command line or as an operation.</summary>
    /// <exception cref="ArgumentException">The name is not a secret name, or the value is empty.</exception>
    internal async Task<SecretName> StoreAsync(string nameText, string value, CancellationToken ct)
    {
        if (!SecretName.TryParse(nameText, out var name)) throw new ArgumentException($"'{nameText}' is not a secret name like dbdatakit:<service>:<kind>:<name>[:<part>].");
        if (value.Length == 0) throw new ArgumentException("The value is empty; nothing stored.");
        using var secret = SecretValue.From(value);
        await store.SetAsync(name, secret, ct).ConfigureAwait(false);
        return name;
    }

    /// <summary>
    /// Makes the keytab of an account the service keeps in its own store for itself, the one its state login names (<c>Kerberos Account=&lt;name&gt;</c>):
    /// the password signs in to the domain once, then only the keys are kept. It runs on the service's machine because the state login is read before
    /// the state, where the Kerberos accounts card keeps the others.
    /// Design: docs/kerberos.md#the-state-login
    /// </summary>
    private async Task<int> KerberosAsync(string[] rest, IConsole console, CancellationToken ct)
    {
        string? name = null, account = null, domain = null;
        var kdcs = new List<string>();
        for (var i = 0; i < rest.Length; i++)
        {
            string Next() => i + 1 < rest.Length ? rest[++i] : throw new ArgumentException($"{rest[i]} needs a value.");
            switch (rest[i].ToLowerInvariant())
            {
                case "--account": account = Next(); break;
                case "--domain": domain = Next(); break;
                case "--kdc": kdcs.Add(Next()); break;
                default:
                    if (rest[i].StartsWith("--", StringComparison.Ordinal) || name is not null) return Usage_(console, $"kerberos does not take '{rest[i]}'.");
                    name = rest[i];
                    break;
            }
        }
        if (name is null || account is null || domain is null) return Usage_(console, "kerberos needs a name, --account and --domain.");
        var password = ReadValue(console, PromptFor(["kerberos", "--account", account, "--domain", domain])!);
        if (password is null) return 1;
        if (password.Length == 0) { console.WriteError("empty password; nothing made."); return 1; }
        var accounts = DbDataKit.Kerberos.KerberosAccounts.Own(store, resolver);
        var made = await accounts.SetAsync(new DbDataKit.Kerberos.KerberosAccountRequest(name, account, domain, kdcs, []), password,
            DbDataKit.Kerberos.KerberosActor.System("secret kerberos"), _ => { }, ct).ConfigureAwait(false);
        console.WriteLine($"made the keytab of {made.Principal} (key version {made.KeyVersion}) as {accounts.KeytabSecret(made.Name)}; the state login names it with 'Kerberos Account={made.Name}'");
        return 0;
    }

    private async Task<int> ListAsync(List<string> positional, IConsole console, CancellationToken ct)
    {
        if (positional.Count > 1) return Usage_(console, "list takes at most one prefix.");
        var listed = await ListedAsync(positional.Count == 1 ? positional[0] : null, ct).ConfigureAwait(false);
        foreach (var line in listed.Select(ListLine)) console.WriteLine(line);
        if (listed.Count == 0) console.WriteError("no secrets found.");
        return 0;
    }

    /// <summary>The line <c>secret list</c> prints for one secret: its name, and with the store's inventory when it was written and under which key.</summary>
    public static string ListLine(SecretListed secret) => secret.Key is null ? secret.Name
        : $"{secret.Name}  written {(secret.Written is not { } written ? "(unknown)" : written.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", System.Globalization.CultureInfo.InvariantCulture))}  key {secret.Key}";

    /// <summary>The secrets under <paramref name="prefix"/> (<c>dbdatakit:</c> when null), never a value.</summary>
    internal async Task<IReadOnlyList<SecretListed>> ListedAsync(string? prefix, CancellationToken ct)
    {
        var listed = new List<SecretListed>();
        if (admin is not null)
        {
            foreach (var info in await admin.ListInfoAsync(prefix ?? "dbdatakit:", ct).ConfigureAwait(false))
                listed.Add(new SecretListed(info.Name.ToString(), info.Updated == default ? null : info.Updated, info.KeyId));
        }
        else
        {
            await foreach (var n in store.ListAsync(prefix ?? "dbdatakit:", ct).ConfigureAwait(false)) listed.Add(new SecretListed(n.ToString(), null, null));
        }
        return listed;
    }

    private async Task<int> DeleteAsync(List<string> positional, IConsole console, CancellationToken ct)
    {
        if (positional.Count != 1 || !SecretName.TryParse(positional[0], out _)) return Usage_(console, "delete needs one secret name.");
        console.WriteLine($"deleted {await RemoveAsync(positional[0], ct).ConfigureAwait(false)}");
        return 0;
    }

    /// <summary>Deletes the secret <paramref name="nameText"/>.</summary>
    /// <exception cref="ArgumentException">The name is not a secret name.</exception>
    internal async Task<SecretName> RemoveAsync(string nameText, CancellationToken ct)
    {
        if (!SecretName.TryParse(nameText, out var name)) throw new ArgumentException($"'{nameText}' is not a secret name.");
        await store.DeleteAsync(name, ct).ConfigureAwait(false);
        return name;
    }

    private async Task<int> CheckAsync(List<string> positional, IConsole console, CancellationToken ct)
    {
        if (CheckProblem(positional) is { } problem) return Usage_(console, problem);
        return WriteChecked(await CheckedAsync(positional, ct).ConfigureAwait(false), console);
    }

    /// <summary>Why <c>secret check</c> cannot check <paramref name="given"/>, or null when it can.</summary>
    private string? CheckProblem(IReadOnlyList<string> given)
    {
        foreach (var text in given)
            if (!TryRef(text, out _)) return $"'{text}' is not a secret name or reference.";
        return given.Count == 0 && references is null ? "check needs references to resolve; this product gives none from its configuration." : null;
    }

    /// <summary>Prints what <c>secret check</c> found, one line a reference, and returns its exit code: 1 when any does not resolve.</summary>
    public static int WriteChecked(IReadOnlyList<SecretChecked> checkedRefs, IConsole console)
    {
        foreach (var r in checkedRefs)
        {
            if (r.Found) console.WriteLine($"ok: {r.Reference}");
            else console.WriteError($"not found: {r.Reference}");
        }
        var missing = checkedRefs.Count(r => !r.Found);
        if (checkedRefs.Count == 0) console.WriteLine("no secret references in the configuration.");
        else if (missing > 0) console.WriteError($"{missing} of {checkedRefs.Count} reference(s) do not resolve.");
        return missing == 0 ? 0 : 1;
    }

    /// <summary>Whether each reference given resolves, or every one in the configuration when none is given; never a value.</summary>
    /// <exception cref="ArgumentException">A text is not a secret name or reference, or none is given and the product gives none from its configuration.</exception>
    internal async Task<IReadOnlyList<SecretChecked>> CheckedAsync(IReadOnlyList<string> given, CancellationToken ct)
    {
        if (CheckProblem(given) is { } problem) throw new ArgumentException(problem);
        var refs = new List<SecretRef>();
        foreach (var text in given)
            if (TryRef(text, out var r)) refs.Add(r);
        if (given.Count == 0) refs.AddRange(references!());
        var found = new List<SecretChecked>();
        foreach (var r in refs.DistinctBy(x => x.ToString()))
        {
            try
            {
                using var _ = await resolver.ResolveAsync(r, ct).ConfigureAwait(false);
                found.Add(new SecretChecked(r.ToAuditString(), true));
            }
            catch (SecretNotFoundException)
            {
                found.Add(new SecretChecked(r.ToAuditString(), false));
            }
        }
        return found;
    }

    private async Task<int> RotateAsync(List<string> positional, IConsole console, CancellationToken ct)
    {
        if (positional.Count != 0) return Usage_(console, "rotate-key takes no arguments.");
        if (admin is null) { console.WriteError("rotate-key is not available here."); return 1; }
        var result = await admin.RotateKeyAsync(ct: ct).ConfigureAwait(false);
        console.WriteLine($"rotated: {result.Reencrypted} value(s) now under key {result.NewKeyId}; {result.RemovedKeyIds.Count} old key(s) deleted{(result.Resumed ? " (an interrupted rotation was finished)" : "")}");
        return 0;
    }

    private async Task<int> ExportAsync(List<string> positional, IDictionary<string, string?> flags, IConsole console, CancellationToken ct)
    {
        if (positional.Count != 1) return Usage_(console, "export needs one file to write.");
        if (admin is null) { console.WriteError("export is not available here."); return 1; }
        using var passphrase = ReadPassphrase(console, confirm: true);
        if (passphrase is null) return 1;
        var count = await admin.ExportAsync(positional[0], passphrase, flags.TryGetValue("--prefix", out var prefix) ? prefix ?? "" : "", ct).ConfigureAwait(false);
        console.WriteLine($"exported {count} secret(s) to {positional[0]}; keep the passphrase apart from the file");
        return 0;
    }

    private async Task<int> ImportAsync(List<string> positional, IDictionary<string, string?> flags, IConsole console, CancellationToken ct)
    {
        if (positional.Count != 1) return Usage_(console, "import needs one export file.");
        if (admin is null) { console.WriteError("import is not available here."); return 1; }
        using var passphrase = ReadPassphrase(console, confirm: false);
        if (passphrase is null) return 1;
        var result = await admin.ImportAsync(positional[0], passphrase, flags.ContainsKey("--overwrite"), ct).ConfigureAwait(false);
        console.WriteLine($"imported {result.Imported}, overwritten {result.Overwritten}, kept {result.Skipped} that were already there");
        return 0;
    }

    private int KeyBackup(List<string> positional, IConsole console)
    {
        if (positional.Count != 1) return Usage_(console, "key-backup needs one file to write.");
        if (admin is null) { console.WriteError("key-backup is not available here."); return 1; }
        using var passphrase = ReadPassphrase(console, confirm: true);
        if (passphrase is null) return 1;
        var count = admin.BackupKeys(positional[0], passphrase);
        console.WriteLine($"backed up {count} key(s) to {positional[0]}; never put the file in git, and keep the passphrase apart from it");
        return 0;
    }

    private async Task<int> KeyRestoreAsync(List<string> positional, IDictionary<string, string?> flags, IConsole console, CancellationToken ct)
    {
        if (positional.Count != 1) return Usage_(console, "key-restore needs one key backup file.");
        if (admin is null) { console.WriteError("key-restore is not available here."); return 1; }
        using var passphrase = ReadPassphrase(console, confirm: false);
        if (passphrase is null) return 1;
        var result = await admin.RestoreKeysAsync(positional[0], passphrase, flags.ContainsKey("--activate"), ct).ConfigureAwait(false);
        console.WriteLine($"restored {result.Restored.Count} key(s), kept {result.Kept.Count} the ring already had; the active key is {result.ActiveKeyId}");
        return 0;
    }

    private int RewrapKeys(List<string> positional, IConsole console)
    {
        if (positional.Count != 0) return Usage_(console, "rewrap-keys takes no arguments.");
        if (admin is null) { console.WriteError("rewrap-keys is not available here."); return 1; }
        var count = admin.RewrapKeys();
        console.WriteLine($"wrote {count} key(s) again under the key ring's protection");
        return 0;
    }

    private int Protect(List<string> positional, IConsole console)
    {
        if (positional.Count != 0) return Usage_(console, "protect takes no arguments. The value is asked for without echo, or read from stdin when piped.");
        if (protect is null) { console.WriteError("protect is not available on this platform (it makes a DPAPI value on Windows)."); return 1; }
        var text = ReadValue(console, PromptFor(["protect"])!);
        if (text is null) return 1;
        if (text.Length == 0) { console.WriteError("empty value; nothing done."); return 1; }
        using var value = SecretValue.From(text);
        console.WriteLine(protect(value));
        return 0;
    }

    private static bool TryRef(string text, out SecretRef r)
    {
        if (SecretRef.TryParse(text, out var parsed)) { r = parsed; return true; }
        if (SecretName.TryParse(text, out var n)) { r = n.ToRef(); return true; }
        r = null!;
        return false;
    }
}
