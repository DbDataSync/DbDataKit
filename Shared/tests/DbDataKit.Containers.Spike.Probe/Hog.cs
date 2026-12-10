using System.Diagnostics;

namespace DbDataKit.Containers.Spike.Probe;

/// <summary>
/// Takes memory until something stops it: blocks of <c>--step-mb</c> MiB, every page written so the memory is really used, kept until the process
/// ends. It prints a line per block to standard output, so the last line says how far it got before the kernel stopped it.
/// </summary>
internal static class Hog
{
    public static void Run(Options options)
    {
        var step = options.Int("step-mb", 64);
        var limit = options.Int("max-mb", int.MaxValue);
        var held = new List<byte[]>();
        var watch = Stopwatch.StartNew();
        for (var total = 0; total < limit; total += step)
        {
            byte[] block;
            try
            {
                block = GC.AllocateUninitializedArray<byte>(step << 20);
            }
            catch (OutOfMemoryException)
            {
                Console.Out.WriteLine($"{{\"heldMb\":{total},\"ms\":{watch.ElapsedMilliseconds},\"note\":\".NET refused more memory\"}}");
                Console.Out.Flush();
                Thread.Sleep(Timeout.Infinite);
                return;
            }
            for (var page = 0; page < block.Length; page += 4096) block[page] = 1;
            held.Add(block);
            Console.Out.WriteLine($"{{\"heldMb\":{total + step},\"ms\":{watch.ElapsedMilliseconds}}}");
            Console.Out.Flush();
        }
        Thread.Sleep(Timeout.Infinite);
    }
}
