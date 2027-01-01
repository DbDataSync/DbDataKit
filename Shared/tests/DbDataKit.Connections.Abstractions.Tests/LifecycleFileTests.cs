using DbDataKit.Connections.Bindings;
using DbDataKit.Dialect;
using Xunit;

namespace DbDataKit.Connections.Abstractions.Tests;

public class LifecycleFileTests
{
    private const string Live = """
        schema: lifecycle/1
        name: default
        channels:
          live-eu: {kind: production}
          live-us: {kind: production}
          test-us: {kind: test, may_read: [live-us]}
          dev: {kind: development, may_read: [test-us, live-eu]}
        """;

    [Fact]
    public void A_lifecycle_with_two_production_channels_reads_and_writes_back_the_same()
    {
        var list = LifecycleFile.Parse(Live, "lifecycles/default.yaml");
        Assert.Equal(["live-eu", "live-us"], list.ProductionChannels);
        Assert.Equal(ReleaseChannelList.DefaultLifecycle, list.Lifecycle);
        Assert.Equal(ChannelKinds.Development, list.KindOf("dev"));
        Assert.Equal(["test-us", "live-eu"], list.Find("dev")!.MayRead);
        Assert.Equal("live-us", list.ReadsFrom("test-us"));
        Assert.Equal("live-eu", list.ReadsFrom("dev"));
        var again = LifecycleFile.Parse(LifecycleFile.Write(list), "lifecycles/default.yaml");
        Assert.Equal(list.ToString(), again.ToString());
        Assert.Equal(ReleaseChannelList.Default.ToString(), LifecycleFile.Parse(LifecycleFile.Write(ReleaseChannelList.Default), "x").ToString());
    }

    [Theory]
    [InlineData("schema: lifecycle/2\nname: default\nchannels:\n  prod: {kind: production}\n", "lifecycle/2")]
    [InlineData("schema: channels/1\nchannels:\n  prod: { production: true }\n", "channels/1")]
    [InlineData("schema: lifecycle/1\nname: default\nchannels:\n  prod: {kind: live}\n", "'live'")]
    [InlineData("schema: lifecycle/1\nname: default\nchannels:\n  prod: {kind: production, production: true}\n", "line 4")]
    [InlineData("schema: lifecycle/1\nname: default\nchannels:\n  prod: {kind: production}\n  dev: {}\n", "'dev' names no `kind`")]
    [InlineData("schema: lifecycle/1\nname: default\nchannels:\n  dev: {kind: development}\n", "production")]
    [InlineData("schema: lifecycle/1\nname: default\nchannels:\n  prod: {kind: production}\n  dev: {kind: development, may_read: [nowhere]}\n", "nowhere")]
    [InlineData("schema: lifecycle/1\nname: default\nchannels:\n  prod: {kind: production}\n  dev: {kind: development, may_read: prod}\n", "may_read")]
    [InlineData("schema: lifecycle/1\nname: eu\nchannels:\n  prod: {kind: production}\n", "'eu'")]
    [InlineData("name: default\nchannels:\n  prod: {kind: production}\n", "schema")]
    public void A_file_that_breaks_a_rule_fails_naming_the_file_and_what_is_wrong(string text, string named)
    {
        var ex = Assert.Throws<ReleaseChannelListException>(() => LifecycleFile.Parse(text, "servers/r-1/lifecycles/default.yaml"));
        Assert.Contains("lifecycles/default.yaml", ex.Message, StringComparison.Ordinal);
        Assert.Contains(named, ex.Message, StringComparison.Ordinal);
        Assert.NotNull(LifecycleFile.Check(text, "lifecycles/default.yaml"));
    }

    [Fact]
    public void A_folder_with_no_file_has_a_new_installs_lifecycle_and_a_changed_file_is_read_again()
    {
        var folder = Directory.CreateTempSubdirectory("lifecycle-").FullName;
        try
        {
            var source = new LifecycleSource(folder);
            Assert.Equal(ReleaseChannelList.Default.ToString(), source.Current.ToString());
            Directory.CreateDirectory(Path.Combine(folder, LifecycleFile.Folder));
            File.WriteAllText(LifecycleFile.PathIn(folder), Live);
            Assert.True(source.Current.IsProduction("live-us"));
            File.WriteAllText(LifecycleFile.PathIn(folder), "schema: lifecycle/1\nname: default\nchannels:\n  dev: {kind: development}\n");
            Assert.Throws<ReleaseChannelListException>(() => source.Current);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void The_channels_list_of_an_earlier_release_is_refused_naming_it_and_the_lifecycle_file()
    {
        var folder = Directory.CreateTempSubdirectory("lifecycle-").FullName;
        try
        {
            var source = new LifecycleSource(folder);
            File.WriteAllText(Path.Combine(folder, LifecycleFile.RetiredFileName), "schema: channels/1\nchannels:\n  prod: { production: true }\n");
            var ex = Assert.Throws<ReleaseChannelListException>(() => LifecycleFile.Read(folder));
            Assert.Contains("channels.yaml", ex.Message, StringComparison.Ordinal);
            Assert.Contains(LifecycleFile.FileName, ex.Message, StringComparison.Ordinal);
            Assert.Throws<ReleaseChannelListException>(() => source.Current);
            File.Delete(Path.Combine(folder, LifecycleFile.RetiredFileName));
            Assert.Equal(ReleaseChannelList.Default.ToString(), source.Current.ToString());
            // a second lifecycle cannot be used while an install has one
            Directory.CreateDirectory(Path.Combine(folder, LifecycleFile.Folder));
            File.WriteAllText(Path.Combine(folder, LifecycleFile.Folder, "eu.yaml"), Live);
            Assert.Contains("eu.yaml", Assert.Throws<ReleaseChannelListException>(() => source.Current).Message, StringComparison.Ordinal);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void The_example_of_the_format_reads()
    {
        // the example the formats list names, beside this file in the repository
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        string Example(DirectoryInfo at) => Path.Combine(at.FullName, "Shared", "tests", "DbDataKit.Connections.Abstractions.Tests", "lifecycle-example.yaml");
        while (folder is not null && !File.Exists(Example(folder))) folder = folder.Parent;
        Assert.NotNull(folder);
        var example = Example(folder!);
        var list = LifecycleFile.Parse(File.ReadAllText(example), example);
        Assert.Equal(["live-eu", "live-us"], list.ProductionChannels);
        Assert.Equal("live-us", list.ReadsFrom("test-us"));
    }
}
