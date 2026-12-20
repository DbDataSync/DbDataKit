using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using DbDataKit.Secrets;

namespace DbDataKit.Kerberos;

/// <summary>The environment variables MIT Kerberos reads, and the two the suite adds for a process its runner gave a ticket cache.</summary>
public static class KerberosVariables
{
    public const string Config = "KRB5_CONFIG";
    public const string Cache = "KRB5CCNAME";
    public const string Keytab = "KRB5_KTNAME";
    public const string ClientKeytab = "KRB5_CLIENT_KTNAME";

    /// <summary>The name of the Kerberos account whose ticket cache the process was given (a task process of a Runner).</summary>
    public const string Account = "DBDATAKIT_KERBEROS_ACCOUNT";

    /// <summary>That account's principal (<c>svc-etl@CORP.EXAMPLE.COM</c>).</summary>
    public const string Principal = "DBDATAKIT_KERBEROS_PRINCIPAL";
}

/// <summary>Gets an account's ticket from its keytab into a ticket cache: MIT's kinit (<see cref="Kinit.RunAsync"/>) unless a test gives another.</summary>
/// <param name="keytabPath">The keytab file.</param>
/// <param name="configPath">The krb5.conf for the account's realm.</param>
/// <param name="principal">The account's principal.</param>
/// <param name="cachePath">The ticket cache file to write.</param>
/// <param name="ct">Stops the sign-in.</param>
public delegate Task KerberosSignInStep(string keytabPath, string configPath, string principal, string cachePath, CancellationToken ct);

/// <summary>MIT's <c>kinit</c>, which signs in with a keytab and writes the ticket to a cache. A failure is a <see cref="KerberosException"/> with kinit's own words.</summary>
public static class Kinit
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public static async Task RunAsync(string keytabPath, string configPath, string principal, string cachePath, CancellationToken ct)
    {
        var start = new ProcessStartInfo("kinit") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false };
        foreach (var argument in new[] { "-k", "-t", keytabPath, "-c", "FILE:" + cachePath, principal }) start.ArgumentList.Add(argument);
        start.Environment[KerberosVariables.Config] = configPath;
        foreach (var variable in new[] { KerberosVariables.Cache, KerberosVariables.Keytab, KerberosVariables.ClientKeytab }) start.Environment.Remove(variable);
        Process process;
        try { process = Process.Start(start) ?? throw new InvalidOperationException("kinit did not start."); }
        catch (Win32Exception ex)
        {
            throw new KerberosException("MIT Kerberos's kinit is not installed on this machine (Debian and Ubuntu: krb5-user; Red Hat: krb5-workstation); a Kerberos account signs in with it.", inner: ex);
        }

        using (process)
        {
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var error = process.StandardError.ReadToEndAsync(ct);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Timeout);
            try { await process.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                process.Kill(entireProcessTree: true);
                throw new KerberosException($"kinit did not sign {principal} in within {Timeout.TotalSeconds:0} seconds: check that this machine reaches the domain's KDCs on port 88 (TCP).", inner: ex);
            }
            if (process.ExitCode != 0)
            {
                var words = ((await error) + " " + (await output)).Trim();
                throw new KerberosException($"kinit could not sign {principal} in with the account's keytab: {(words.Length > 0 ? words : $"it exited with {process.ExitCode}")}");
            }
        }
    }
}

/// <summary>Who a process signs in to the domain as: the suite's name of the account, its principal and its sAMAccountName, and what made the process sign in.</summary>
public sealed record KerberosIdentity(string Name, string Principal, string Account, string UsedBy);

/// <summary>A process was asked to sign in as a second Kerberos account. The message names both accounts and what asked for each.</summary>
public sealed class KerberosAccountConflictException(string message) : InvalidOperationException(message);

