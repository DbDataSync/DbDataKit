using System.Diagnostics;
using System.DirectoryServices.Protocols;
using System.Net;
using System.Security.Claims;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DbDataKit.Kerberos;
using Npgsql;

namespace DbDataKit.Containers.Spike.Probe;

/// <summary>
/// Kerberos from inside a container, signed in from a keytab made from the service account's password:
/// <list type="bullet">
/// <item><c>kerberos check</c>: reads the password from standard input, writes krb5.conf, signs in once with the password, makes the keytab
/// (<see cref="Keytab"/>) with the account and its SPN, signs in from the keytab and reads the ticket's encryption type; then runs the sign-ins it
/// was given (SQL Server, PostgreSQL, HTTP, LDAP), each as a child process, since the GSSAPI library reads <c>KRB5_CONFIG</c> and
/// <c>KRB5CCNAME</c> from the process environment and .NET does not change that environment for code already running.</item>
/// <item><c>kerberos sql | pg | http | ldap</c>: one sign-in with the ticket cache the environment names.</item>
/// <item><c>kerberos as-user</c>: a person signs in with their password and opens a URL with their ticket, as a browser on a domain machine does.</item>
/// <item><c>kerberos negotiate-serve</c>: an HTTP endpoint that accepts a person's ticket for the SPN from the keytab (<c>KRB5_KTNAME</c>) and
/// reads their groups from LDAP.</item>
/// </list>
/// The keytab, the ticket caches and krb5.conf are written under <c>--dir</c> (by default <c>/dev/shm/spike</c>, memory-backed), readable by the
/// container's user only. No key is ever printed.
/// </summary>
internal static class Kerberos
{
    private const string DefaultDir = "/dev/shm/spike";

    public static async Task<int> RunAsync(Options options)
    {
        var sub = options.Words.Count > 0 ? options.Words[0] : "check";
        JsonObject result;
        switch (sub)
        {
            case "check":
                result = await CheckAsync(options);
                break;
            case "sql":
                result = await SqlAsync(options);
                break;
            case "pg":
                result = await PostgresAsync(options);
                break;
            case "http":
                result = await HttpAsync(options);
                break;
            case "ldap":
                result = Ldap(options);
                break;
            case "as-user":
                result = await AsUserAsync(options);
                break;
            case "negotiate-serve":
                await NegotiateServeAsync(options);
                return 0;
            default:
                Console.Error.WriteLine($"spike-probe kerberos: no command '{sub}'");
                return 2;
        }
        Output.Write(result);
        return result["ok"]?.GetValue<bool>() == true ? 0 : 1;
    }

