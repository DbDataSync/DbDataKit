using Microsoft.Extensions.Logging;

namespace DbDataKit.Host.Tests;

/// <summary>The host's journal as the Windows service reads it from the host in its VM: the words that follow it, and each entry's level and text.</summary>
public sealed class HostJournalTests
{
    [Fact]
    public void The_journal_is_followed_from_a_cursor_from_the_boot_or_from_now()
    {
        Assert.Equal(["--unit", "dbdatakit.service", "--follow", "--output", "json", "--output-fields", "PRIORITY,MESSAGE", "--after-cursor", "s=1;i=2"],
            HostJournal.Arguments(boot: true, after: "s=1;i=2"));
        Assert.Equal(["--boot", "--lines", "all"], HostJournal.Arguments(boot: true, after: null).TakeLast(3));
        Assert.Equal(["--lines", "0"], HostJournal.Arguments(boot: false, after: null).TakeLast(2));
    }

    [Fact]
    public void Each_entry_keeps_its_level_its_text_and_its_cursor()
    {
        var crash = HostJournal.Parse("""{"__CURSOR":"s=a;i=9","PRIORITY":"4","MESSAGE":"DbDataKit.Host.ServiceHost[0] The runner's container dbdatakit-runner stopped (exit code 137); the host starts it again."}""");
        Assert.Equal(new HostJournalEntry(LogLevel.Warning, "DbDataKit.Host.ServiceHost[0] The runner's container dbdatakit-runner stopped (exit code 137); the host starts it again.", "s=a;i=9"), crash);
        Assert.Equal(LogLevel.Information, HostJournal.Parse("""{"MESSAGE":"started"}""")!.Level);
        Assert.Equal(LogLevel.Error, HostJournal.Parse("""{"PRIORITY":"3","MESSAGE":"failed"}""")!.Level);
        // the journal keeps text that is not UTF-8 as a list of bytes
        Assert.Equal("ok", HostJournal.Parse("""{"PRIORITY":"6","MESSAGE":[111,107]}""")!.Message);
        Assert.Null(HostJournal.Parse("-- No entries --"));
        Assert.Null(HostJournal.Parse("""{"PRIORITY":"6"}"""));
    }
}
