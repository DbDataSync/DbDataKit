using System.Runtime.CompilerServices;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The tests start consoles, identity homes and fake servers in the test process, many classes at once, and the code under test reads and writes its
/// state with blocking calls. The thread pool starts with one thread per core and adds more slowly, so on a two-core CI runner a request could wait
/// for a thread for longer than the 10 s its caller allows: a sign-in's call to the home's token endpoint took 11 s on Windows, and a relay test that
/// should take a second took 18 s. With the state on PostgreSQL each blocking call waits longer than it did on a SQLite file, and on Windows, where
/// PostgreSQL starts a process for every new connection, longer still; with 64 threads a console's five-second check of a fake server went unanswered there.
/// A generous minimum keeps the servers of one test answering while the others block.
/// </summary>
internal static class TestProcess
{
    [ModuleInitializer]
    internal static void RaiseThreadPoolMinimum() => ThreadPool.SetMinThreads(192, 192);
}
