using Xunit;

namespace DbDataKit.Config.Git.Tests;

/// <summary>The instances of a group following the configuration folder the console sent to one of them, through the group's shared settings.</summary>
public sealed class GroupConfigCopyTests : IDisposable
{
    private const string Commit1 = "1111111111111111111111111111111111111111";
    private const string Commit2 = "2222222222222222222222222222222222222222";

    private readonly string first = Directory.CreateTempSubdirectory("dbdata-group-a-").FullName;
    private readonly string second = Directory.CreateTempSubdirectory("dbdata-group-b-").FullName;
    private readonly Dictionary<string, string> settings = new(StringComparer.Ordinal);

    public void Dispose()
    {
        foreach (var folder in new[] { first, second })
            try { Directory.Delete(folder, true); }
            catch (IOException) { }
    }

    // the group's settings as the state keeps them: a write names the value it replaces (null: only when there is none) and answers the value stored
    private string? Get(string name) => settings.GetValueOrDefault(name);

    private string Put(string name, string value, string? expected)
    {
        if (settings.GetValueOrDefault(name) == expected) settings[name] = value;
        return settings[name];
    }

    private GroupConfigCopy Instance(string folder, string name, Func<string, string, string>? adjust = null, Action? applied = null) =>
        new(new LocalConfigCopy(folder, [""]), Get, Put, name, adjust: adjust, applied: applied);

    private static Dictionary<string, string> Sent(params (string Path, string Text)[] files) => files.ToDictionary(f => f.Path, f => f.Text, StringComparer.Ordinal);

    private static void Send(GroupConfigCopy to, string commit, Dictionary<string, string> sent, bool force = false)
    {
        var digest = LocalConfigCopy.Digest(sent);
        var held = to.Copy.Apply(commit, digest, to.Copy.Status().LocalDigest, sent, "console", adjust: to.Adjust);
        to.Share(held, sent, force);
    }

    [Fact]
    public void Every_instance_takes_the_part_the_console_sent_to_one_and_the_group_lists_both_on_the_new_commit()
    {
        var reloaded = 0;
        var a = Instance(first, "machine-a");
        var b = Instance(second, "machine-b", applied: () => reloaded++);
        var sent = Sent(("connections/erp.yaml", "name: erp\n"));

        Send(a, Commit1, sent);
        Assert.Null(b.Follow());

        Assert.Equal("name: erp\n", File.ReadAllText(Path.Combine(second, "connections", "erp.yaml")));
        Assert.Equal(1, reloaded);
        Assert.Equal(LocalConfigCopy.Digest(sent), a.SharedDigest());
        var listed = a.Instances();
        Assert.Equal(["machine-a", "machine-b"], listed.Select(i => i.Name));
        Assert.All(listed, i => Assert.Equal((Commit1, LocalConfigCopy.Digest(sent), (string?)null), (i.Commit, i.Digest, i.Problem)));

        // a look that finds nothing new takes nothing
        Assert.Null(b.Follow());
        Assert.Equal(1, reloaded);

        Send(a, Commit2, Sent(("connections/erp.yaml", "name: erp\nport: 1\n")));
        Assert.Null(b.Follow());
        Assert.All(b.Instances(), i => Assert.Equal(Commit2, i.Commit));
    }

    [Fact]
    public void An_instance_with_a_file_changed_by_hand_is_in_conflict_keeps_it_and_takes_the_part_only_when_the_consoles_version_is_kept()
    {
        var a = Instance(first, "machine-a");
        var b = Instance(second, "machine-b");
        Send(a, Commit1, Sent(("server.yaml", "port: 1\n")));
        b.Follow();
        File.WriteAllText(Path.Combine(second, "server.yaml"), "port: 2\n");

        Send(a, Commit2, Sent(("server.yaml", "port: 3\n")));
        var why = b.Follow();

        Assert.Contains("machine-b is in conflict with its group: server.yaml changed on its machine since commit 1111111", why);
        Assert.Contains("the group holds commit 2222222", why);
        Assert.Equal("port: 2\n", File.ReadAllText(Path.Combine(second, "server.yaml")));
        var listed = a.Instances().Single(i => i.Name == "machine-b");
        Assert.Equal(Commit1, listed.Commit);
        Assert.Equal(why, listed.Problem);

        // a person keeps the console's version: the folder is shared with force, and the instance takes it over its own file
        Send(a, Commit2, Sent(("server.yaml", "port: 3\n")), force: true);
        Assert.Null(b.Follow());
        Assert.Equal("port: 3\n", File.ReadAllText(Path.Combine(second, "server.yaml")));
        Assert.Null(a.Instances().Single(i => i.Name == "machine-b").Problem);
    }

    [Fact]
    public void An_instance_that_never_held_a_part_takes_the_groups_over_the_files_it_started_with()
    {
        File.WriteAllText(Path.Combine(second, "server.yaml"), "port: 9\n");
        var a = Instance(first, "machine-a");
        var b = Instance(second, "machine-b");

        Send(a, Commit1, Sent(("server.yaml", "port: 1\n")));

        Assert.Null(b.Follow());
        Assert.Equal("port: 1\n", File.ReadAllText(Path.Combine(second, "server.yaml")));
    }

    [Fact]
    public void Why_the_console_holds_the_server_back_is_in_its_read_and_its_report_until_a_part_comes()
    {
        var a = Instance(first, "machine-a");
        Send(a, Commit1, Sent(("server.yaml", "port: 1\n")));

        Assert.True(a.Copy.Report("conflict in server.yaml"));
        Assert.False(a.Copy.Report("conflict in server.yaml"));

        Assert.Equal("conflict in server.yaml", a.Follow());
        Assert.Equal("conflict in server.yaml", (string?)ConfigCopyApi.Read(a.Copy, a)["problem"]);
        Assert.Equal("conflict in server.yaml", a.Instances().Single().Problem);
        Send(a, Commit2, Sent(("server.yaml", "port: 2\n")));
        Assert.Null(a.Copy.Status().Problem);
        Assert.Null(a.Follow());
    }

    [Fact]
    public void A_file_that_differs_on_each_machine_is_written_as_this_instance_has_it_and_the_instance_still_holds_the_groups_commit()
    {
        var a = Instance(first, "machine-a");
        var b = Instance(second, "machine-b", adjust: (path, text) => path == "server.yaml" ? text.Replace("host-a", "host-b", StringComparison.Ordinal) : text);
        var sent = Sent(("server.yaml", "listen: https://host-a:5443\n"));

        Send(a, Commit1, sent);
        Assert.Null(b.Follow());

        Assert.Equal("listen: https://host-b:5443\n", File.ReadAllText(Path.Combine(second, "server.yaml")));
        var status = b.Copy.Status();
        Assert.Equal(LocalConfigCopy.Digest(sent), status.Held!.Digest);
        Assert.Empty(status.Unrecorded);
        Assert.Null(b.Follow());
    }

    [Fact]
    public void An_instance_that_stopped_reporting_a_day_ago_is_no_longer_listed()
    {
        var clock = new ManualClock(DateTimeOffset.Parse("2026-12-16T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var a = new GroupConfigCopy(new LocalConfigCopy(first, [""]), Get, Put, "machine-a", clock: clock);
        var b = new GroupConfigCopy(new LocalConfigCopy(second, [""]), Get, Put, "machine-b", clock: clock);
        Send(a, Commit1, Sent(("server.yaml", "port: 1\n")));
        b.Follow();

        clock.Now += GroupConfigCopy.Forgotten + TimeSpan.FromMinutes(1);
        a.Follow();

        Assert.Equal(["machine-a"], a.Instances().Select(i => i.Name));
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
