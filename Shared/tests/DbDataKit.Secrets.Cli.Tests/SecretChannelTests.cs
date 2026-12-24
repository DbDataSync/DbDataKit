using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.Secrets.Cli;
using Xunit;

namespace DbDataKit.Secrets.Cli.Tests;

/// <summary>
/// A service that answers its <c>secret</c> operations on a channel: <c>set</c>, <c>list</c>, <c>delete</c> and <c>check</c> are calls to it, and a command that opens the
/// store's files needs <c>--recovery</c>, which is refused while the service answers.
/// </summary>
public class SecretChannelTests
{
    private const string Name = "dbdatakit:server:state:host";

    /// <summary>The running service: the same operations over a store of its own, answered in this process.</summary>
    private sealed class Running(MemoryStore store, bool answers = true) : IOperationChannel
    {
        private readonly OperationMessageHandler _handler = Make(store);

        public List<string> Calls { get; } = [];

        private static OperationMessageHandler Make(MemoryStore store)
        {
            var handler = new OperationMessageHandler(OperationCaller.Of("dbdatakit-runner", [OperationRoles.Admin], OperationConnection.CommandLine));
            handler.Serve(new SecretOperations(() => new SecretCli(store, store, store, () => [new SecretRef(SecretRefKind.Env, "PRESENT")])).All, new OperationPipeline());
            return handler;
        }

        public Task<bool> AnswersAsync(CancellationToken cancellation = default) => Task.FromResult(answers);

        public async Task<OperationAnswer> CallAsync(string operation, JsonObject input, CancellationToken cancellation = default)
        {
            if (!answers) throw new OperationChannelUnavailableException("The runner is not running.");
            Calls.Add(operation);
            return OperationMessages.Read(await _handler.HandleAsync(OperationMessages.Request(operation, input), cancellation));
        }
    }

    private static (NounRouter Router, FakeConsole Console, List<string> Opened) Make(Running service)
    {
        var console = new FakeConsole();
        var opened = new List<string>();
        var files = new MemoryStore();
        var noun = SecretNoun.Create(() => { opened.Add("files"); return new SecretCli(files, files, files, () => []); }, _ => console, (service, "runner"));
        return (new NounRouter("dbdatakit-runner", [noun]), console, opened);
    }

    private static CliContext Context() => new(new StringWriter(), new StringWriter(), TextReader.Null);

    [Fact]
    public async Task With_the_service_running_secret_set_stores_the_value_through_it_and_opens_no_file()
    {
        var store = new MemoryStore();
        var service = new Running(store);
        var (router, console, opened) = Make(service);
        console.IsInputRedirected = true;
        console.Stdin = "s3cret-value\n";

        Assert.Equal(0, await router.RunAsync(["secret", "set", Name], Context()));

        Assert.Equal("s3cret-value", store.Data[Name]);
        Assert.Equal(["secret set"], service.Calls);
        Assert.Empty(opened);
        Assert.Contains($"stored {Name}", console.All);
        Assert.DoesNotContain("s3cret-value", console.All);

        Assert.Equal(0, await router.RunAsync(["secret", "list"], Context()));
        Assert.Contains(Name, console.All);
        Assert.Equal(1, await router.RunAsync(["secret", "check", "secret:dbdatakit:server:state:missing"], Context()));
        Assert.Contains("not found: secret:dbdatakit:server:state:missing", console.All);
        Assert.Equal(0, await router.RunAsync(["secret", "delete", Name], Context()));
        Assert.Empty(store.Data);
        Assert.Empty(opened);
    }

    [Fact]
    public async Task A_name_that_is_not_one_is_the_services_refusal_and_nothing_is_stored()
    {
        var store = new MemoryStore();
        var (router, console, _) = Make(new Running(store));
        console.IsInputRedirected = true;
        console.Stdin = "v\n";

        Assert.Equal(1, await router.RunAsync(["secret", "set", "not-a-name"], Context()));
        Assert.Contains("'not-a-name' is not a secret name", console.All);
        Assert.Empty(store.Data);
    }

    [Fact]
    public async Task Opening_the_files_while_the_service_runs_is_refused_naming_recovery()
    {
        var (router, console, opened) = Make(new Running(new MemoryStore()));
        console.IsInputRedirected = true;
        console.Stdin = "v\n";

        Assert.Equal(1, await router.RunAsync(["secret", "set", Name, SecretNoun.RecoveryFlag], Context()));
        Assert.Contains("The runner is running, so --recovery would change its store under it: run `secret set` without --recovery", console.All);
        Assert.Equal(1, await router.RunAsync(["secret", "rotate-key", SecretNoun.RecoveryFlag], Context()));
        Assert.Contains("stop the runner, then run `secret rotate-key --recovery`", console.All);
        // a verb that opens the files is not run without the switch at all
        Assert.Equal(2, await router.RunAsync(["secret", "rewrap-keys"], Context()));
        Assert.Contains("secret rewrap-keys opens the runner's store files itself, so it runs only with --recovery while the runner is stopped.", console.All);
        Assert.Empty(opened);
    }

    [Fact]
    public async Task With_the_service_stopped_recovery_opens_the_files_and_a_call_says_the_service_does_not_run()
    {
        var (router, console, opened) = Make(new Running(new MemoryStore(), answers: false));
        console.IsInputRedirected = true;
        console.Stdin = "v\n";

        Assert.Equal(1, await router.RunAsync(["secret", "list"], Context()));
        Assert.Contains("The runner is not running.", console.All);
        Assert.Empty(opened);

        Assert.Equal(0, await router.RunAsync(["secret", "set", Name, SecretNoun.RecoveryFlag], Context()));
        Assert.Equal(["files"], opened);
        Assert.Equal(0, await router.RunAsync(["secret", "rewrap-keys", SecretNoun.RecoveryFlag], Context()));
    }
}
