namespace DbDataKit.VmKeeper.Tests;

/// <summary>
/// The guest's vsock listener stops when it is disposed, as <c>dbdatakit channel listen</c> does at the SIGTERM of the guest's shutdown: Linux's
/// vsock does not end an accept that waits on another thread at a shutdown or a close of the listening socket, and a listener that kept waiting
/// held the guest's shutdown until systemd's stop timeout.
/// </summary>
public sealed class VsockListenerTests
{
    [Fact]
    public async Task A_wait_for_a_connection_ends_when_the_listener_is_disposed()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the channel's guest end runs in a Linux VM");
        var listener = new VsockListener(17870);
        var accepting = listener.AcceptAsync(TestContext.Current.CancellationToken);
        // on purpose: the wait has not ended on its own within this short time; no event says it never will
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.False(accepting.IsCompleted);

        listener.Dispose();

        var ended = await Task.WhenAny(accepting, Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Same(accepting, ended);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => accepting);
    }
}
