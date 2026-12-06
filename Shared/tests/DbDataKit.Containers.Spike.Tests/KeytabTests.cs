using System.Diagnostics;
using System.Text;
using DbDataKit.Containers.Spike.Probe;

namespace DbDataKit.Containers.Spike.Tests;

public class KeytabTests
{
    private static byte[] Hex(string text) => Convert.FromHexString(text.Replace(" ", ""));

    // RFC 3961, appendix A.1
    [Theory]
    [InlineData("012345", 8, "be072631276b1955")]
    [InlineData("password", 7, "78a07b6caf85fa")]
    [InlineData("Rough Consensus, and Running Code", 8, "bb6ed30870b7f0e0")]
    [InlineData("password", 21, "59e4a8ca7c0385c3c37b3f6d2000247cb6e6bd5b3e")]
    [InlineData("MASSACHVSETTS INSTITVTE OF TECHNOLOGY", 24, "db3b0d8f0b061e603282b308a50841229ad798fab9540c1b")]
    [InlineData("Q", 21, "518a54a215a8452a518a54a215a8452a518a54a215")]
    [InlineData("ba", 21, "fb25d531ae8974499f52fd92ea9857c4ba24cf297e")]
    [InlineData("kerberos", 8, "6b65726265726f73")]
    [InlineData("kerberos", 16, "6b65726265726f737b9b5b2b93132b93")]
    [InlineData("kerberos", 21, "8372c236344e5f1550cd0747e15d62ca7a5a3bcea4")]
    [InlineData("kerberos", 32, "6b65726265726f737b9b5b2b93132b935c9bdcdad95c9899c4cae4dee6d6cae4")]
    public void N_fold_gives_the_rfcs_vectors(string input, int bytes, string expected) =>
        Assert.Equal(expected, Convert.ToHexStringLower(KerberosKeys.NFold(Encoding.ASCII.GetBytes(input), bytes)));

    // RFC 3962, appendix B: the pass phrase "password" and the salt "ATHENA.MIT.EDUraeburn"
    [Theory]
    [InlineData(1, KerberosKeys.Aes128, "42 26 3c 6e 89 f4 fc 28 b8 df 68 ee 09 79 9f 15")]
    [InlineData(1, KerberosKeys.Aes256, "fe 69 7b 52 bc 0d 3c e1 44 32 ba 03 6a 92 e6 5b bb 52 28 09 90 a2 fa 27 88 39 98 d7 2a f3 01 61")]
    [InlineData(2, KerberosKeys.Aes128, "c6 51 bf 29 e2 30 0a c2 7f a4 69 d6 93 bd da 13")]
    [InlineData(2, KerberosKeys.Aes256, "a2 e1 6d 16 b3 60 69 c1 35 d5 e9 d2 e2 5f 89 61 02 68 56 18 b9 59 14 b4 67 c6 76 22 22 58 24 ff")]
    [InlineData(1200, KerberosKeys.Aes128, "4c 01 cd 46 d6 32 d0 1e 6d be 23 0a 01 ed 64 2a")]
    [InlineData(1200, KerberosKeys.Aes256, "55 a6 ac 74 0a d1 7b 48 46 94 10 51 e1 e8 b0 a7 54 8d 93 b0 ab 30 a8 bc 3f f1 62 80 38 2b 8c 2a")]
    public void A_password_gives_the_rfcs_aes_keys(int iterations, int type, string expected) =>
        Assert.Equal(Hex(expected), KerberosKeys.StringToKey(type, "password", "ATHENA.MIT.EDUraeburn", iterations));

    [Fact]
    public void An_active_directory_users_salt_is_the_realm_in_capitals_and_the_account_name() =>
        Assert.Equal("EXAMPLE.COMsvc-dbdatakit", KerberosKeys.ActiveDirectorySalt("example.com", "svc-dbdatakit"));

    [Fact]
    public void Only_the_aes_types_are_made() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => KerberosKeys.StringToKey(23, "password", "EXAMPLE.COMuser"));

    [Fact]
    public void A_keytab_reads_back_with_its_principals_versions_and_keys()
    {
        var key = KerberosKeys.StringToKey(KerberosKeys.Aes256, "Secret-1", "EXAMPLE.COMsvc-dbdatakit");
        var entries = new[]
        {
            new KeytabEntry("EXAMPLE.COM", ["svc-dbdatakit"], 3, KerberosKeys.Aes256, key),
            new KeytabEntry("EXAMPLE.COM", ["HTTP", "gateway.example.com"], 300, KerberosKeys.Aes256, key),
        };
        var read = Keytab.Read(Keytab.Write(entries, DateTimeOffset.UnixEpoch));
        Assert.Equal(["svc-dbdatakit@EXAMPLE.COM", "HTTP/gateway.example.com@EXAMPLE.COM"], read.Select(e => e.Principal));
        Assert.Equal([3u, 300u], read.Select(e => e.KeyVersion));
        Assert.All(read, e => Assert.Equal(key, e.Key));
    }

    // MIT's own tools are the reference where they are installed (krb5-user on Debian and Ubuntu): ktutil makes the same key from the same
    // password and salt, and klist reads the keytab this code writes.
    [Fact]
    public void Mit_ktutil_makes_the_same_key_and_klist_reads_the_keytab()
    {
        if (!OperatingSystem.IsLinux() || Which("ktutil") is null || Which("klist") is null) Assert.Skip("MIT Kerberos (ktutil, klist) is not installed here.");
        var folder = Directory.CreateTempSubdirectory("spike-keytab-");
        try
        {
            var mit = Path.Combine(folder.FullName, "mit.keytab");
            Run("ktutil", "", $"addent -password -p svc-dbdatakit@EXAMPLE.COM -k 3 -e aes256-cts-hmac-sha1-96\nSecret-1\naddent -password -p svc-dbdatakit@EXAMPLE.COM -k 3 -e aes128-cts-hmac-sha1-96\nSecret-1\nwkt {mit}\nquit\n");
            var theirs = Keytab.Read(File.ReadAllBytes(mit));
            Assert.Equal(KerberosKeys.StringToKey(KerberosKeys.Aes256, "Secret-1", "EXAMPLE.COMsvc-dbdatakit"), theirs.Single(e => e.EncryptionType == KerberosKeys.Aes256).Key);
            Assert.Equal(KerberosKeys.StringToKey(KerberosKeys.Aes128, "Secret-1", "EXAMPLE.COMsvc-dbdatakit"), theirs.Single(e => e.EncryptionType == KerberosKeys.Aes128).Key);

            var ours = Path.Combine(folder.FullName, "ours.keytab");
            File.WriteAllBytes(ours, Keytab.Write(
                [new KeytabEntry("EXAMPLE.COM", ["HTTP", "gateway.example.com"], 3, KerberosKeys.Aes256, theirs[0].Key)], DateTimeOffset.UtcNow));
            var listed = Run("klist", $"-k -e {ours}", null);
            Assert.Contains("HTTP/gateway.example.com@EXAMPLE.COM (aes256-cts-hmac-sha1-96)", listed);
            Assert.Contains("   3 ", listed);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static string? Which(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(d => Path.Combine(d, program)).FirstOrDefault(File.Exists);

    private static string Run(string program, string arguments, string? input)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        if (input is not null) process.StandardInput.Write(input);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"{program} {arguments} exited {process.ExitCode}: {output}");
        return output;
    }
}
