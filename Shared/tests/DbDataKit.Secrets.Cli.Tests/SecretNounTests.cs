using DbDataKit.Cli;
using DbDataKit.Secrets.Cli;
using Xunit;

namespace DbDataKit.Secrets.Cli.Tests;

public class SecretNounTests
{
    private const string Name = "dbdatakit:build:connection:wh:write";

    private static (NounRouter Router, MemoryStore Store, FakeConsole Console) Make()
    {
        var store = new MemoryStore();
        var console = new FakeConsole();
        var cli = new SecretCli(store, store, store, () => [new SecretRef(SecretRefKind.Env, "PRESENT")], v => "dpapi:PROTECTED");
        return (new NounRouter("prod", [SecretNoun.Create(cli, _ => console)]), store, console);
    }

    private static CliContext Context() => new(new StringWriter(), new StringWriter(), TextReader.Null);

    [Fact]
    public void The_noun_has_the_shared_verbs() =>
        Assert.Equal(["set", "list", "delete", "check", "rotate-key", "export", "key-backup", "key-restore", "rewrap-keys", "import", "protect", "kerberos"],
            Make().Router.Nouns.Single().Verbs.Select(v => v.Name));

    [Fact]
    public async Task Secret_set_through_the_noun_reads_the_value_from_standard_input_and_never_prints_it()
    {
        var (router, store, console) = Make();
        console.IsInputRedirected = true;
        console.Stdin = "p@ss\n";

        var exit = await router.RunAsync(["secret", "set", Name], Context());

        Assert.Equal(0, exit);
        Assert.Equal("p@ss", store.Data[Name]);
        Assert.DoesNotContain("p@ss", console.All);
    }

    [Fact]
    public async Task Secret_list_and_delete_go_through_the_noun()
    {
        var (router, store, console) = Make();
        store.Data[Name] = "x";

        Assert.Equal(0, await router.RunAsync(["secret", "list"], Context()));
        Assert.Contains(Name, console.All);
        Assert.Equal(0, await router.RunAsync(["secret", "delete", Name], Context()));
        Assert.Empty(store.Data);
    }

    [Fact]
    public async Task Secret_check_with_nothing_named_checks_the_references_in_the_configuration()
    {
        var (router, _, console) = Make();

        Assert.Equal(0, await router.RunAsync(["secret", "check"], Context()));
        Assert.Contains("env:PRESENT", console.All);
    }

    [Fact]
    public async Task Secret_kerberos_makes_the_state_logins_keytab_from_a_password_on_standard_input_and_never_prints_it()
    {
        const string password = "Kdc-Pw-7c41e";
        await using var kdc = new DbDataKit.Testing.FakeKdc("EXAMPLE.COM", "svc-state", password);
        var (router, store, console) = Make();
        console.IsInputRedirected = true;
        console.Stdin = password + "\n";

        var exit = await router.RunAsync(["secret", "kerberos", "state", "--account", "svc-state", "--domain", "example.com", "--kdc", kdc.Address, "--stdin"], Context());

        Assert.Equal(0, exit);
        Assert.Contains("dbdatakit:server:kerberos:state:keytab", store.Data.Keys);
        Assert.Contains("dbdatakit:server:kerberos:state:account", store.Data.Keys);
        Assert.Contains("Kerberos Account=state", console.All);
        Assert.DoesNotContain(password, console.All);
        Assert.DoesNotContain(store.Data.Values, v => v.Contains(password, StringComparison.Ordinal));

        // a wrong password is refused by the domain, and nothing is kept
        var (other, empty, wrong) = Make();
        wrong.IsInputRedirected = true;
        wrong.Stdin = "not-it\n";
        var refused = await other.RunAsync(["secret", "kerberos", "state", "--account", "svc-state", "--domain", "example.com", "--kdc", kdc.Address], Context());
        Assert.Equal(1, refused);
        Assert.Empty(empty.Data);
    }
}