/// <summary>
/// The one Kerberos account a process signs in to the domain as. MIT's Kerberos library reads its ticket cache, keytab and krb5.conf from the
/// process's environment, so every SQL Server, PostgreSQL and HTTP sign-in of a process uses the same account: the first connection (or the state
/// login) that names an account makes the process sign in as it, and one that names another account is refused, naming both. Two names for the same
/// principal are the same account.
/// <para>
/// A service signs in from its own accounts (<see cref="Configure"/>, or the store passed to <see cref="UseAsync"/>): the keytab is written to
/// memory-backed storage for the life of the process, kinit gets the first ticket (so a wrong key fails at once, in words), and the library gets the
/// next tickets from the keytab itself (<c>KRB5_CLIENT_KTNAME</c>). A task process of a Runner holds no keytab: it was started with the ticket cache
/// of the one account its connections name (<see cref="KerberosTicket"/>), and the variables <see cref="KerberosVariables.Account"/> and
/// <see cref="KerberosVariables.Principal"/> say which.
/// </para>
/// Design: docs/kerberos.md#one-account-per-process
/// </summary>
public sealed class KerberosProcessAccount : IDisposable
{
    /// <summary>Where a service reads its accounts from: its store, who reads the keytab (for the audit) and where its files go.</summary>
    public sealed record Source(KerberosAccounts Accounts, KerberosActor Actor, Action<KerberosAuditEntry> Audit, string MemoryRoot = MemoryBackedStorage.DefaultRoot);

    private readonly Action<string, string> _setVariable;
    private readonly Func<string, string?> _getVariable;
    private readonly KerberosSignInStep _signIn;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Source? _default;
    private KerberosIdentity? _current;
    private KerberosFiles? _files;

    /// <summary>This process's account.</summary>
    public static KerberosProcessAccount Current { get; } = new(NativeEnvironment.Set, Environment.GetEnvironmentVariable, Kinit.RunAsync);

    /// <param name="setVariable">Sets a variable of the process's environment where the Kerberos library reads it.</param>
    /// <param name="getVariable">Reads one.</param>
    /// <param name="signIn">Gets the first ticket from the keytab.</param>
    public KerberosProcessAccount(Action<string, string> setVariable, Func<string, string?> getVariable, KerberosSignInStep signIn)
    {
        _setVariable = setVariable;
        _getVariable = getVariable;
        _signIn = signIn;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => _files?.Dispose();
    }

    /// <summary>The account the process signs in as, or null before the first sign-in.</summary>
    public KerberosIdentity? SignedIn => _current ?? Given();

    /// <summary>The accounts a connection's <c>kerberos_account</c> is read from: the service's own (the Runner's or the Gateway's).</summary>
    public void Configure(Source source) => _default = source;