    private static async Task<JsonObject> CheckAsync(Options options)
    {
        var realm = options.Require("realm").ToUpperInvariant();
        var account = options.Require("account");
        var spnHost = options.Get("spn-host");
        var dir = options.Get("dir") ?? DefaultDir;
        var password = Console.In.ReadLine() ?? throw new ArgumentException("The password is read from standard input, and none was given.");
        Directory.CreateDirectory(dir);
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var config = Path.Combine(dir, "krb5.conf");
        var keytab = Path.Combine(dir, "spike.keytab");
        var environment = new Dictionary<string, string>
        {
            ["KRB5_CONFIG"] = config,
            ["KRB5CCNAME"] = "FILE:" + Path.Combine(dir, "ccache"),
            ["KRB5_KTNAME"] = "FILE:" + keytab,
            // OpenLDAP otherwise asks reverse DNS for the server's name before its GSSAPI bind, and a container's reverse name is not the DC's
            ["LDAPSASL_NOCANON"] = "on",
        };
        var steps = new JsonObject();
        var result = new JsonObject { ["dir"] = dir, ["realm"] = realm, ["account"] = account, ["steps"] = steps };

        var domain = (options.Get("domain") ?? realm).ToLowerInvariant();
        WriteConfig(config, realm, domain, options.Get("kdc"));
        steps["krb5.conf"] = File.ReadAllText(config);

        // The password signs in once, which proves it and gives a ticket to ask the account's key version with.
        var passwordCache = new Dictionary<string, string>(environment) { ["KRB5CCNAME"] = "FILE:" + Path.Combine(dir, "password.ccache") };
        var kinit = await RunAsync("kinit", [$"{account}@{realm}"], password + "\n", passwordCache);
        steps["kinit with the password"] = kinit.Describe();
        var kvno = (uint)options.Int("kvno", 0);
        if (kvno == 0 && spnHost is not null && kinit.Exit == 0)
        {
            var asked = await RunAsync("kvno", [$"HTTP/{spnHost}@{realm}"], null, passwordCache);
            steps["kvno of the SPN"] = asked.Describe();
            if (Regex.Match(asked.Stdout, @"kvno = (\d+)") is { Success: true } match) kvno = uint.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        }
        if (kvno == 0)
        {
            kvno = 2;
            steps["kvno"] = "not found; 2 assumed (an account whose password was set once after it was made)";
        }
        File.Delete(Path.Combine(dir, "password.ccache"));

        var salt = options.Get("salt") ?? KerberosKeys.ActiveDirectorySalt(realm, account);
        var entries = new List<KeytabEntry>();
        foreach (var type in new[] { EncryptionTypes.Aes256, EncryptionTypes.Aes128 })
        {
            var key = KerberosKeys.StringToKey(type, password, salt);
            entries.Add(new KeytabEntry(realm, [account], kvno, type, key));
            if (spnHost is not null) entries.Add(new KeytabEntry(realm, ["HTTP", spnHost], kvno, type, key));
        }
        File.WriteAllBytes(keytab, Keytab.Write(entries, DateTimeOffset.UtcNow));
        File.SetUnixFileMode(keytab, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        steps["keytab"] = $"{keytab}: " + string.Join(", ", entries.Select(e => $"{e.Principal} kvno {e.KeyVersion} type {e.EncryptionType}")) + $"; salt '{salt}'";
        steps["klist -k"] = (await RunAsync("klist", ["-k", "-e", keytab], null, environment)).Describe();

        // MIT's ktutil makes the same key from the password with the realm-and-name salt; the two keys must match (neither is printed).
        var mit = Path.Combine(dir, "ktutil.keytab");
        var ktutil = await RunAsync("ktutil", [], $"addent -password -p {account}@{realm} -k {kvno} -e aes256-cts-hmac-sha1-96\n{password}\nwkt {mit}\nquit\n", environment);
        if (File.Exists(mit))
        {
            var theirs = Keytab.Read(File.ReadAllBytes(mit)).FirstOrDefault(e => e.EncryptionType == EncryptionTypes.Aes256);
            var ours = entries.First(e => e.EncryptionType == EncryptionTypes.Aes256);
            steps["the key matches MIT ktutil's"] = theirs is not null && theirs.Key.AsSpan().SequenceEqual(ours.Key) ? "yes" : "NO";
            File.Delete(mit);
        }
        else
        {
            steps["the key matches MIT ktutil's"] = "ktutil wrote no keytab: " + ktutil.Describe();
        }

        var fromKeytab = await RunAsync("kinit", ["-k", "-t", keytab, $"{account}@{realm}"], null, environment);
        steps["kinit -k from the keytab"] = fromKeytab.Describe();
        var klist = await RunAsync("klist", ["-e"], null, environment);
        steps["klist -e"] = klist.Describe();
        var etype = Regex.Match(klist.Stdout, @"Etype \(skey, tkt\): ([^\n]+)");
        result["ticketEncryption"] = etype.Success ? etype.Groups[1].Value.Trim() : "(not found)";
        result["ok"] = fromKeytab.Exit == 0 && etype.Success && etype.Groups[1].Value.Contains("aes", StringComparison.Ordinal);

        // The sign-ins with that ticket, each in a process of its own that starts with the Kerberos environment.
        var signIns = new JsonObject();
        var self = Environment.ProcessPath!;
        foreach (var (name, arguments) in new (string, string[]?)[]
        {
            ("sql", options.Get("sql") is { } sql ? ["kerberos", "sql", "--server", sql] : null),
            ("pg", options.Get("pg") is { } pg ? ["kerberos", "pg", "--host", pg, "--database", options.Get("pg-db") ?? "postgres", "--user", options.Get("pg-user") ?? account] : null),
            ("http", options.Get("http") is { } http ? ["kerberos", "http", "--url", http] : null),
            ("ldap", options.Get("ldap") is { } ldap ? ["kerberos", "ldap", "--domain", ldap, "--user", options.Get("ldap-user") ?? account] : null),
        })
        {
            if (arguments is null)
            {
                signIns[name] = new JsonObject { ["ok"] = false, ["skipped"] = "not named in the settings" };
                continue;
            }
            var child = await RunAsync(self, arguments, null, environment, TimeSpan.FromSeconds(60));
            try
            {
                signIns[name] = JsonNode.Parse(child.Stdout);
            }
            catch (System.Text.Json.JsonException)
            {
                signIns[name] = new JsonObject { ["ok"] = false, ["error"] = child.Describe() };
            }
        }
        result["signIns"] = signIns;
        result["environment"] = string.Join(" ", environment.Select(e => $"{e.Key}={e.Value}"));
        return result;
    }

    /// <summary>
    /// krb5.conf for the realm: AES only, the domain's names in the realm, and the KDC found through the domain's SRV records, or <paramref name="kdc"/>
    /// when it is given (a test domain whose SRV records the container's resolver does not have).
    /// </summary>
    private static void WriteConfig(string config, string realm, string domain, string? kdc)
    {
        var realms = kdc is null ? "" : $"[realms]\n    {realm} = {{\n        kdc = {kdc}\n    }}\n";
        File.WriteAllText(config, $"""
            [libdefaults]
                default_realm = {realm}
                dns_lookup_kdc = true
                dns_lookup_realm = false
                rdns = false
                default_tkt_enctypes = aes256-cts-hmac-sha1-96 aes128-cts-hmac-sha1-96
                default_tgs_enctypes = aes256-cts-hmac-sha1-96 aes128-cts-hmac-sha1-96
                permitted_enctypes = aes256-cts-hmac-sha1-96 aes128-cts-hmac-sha1-96
            [domain_realm]
                .{domain} = {realm}
                {domain} = {realm}
            """ + "\n" + realms);
    }

    /// <summary>
    /// A person's sign-in: <c>kinit</c> with the person's password (from standard input) into a ticket cache of their own, then a GET of
    /// <c>--url</c> with that ticket (HTTP Negotiate), as a browser on a domain machine does. It answers what the server said.
    /// </summary>
    private static async Task<JsonObject> AsUserAsync(Options options)
    {
        var realm = options.Require("realm").ToUpperInvariant();
        var user = options.Require("user");
        var url = options.Require("url");
        var dir = options.Get("dir") ?? DefaultDir + "-" + user;
        var password = Console.In.ReadLine() ?? throw new ArgumentException("The password is read from standard input, and none was given.");
        Directory.CreateDirectory(dir);
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var config = Path.Combine(dir, "krb5.conf");
        WriteConfig(config, realm, (options.Get("domain") ?? realm).ToLowerInvariant(), options.Get("kdc"));
        var environment = new Dictionary<string, string> { ["KRB5_CONFIG"] = config, ["KRB5CCNAME"] = "FILE:" + Path.Combine(dir, "ccache") };
        var kinit = await RunAsync("kinit", [$"{user}@{realm}"], password + "\n", environment);
        var result = new JsonObject { ["user"] = $"{user}@{realm}", ["kinit"] = kinit.Describe() };
        if (kinit.Exit != 0)
        {
            result["ok"] = false;
            return result;
        }
        var child = await RunAsync(Environment.ProcessPath!, ["kerberos", "http", "--url", url], null, environment, TimeSpan.FromSeconds(60));
        try
        {
            result["http"] = JsonNode.Parse(child.Stdout);
            result["ok"] = result["http"]?["ok"]?.GetValue<bool>() == true;
        }
        catch (System.Text.Json.JsonException)
        {
            result["ok"] = false;
            result["error"] = child.Describe();
        }
        return result;
    }

    private static async Task<JsonObject> SqlAsync(Options options)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = options.Require("server"),
            IntegratedSecurity = true,
            TrustServerCertificate = true,
            ConnectTimeout = 20,
        };
        try
        {
            await using var connection = new SqlConnection(builder.ConnectionString);
            await connection.OpenAsync();
            var result = new JsonObject { ["ok"] = true, ["server"] = builder.DataSource };
            await using (var who = new SqlCommand("SELECT SUSER_SNAME()", connection))
                result["login"] = (string?)await who.ExecuteScalarAsync();
            try
            {
                await using var scheme = new SqlCommand("SELECT auth_scheme FROM sys.dm_exec_connections WHERE session_id = @@SPID", connection);
                result["authScheme"] = (string?)await scheme.ExecuteScalarAsync();
            }
            catch (SqlException e)
            {
                result["authScheme"] = "not readable without VIEW SERVER STATE: " + e.Message;
            }
            return result;
        }
        catch (Exception e) when (e is SqlException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return new JsonObject { ["ok"] = false, ["server"] = builder.DataSource, ["error"] = Output.Error(e) };
        }
    }

    private static async Task<JsonObject> PostgresAsync(Options options)
    {
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = options.Require("host"),
            Database = options.Get("database") ?? "postgres",
            Username = options.Get("user"),
            Timeout = 20,
        };
        try
        {
            await using var connection = new NpgsqlConnection(builder.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                "SELECT current_user, coalesce((SELECT gss_authenticated::text FROM pg_stat_gssapi WHERE pid = pg_backend_pid()), 'unknown')", connection);
            await using var reader = await command.ExecuteReaderAsync();
            await reader.ReadAsync();
            return new JsonObject { ["ok"] = true, ["host"] = builder.Host, ["user"] = reader.GetString(0), ["gssAuthenticated"] = reader.GetString(1) };
        }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException or System.Security.Authentication.AuthenticationException)
        {
            return new JsonObject { ["ok"] = false, ["host"] = builder.Host, ["error"] = Output.Error(e) };
        }
    }

    private static async Task<JsonObject> HttpAsync(Options options)
    {
        var url = options.Require("url");
        using var client = new HttpClient(new SocketsHttpHandler { Credentials = CredentialCache.DefaultCredentials, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(30) };
        try
        {
            using var response = await client.GetAsync(url);
            var body = await response.Content.ReadAsStringAsync();
            return new JsonObject
            {
                ["ok"] = response.IsSuccessStatusCode,
                ["url"] = url,
                ["status"] = (int)response.StatusCode,
                ["authenticate"] = response.Headers.WwwAuthenticate.ToString(),
                ["bodyLength"] = body.Length,
                ["body"] = body.Length > 2000 ? body[..2000] : body,
            };
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return new JsonObject { ["ok"] = false, ["url"] = url, ["error"] = Output.Error(e) };
        }
    }

    /// <summary>A GSSAPI bind with the ticket, the user's entry found by sAMAccountName, and its <c>tokenGroups</c> (every group SID, nested ones included).</summary>
    private static JsonObject Ldap(Options options)
    {
        var domain = options.Require("domain");
        var user = options.Require("user");
        try
        {
            using var ldap = new LdapConnection(new LdapDirectoryIdentifier(domain, 389), null, AuthType.Negotiate);
            ldap.SessionOptions.ProtocolVersion = 3;
            ldap.SessionOptions.ReferralChasing = ReferralChasingOptions.None;
            ldap.Bind();
            var root = (SearchResponse)ldap.SendRequest(new SearchRequest("", "(objectClass=*)", SearchScope.Base, "defaultNamingContext"));
            var naming = (string)root.Entries[0].Attributes["defaultNamingContext"][0];
            var found = (SearchResponse)ldap.SendRequest(new SearchRequest(naming, $"(sAMAccountName={Escape(user)})", SearchScope.Subtree, "userPrincipalName"));
            if (found.Entries.Count == 0) return new JsonObject { ["ok"] = false, ["error"] = $"no entry with sAMAccountName {user} under {naming}" };
            var dn = found.Entries[0].DistinguishedName;
            var groups = (SearchResponse)ldap.SendRequest(new SearchRequest(dn, "(objectClass=*)", SearchScope.Base, "tokenGroups"));
            var sids = groups.Entries[0].Attributes["tokenGroups"]?.GetValues(typeof(byte[])).Cast<byte[]>().Select(Sids.ToText).ToList() ?? [];
            return new JsonObject
            {
                ["ok"] = sids.Count > 0,
                ["domain"] = domain,
                ["dn"] = dn,
                ["groupCount"] = sids.Count,
                ["groups"] = new JsonArray(sids.Take(20).Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()),
            };
        }
        catch (Exception e) when (e is LdapException or DirectoryOperationException or InvalidOperationException or DllNotFoundException or TypeInitializationException)
        {
            return new JsonObject { ["ok"] = false, ["domain"] = domain, ["error"] = Output.Error(e) };
        }
    }

    private static string Escape(string value) => Regex.Replace(value, @"[\\*()\0]", m => "\\" + ((int)m.Value[0]).ToString("x2", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// <c>/whoami</c>, behind Negotiate: the person's name, how they signed in, and their groups as role claims, which the Negotiate handler reads
    /// from LDAP (<c>--domain</c>) with the ticket cache of <c>KRB5CCNAME</c>. Its key comes from <c>KRB5_KTNAME</c>.
    /// </summary>
    private static async Task NegotiateServeAsync(Options options)
    {
        var port = options.Int("port", 8090);
        var domain = options.Get("domain");
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Information);
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.ListenAnyIP(port));
        builder.Services.AddAuthentication(NegotiateDefaults.AuthenticationScheme).AddNegotiate(negotiate =>
        {
            if (domain is null) return;
            // --ldap-server names the domain controller to read the groups from, when the domain's own name does not reach one with an SPN
            if (options.Get("ldap-server") is not { } server)
            {
                negotiate.EnableLdap(domain);
                return;
            }
            negotiate.EnableLdap(ldap =>
            {
                ldap.Domain = domain;
                var connection = new LdapConnection(new LdapDirectoryIdentifier(server, 389), null, AuthType.Negotiate);
                connection.SessionOptions.ProtocolVersion = 3;
                connection.SessionOptions.ReferralChasing = ReferralChasingOptions.None;
                // the Negotiate handler binds it, with the ticket cache of KRB5CCNAME
                ldap.LdapConnection = connection;
            });
        });
        builder.Services.AddAuthorization();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/whoami", (HttpContext context) => Results.Text(new JsonObject
        {
            ["user"] = context.User.Identity?.Name,
            ["authenticationType"] = context.User.Identity?.AuthenticationType,
            ["remote"] = context.Connection.RemoteIpAddress?.ToString(),
            ["roles"] = new JsonArray(context.User.FindAll(ClaimTypes.Role).Select(c => (JsonNode)JsonValue.Create(c.Value)!).Take(50).ToArray()),
            ["roleCount"] = context.User.FindAll(ClaimTypes.Role).Count(),
        }.ToJsonString(Output.Indented), "application/json")).RequireAuthorization();
        app.MapGet("/health", () => "ok");
        Console.Error.WriteLine($"spike-probe kerberos negotiate-serve: listening on {port}");
        await app.RunAsync();
    }

    internal sealed record Ran(int Exit, string Stdout, string Stderr)
    {
        public string Describe() => $"exit {Exit}: {(Stdout + " " + Stderr).Trim().ReplaceLineEndings(" | ")}";
    }

    /// <summary>Runs a program with extra variables and, when given, a standard input; a missing program is exit 127, as a shell would say.</summary>
    internal static async Task<Ran> RunAsync(string program, string[] arguments, string? input, IDictionary<string, string> environment, TimeSpan? timeout = null)
    {
        var start = new ProcessStartInfo(program, arguments)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var (name, value) in environment) start.Environment[name] = value;
        Process process;
        try
        {
            process = Process.Start(start)!;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            return new Ran(127, "", $"{program} is not in the image: {e.Message}");
        }
        using (process)
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            try
            {
                if (input is not null) await process.StandardInput.WriteAsync(input);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // the program ended before it read its input (kinit does when it finds no KDC); its exit and output say why
            }
            using var cancel = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(30));
            try
            {
                await process.WaitForExitAsync(cancel.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                return new Ran(124, await output, await error + " (timed out)");
            }
            return new Ran(process.ExitCode, await output, await error);
        }
    }
}
