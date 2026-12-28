using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Hosting.Local;
using DbDataKit.Operations;

namespace DbDataKit.Hosting.Local.Tests;

/// <summary>A service answers operations by name on its local channel, as its account with every role, and a command that finds nothing there says so.</summary>
public sealed class LocalOperationChannelTests : IDisposable
{
    private readonly string _volume = Path.Combine(Path.GetTempPath(), "dbdata-ops-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose() { try { Directory.Delete(_volume, true); } catch (IOException) { } }

    public sealed record NoteInput(string Title);

    public sealed record Note(string Title, string By);

    private static Operation<NoteInput, Note> Add => new("note", "add", "Adds a note", EffectClass.RepoFilesOnly,
        (caller, input, _) => input.Title == "no" ? throw new OperationFailedException("Not that one.") : Task.FromResult(new Note(input.Title, caller.Person)))
    { Text = note => $"added {note.Title}" };

    [Fact]
    public async Task A_running_service_answers_its_operations_as_its_own_account_and_says_which_it_has()
    {
        var options = LocalOperationChannel.InVolume("dbdatakit-test", _volume);
        var handler = new OperationMessageHandler(LocalOperationChannel.Caller());
        handler.Serve([Add], new OperationPipeline());
        await using var server = LocalOperationChannel.Serve(options, handler);
        var client = new LocalOperationClient(options, "test service");

        Assert.True(await client.AnswersAsync(TestContext.Current.CancellationToken));
        var added = await client.CallAsync("note add", new JsonObject { ["title"] = "first" }, TestContext.Current.CancellationToken);
        Assert.True(added.Ok);
        Assert.Equal("added first", added.Text);
        Assert.Equal(Environment.UserName, (string?)added.Output!["by"]);

        var failed = await client.CallAsync("note add", new JsonObject { ["title"] = "no" }, TestContext.Current.CancellationToken);
        Assert.Equal(OperationErrorKinds.Failed, failed.Error!.Kind);
        Assert.Equal("Not that one.", failed.Error.Message);

        var unknown = await client.CallAsync("note remove", [], TestContext.Current.CancellationToken);
        Assert.Equal(OperationErrorKinds.Input, unknown.Error!.Kind);
        Assert.Equal("This service does not answer 'note remove' on this channel; it answers note add.", unknown.Error.Message);
    }

    [Fact]
    public async Task The_socket_is_in_the_services_volume_and_two_volumes_have_two_channels()
    {
        var one = LocalOperationChannel.InVolume("dbdatakit-test", _volume);
        var two = LocalOperationChannel.InVolume("dbdatakit-test", Path.Combine(_volume, "other"));
        Assert.NotEqual(one.Name, two.Name);
        if (OperatingSystem.IsWindows()) return;
        Assert.Equal(Path.Combine(_volume, "run", "local", "channel.sock"), one.Endpoint);
        // the volume's run folder, made by the channel, is the account's alone, as the service's other sockets there need
        var handler = new OperationMessageHandler(LocalOperationChannel.Caller());
        await using (LocalOperationChannel.Serve(one, handler))
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.Combine(_volume, "run")));
        // a volume whose socket path would not fit a Unix socket address keeps its channel in the account's runtime folder, under the same name
        var deep = LocalOperationChannel.InVolume("dbdatakit-test", Path.Combine(_volume, new string('v', 120)));
        Assert.DoesNotContain(new string('v', 120), deep.Endpoint);
        Assert.Contains(deep.Name, deep.Endpoint);
    }

    [Fact]
    public async Task A_service_that_does_not_run_is_named_and_the_way_to_change_its_files_is_given()
    {
        var options = LocalOperationChannel.InVolume("dbdatakit-test", _volume);
        var client = new LocalOperationClient(options, "runner", TimeSpan.FromMilliseconds(300));

        Assert.False(await client.AnswersAsync(TestContext.Current.CancellationToken));
        var stopped = await Assert.ThrowsAsync<OperationChannelUnavailableException>(() => client.CallAsync("note add", [], TestContext.Current.CancellationToken));
        Assert.StartsWith("The runner is not running: nothing answered on its local channel", stopped.Message);
        Assert.Contains("--recovery", stopped.Message);
    }

    [Fact]
    public async Task A_service_that_is_starting_is_waited_for()
    {
        var options = LocalOperationChannel.InVolume("dbdatakit-test", _volume);
        var handler = new OperationMessageHandler(LocalOperationChannel.Caller());
        handler.Serve([Add], new OperationPipeline());
        var client = new LocalOperationClient(options, "runner", TimeSpan.FromSeconds(20));

        var call = client.CallAsync("note add", new JsonObject { ["title"] = "late" }, TestContext.Current.CancellationToken);
        // on purpose: the service starts after the command has found nothing on the channel at least once
        await Task.Delay(500, TestContext.Current.CancellationToken);
        await using var server = LocalOperationChannel.Serve(options, handler);

        Assert.Equal("added late", (await call).Text);
    }
}
