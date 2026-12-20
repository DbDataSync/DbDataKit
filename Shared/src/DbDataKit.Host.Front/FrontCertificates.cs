using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace DbDataKit.Host.Front;

/// <summary>
/// A name the front answers on and the certificate it serves for that name, from the machine's certificate store (<c>LocalMachine\My</c>).
/// </summary>
/// <param name="Name">The DNS name clients use, such as <c>suite.example.com</c>.</param>
/// <param name="Certificate">
/// The certificate: its thumbprint (40 hex digits), or its subject (<c>CN=suite.example.com</c>), in which case the newest certificate of that subject
/// that is valid now and has its private key is served, so a certificate the machine renews (AD CS autoenrollment) is picked up.
/// </param>
public sealed record FrontName(string Name, string Certificate);

/// <summary>
/// The certificates HTTP.sys serves on the front's ports: for each name a binding of <c>name:port</c> (Server Name Indication), and for a client that
/// names none, or an IP address, a binding of each port on every address with the first name's certificate. The front binds them at its start and
/// again when a certificate named by its subject is renewed.
/// Design: docs/host-service.md#the-windows-front
/// </summary>
[SupportedOSPlatform("windows")]
public static partial class FrontCertificates
{
    /// <summary>The application id HTTP.sys records with each binding the front makes.</summary>
    public const string AppId = "{6d1f2c3a-7b9e-4c41-9a55-0d6b0a7f7800}";

    /// <summary>The certificate of the machine's store that <paramref name="certificate"/> names, or why there is none.</summary>
    public static X509Certificate2 Find(string certificate, DateTimeOffset now)
    {
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        var byThumbprint = Thumbprint().IsMatch(certificate);
        var found = store.Certificates
            .Where(c => byThumbprint
                ? c.Thumbprint.Equals(certificate, StringComparison.OrdinalIgnoreCase)
                : c.SubjectName.Name.Equals(certificate, StringComparison.OrdinalIgnoreCase))
            .Where(c => c.HasPrivateKey && c.NotBefore <= now.LocalDateTime && c.NotAfter > now.LocalDateTime)
            .OrderByDescending(c => c.NotAfter)
            .FirstOrDefault();
        return found ?? throw new FrontException(byThumbprint
            ? $"The machine's certificate store (LocalMachine\\My) holds no certificate with the thumbprint {certificate} that is valid now and has its private key."
            : $"The machine's certificate store (LocalMachine\\My) holds no certificate of the subject '{certificate}' that is valid now and has its private key.");
    }

    /// <summary>
    /// Binds each name's certificate on each port, and the first name's on each port for clients that name none. Returns the thumbprints it bound, by
    /// name, so the caller can bind again when one changes.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Bind(IReadOnlyList<FrontName> names, IReadOnlyList<int> ports, DateTimeOffset now)
    {
        if (names.Count == 0) throw new FrontException("The front answers on at least one name with its certificate.");
        var bound = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names) bound[name.Name] = Find(name.Certificate, now).Thumbprint;
        foreach (var port in ports)
        {
            foreach (var name in names) Replace($"hostnameport={name.Name}:{port}", bound[name.Name]);
            foreach (var address in new[] { "0.0.0.0", "[::]" }) Replace($"ipport={address}:{port}", bound[names[0].Name]);
        }
        return bound;
    }

    /// <summary>Removes the bindings <see cref="Bind"/> made for <paramref name="names"/> on <paramref name="ports"/>.</summary>
    public static void Unbind(IReadOnlyList<FrontName> names, IReadOnlyList<int> ports)
    {
        foreach (var port in ports)
        {
            foreach (var name in names) Netsh.Run(["http", "delete", "sslcert", $"hostnameport={name.Name}:{port}"], ignoreFailure: true);
            foreach (var address in new[] { "0.0.0.0", "[::]" }) Netsh.Run(["http", "delete", "sslcert", $"ipport={address}:{port}"], ignoreFailure: true);
        }
    }

    private static void Replace(string binding, string thumbprint)
    {
        Netsh.Run(["http", "delete", "sslcert", binding], ignoreFailure: true);
        Netsh.Run(["http", "add", "sslcert", binding, $"certhash={thumbprint}", $"appid={AppId}", "certstorename=MY"]);
    }

    [GeneratedRegex("^[0-9A-Fa-f]{40}$")]
    private static partial Regex Thumbprint();
}

/// <summary>The Windows firewall rules that let other machines reach the front's ports, one rule per port, named after it.</summary>
[SupportedOSPlatform("windows")]
public static class FrontFirewall
{
    /// <summary>The name of the rule of <paramref name="port"/>.</summary>
    public static string RuleName(int port) => $"DbDataKit front {port}";

    /// <summary>Makes the rule of each port, replacing one of the same name.</summary>
    public static void Allow(IEnumerable<int> ports)
    {
        foreach (var port in ports)
        {
            Netsh.Run(["advfirewall", "firewall", "delete", "rule", $"name={RuleName(port)}"], ignoreFailure: true);
            Netsh.Run(["advfirewall", "firewall", "add", "rule", $"name={RuleName(port)}", "dir=in", "action=allow", "protocol=TCP", $"localport={port}", "profile=any"]);
        }
    }

    /// <summary>Removes the rule of each port.</summary>
    public static void Remove(IEnumerable<int> ports)
    {
        foreach (var port in ports) Netsh.Run(["advfirewall", "firewall", "delete", "rule", $"name={RuleName(port)}"], ignoreFailure: true);
    }

    /// <summary>Whether the rule of <paramref name="port"/> is there.</summary>
    public static bool Exists(int port) => Netsh.Run(["advfirewall", "firewall", "show", "rule", $"name={RuleName(port)}"], ignoreFailure: true) == 0;
}

/// <summary>A failure of the front's set-up, in words for the administrator.</summary>
public sealed class FrontException(string message, Exception? inner = null) : Exception(message, inner);

[SupportedOSPlatform("windows")]
internal static class Netsh
{
    /// <summary>Runs netsh with <paramref name="words"/>; a failure throws, naming the command and what netsh wrote, unless <paramref name="ignoreFailure"/>.</summary>
    public static int Run(IReadOnlyList<string> words, bool ignoreFailure = false)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe")) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var word in words) start.ArgumentList.Add(word);
        using var process = Process.Start(start) ?? throw new FrontException("netsh did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromMinutes(1)))
        {
            process.Kill(true);
            throw new FrontException($"netsh {string.Join(' ', words)} did not finish within a minute.");
        }
        if (process.ExitCode != 0 && !ignoreFailure)
            throw new FrontException($"netsh {string.Join(' ', words)} failed with exit code {process.ExitCode}: {(output.Result + error.Result).Trim()}");
        return process.ExitCode;
    }
}
