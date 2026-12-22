using Microsoft.Extensions.Logging;

namespace DbDataKit.Host.Tests;

/// <summary>The host's journal as the Windows service reads it from the host in its VM: each entry's level and text.</summary>
public sealed class HostJournalTests
{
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