    /// <summary>
    /// Makes the process sign in as the account <paramref name="name"/> (read from <paramref name="source"/>, else from the configured accounts), or
    /// checks that it already does. <paramref name="usedBy"/> says what needs it (<c>the connection 'wh'</c>, <c>the state login</c>), for the audit
    /// and for the refusal of a second account.
    /// </summary>
    public async Task<KerberosIdentity> UseAsync(string name, string usedBy, Source? source, CancellationToken ct)
    {
        name = name.ToLowerInvariant();
        await _gate.WaitAsync(ct);
        try
        {
            _current ??= Given();
            var from = source ?? _default;
            if (_current is { } current)
            {
                if (current.Name == name) return current;
                var other = from is null ? null : await from.Accounts.GetAsync(name, ct);
                if (other is not null && string.Equals(other.Principal, current.Principal, StringComparison.OrdinalIgnoreCase)) return current;
                throw new KerberosAccountConflictException(
                    $"{usedBy} signs in with the Kerberos account '{name}'{(other is null ? "" : $" ({other.Principal})")}, and this process already signs in as '{current.Name}' ({current.Principal}) for {current.UsedBy}. "
                    + "A process signs in to the domain as one account: name the same account in both, or use them from separate processes (separate tasks).");
            }

            if (from is null)
                throw new InvalidOperationException($"{usedBy} signs in with the Kerberos account '{name}', and this process holds no Kerberos accounts and was given no ticket. A task gets the ticket of the account its connection slots name from its Runner; a service reads its accounts from its own store.");
            var account = await from.Accounts.GetAsync(name, ct)
                ?? throw new KeyNotFoundException($"{usedBy} signs in with the Kerberos account '{name}', which this service does not hold. Make it on the service's Kerberos accounts card in the console, or name an account the service holds.");
            var files = await from.Accounts.OpenFilesAsync(name, from.MemoryRoot, from.Actor, usedBy, from.Audit, ct);
            try
            {
                await _signIn(files.KeytabPath, files.ConfigPath, account.Principal, files.CachePath, ct);
                foreach (var (variable, value) in files.Environment) _setVariable(variable, value);
                _setVariable(KerberosVariables.Account, name);
                _setVariable(KerberosVariables.Principal, account.Principal);
            }
            catch
            {
                files.Dispose();
                throw;
            }

            _files = files;
            return _current = new KerberosIdentity(name, account.Principal, account.Account, usedBy);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Removes the keytab's folder (the process is ending, or a test is done with this instance).</summary>
    public void Dispose()
    {
        _files?.Dispose();
        _files = null;
        _gate.Dispose();
    }

    /// <summary><see cref="UseAsync"/> for code that cannot wait asynchronously (a connection string being composed).</summary>
    public KerberosIdentity Use(string name, string usedBy, Source? source = null) => UseAsync(name, usedBy, source, CancellationToken.None).GetAwaiter().GetResult();

    // the account of the ticket cache the process was started with (a Runner's task)
    private KerberosIdentity? Given()
    {
        if (_getVariable(KerberosVariables.Account) is not { Length: > 0 } name) return null;
        var principal = _getVariable(KerberosVariables.Principal) ?? "";
        var at = principal.IndexOf('@', StringComparison.Ordinal);
        return new KerberosIdentity(name.ToLowerInvariant(), principal, at > 0 ? principal[..at] : principal, "the ticket cache its runner gave it");
    }
}

/// <summary>
/// The ticket a child process signs in with, in a folder of its own on memory-backed storage: the ticket cache and krb5.conf, never the keytab.
/// The parent reads the keytab once for each ticket (audited), gets the ticket with kinit, and removes the keytab before the child starts;
/// <see cref="RefreshAsync"/> gets the next ticket the same way, written beside the cache and moved over it, so the child never reads half a cache.
/// Disposing it removes the folder.
/// Design: docs/kerberos.md#the-ticket-of-a-task
/// </summary>
public sealed class KerberosTicket : IDisposable
{
    /// <summary>How often a running task's ticket is renewed: well inside the ten hours a domain gives a ticket by default.</summary>
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromHours(1);

    private readonly KerberosAccounts _accounts;
    private readonly KerberosProcessAccount.Source _source;
    private readonly KerberosFiles _files;
    private readonly KerberosSignInStep _signIn;
    private readonly string _purpose;

    private KerberosTicket(KerberosAccount account, KerberosProcessAccount.Source source, KerberosFiles files, KerberosSignInStep signIn, string purpose)
    {
        Account = account;
        _accounts = source.Accounts;
        _source = source;
        _files = files;
        _signIn = signIn;
        _purpose = purpose;
    }

    public KerberosAccount Account { get; }

    /// <summary>The folder: krb5.conf and the ticket cache.</summary>
    public string Folder => _files.Folder;

    public string CachePath => _files.CachePath;

    /// <summary>What the child is started with: <c>KRB5_CONFIG</c>, <c>KRB5CCNAME</c>, and the account's name and principal.</summary>
    public IReadOnlyDictionary<string, string> Environment => new Dictionary<string, string>(_files.Environment)
    {
        [KerberosVariables.Account] = Account.Name,
        [KerberosVariables.Principal] = Account.Principal,
    };

    /// <summary>The ticket of the account <paramref name="name"/> of <paramref name="source"/>, for <paramref name="purpose"/> (named in the audit of each keytab read).</summary>
    public static async Task<KerberosTicket> GetAsync(KerberosProcessAccount.Source source, string name, string purpose, KerberosSignInStep? signIn, CancellationToken ct)
    {
        var account = await source.Accounts.GetAsync(name, ct)
            ?? throw new KeyNotFoundException($"This service holds no Kerberos account '{name.ToLowerInvariant()}'. Make it on the service's Kerberos accounts card in the console, or bind a connection that names an account it holds.");
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException($"The Kerberos account '{account.Name}' signs a task in on Linux only; on Windows a task signs in as the Windows account the service runs as.");
        var files = KerberosFiles.WriteWithoutKeytab(source.MemoryRoot, account);
        var ticket = new KerberosTicket(account, source, files, signIn ?? Kinit.RunAsync, purpose);
        try
        {
            await ticket.RefreshAsync(ct);
            return ticket;
        }
        catch
        {
            ticket.Dispose();
            throw;
        }
    }

    /// <summary>Gets a new ticket from the keytab and puts it in the place of the cache.</summary>
    public async Task RefreshAsync(CancellationToken ct)
    {
        var next = _files.CachePath + ".next";
        using (var keytab = await _accounts.OpenFilesAsync(Account.Name, _source.MemoryRoot, _source.Actor, _purpose, _source.Audit, ct))
            await _signIn(keytab.KeytabPath, keytab.ConfigPath, Account.Principal, next, ct);
        File.Move(next, _files.CachePath, overwrite: true);
    }

    public void Dispose() => _files.Dispose();
}

/// <summary>The process's environment where native libraries read it (MIT Kerberos, OpenLDAP), which <see cref="Environment.SetEnvironmentVariable(string, string)"/> does not change on Unix.</summary>
internal static class NativeEnvironment
{
    public static void Set(string name, string value)
    {
        Environment.SetEnvironmentVariable(name, value);
        if (OperatingSystem.IsWindows()) return;
        if (NativeMethods.SetEnv(name, value, 1) != 0)
            throw new InvalidOperationException($"The process's environment variable {name} could not be set (errno {Marshal.GetLastPInvokeError()}).");
    }
}

internal static partial class NativeMethods
{
    [LibraryImport("libc", EntryPoint = "setenv", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int SetEnv(string name, string value, int overwrite);
}

/// <summary>
/// The key a SQL Server or PostgreSQL connection string names a Kerberos account with, where a connection is written as a string (the state
/// connection, a whole-string login): <c>Host=db;Database=dbdatakit;Kerberos Account=state</c>. The suite takes it out before the driver reads the
/// string, makes the process sign in as the account, and signs in to the server with integrated security.
/// Design: docs/kerberos.md#connections-that-sign-in-with-an-account
/// </summary>
public static class KerberosConnectionString
{
    public const string Key = "Kerberos Account";

    /// <summary>The string without <see cref="Key"/>, and the account it named (null when it names none; the string is then returned as it is).</summary>
    public static string Take(string connectionString, out string? account)
    {
        account = null;
        if (connectionString.IndexOf("kerberos", StringComparison.OrdinalIgnoreCase) < 0) return connectionString;
        var builder = new System.Data.Common.DbConnectionStringBuilder();
        try { builder.ConnectionString = connectionString; }
        catch (ArgumentException) { return connectionString; }   // the driver names what is wrong with it
        if (!builder.TryGetValue(Key, out var value)) return connectionString;
        account = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)?.Trim();
        if (string.IsNullOrEmpty(account)) throw new ArgumentException($"The connection string names no account after '{Key}='.");
        builder.Remove(Key);
        return builder.ConnectionString;
    }
}

/// <summary>A store that is read only: the accounts a service reads from a secret resolver (its own store, before its state is open).</summary>
internal sealed class ResolverAccountStore(ISecretResolver resolver) : ISecretStore, ISecretProvider
{
    public string Name => "resolver";

    public bool CanHandle(SecretRef reference) => true;

    public async ValueTask<SecretValue?> TryResolveAsync(SecretRef reference, CancellationToken ct = default)
    {
        try { return await resolver.ResolveAsync(reference, ct); }
        catch (SecretNotFoundException) { return null; }
    }

    public Task SetAsync(SecretName name, SecretValue value, CancellationToken ct = default) => throw new InvalidOperationException($"{name} is read here, not written.");

    public Task DeleteAsync(SecretName name, CancellationToken ct = default) => throw new InvalidOperationException($"{name} is read here, not removed.");

    public async IAsyncEnumerable<SecretName> ListAsync(string prefix, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.CompletedTask;
        yield break;
    }
}
