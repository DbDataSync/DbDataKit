using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DbDataKit.Containers.Spike;

/// <summary>
/// Tries the session flags that wslc's session manager takes and its public SDK never passes (<c>WSLCSessionFlagsPersistent</c> = 1: the session
/// stays active after its COM reference is released; <c>WSLCSessionFlagsOpenExisting</c> = 2: open the session when its name is in use). It calls
/// wslc's compatibility interface <c>IWSLCCompatSessionManager.CreateSession</c> directly, with the interface and structure layouts of
/// <c>src/windows/service/inc/WSLCCompat.idl</c> in microsoft/WSL (the same on 3.0.5 and 3.1.0), and only as far as the lab's question needs:
/// <c>session-flags create|open &lt;name&gt; &lt;storage&gt; &lt;flags&gt; [--hold]</c>. Run from a lab session, never by the service.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public static class SessionFlagsProbe
{
    private const int StatusPending = 0x102;

    [StructLayout(LayoutKind.Sequential)]
    private struct Version
    {
        public uint Major, Minor, Revision;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SessionSettings
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string DisplayName;
        [MarshalAs(UnmanagedType.LPWStr)] public string StoragePath;
        public ulong MaximumStorageSizeMb;
        public uint CpuCount;
        public uint MemoryMb;
        public uint BootTimeoutMs;
        public int NetworkingMode;
        public int FeatureFlags;
        public int DmesgHandleType;
        public IntPtr DmesgHandle;
        public int StorageFlags;
        public IntPtr RootVhdOverride;
        public IntPtr RootVhdTypeOverride;
    }

    [ComImport, Guid("279F2047-DA35-45A3-B671-AFD2302D5D16"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionManager
    {
        [PreserveSig] int GetVersion(out Version version);
        [PreserveSig] int IsClientVersionSupported(ref Version client, out int supported);
        [PreserveSig] int CreateSession(ref SessionSettings settings, int flags, IntPtr warnings, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    // only the methods up to Terminate and GetTerminationEvent are named; the vtable order is what matters
    [ComImport, Guid("DD7B2EF9-AA01-4F21-8A3A-29D394CBB579"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISession
    {
        [PreserveSig] int PullImage();
        [PreserveSig] int LoadImage();
        [PreserveSig] int ImportImage();
        [PreserveSig] int ListImages();
        [PreserveSig] int DeleteImage();
        [PreserveSig] int TagImage();
        [PreserveSig] int CreateContainer();
        [PreserveSig] int OpenContainer([MarshalAs(UnmanagedType.LPStr)] string nameOrId, [MarshalAs(UnmanagedType.IUnknown)] out object container);
        [PreserveSig] int Terminate();
        [PreserveSig] int GetTerminationEvent(out IntPtr handle);
    }

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("ole32.dll")]
    private static extern int CoSetProxyBlanket(IntPtr proxy, uint authnService, uint authzService, IntPtr serverPrincipal, uint authnLevel,
        uint impersonationLevel, IntPtr authInfo, uint capabilities);

    // wslc's SDK allows the service to impersonate the caller before it calls a session manager or a session
    private static void AllowImpersonation(object proxy, Type contract)
    {
        var unknown = Marshal.GetComInterfaceForObject(proxy, contract);
        try
        {
            var hr = CoSetProxyBlanket(unknown, 0xFFFFFFFF, 0xFFFFFFFF, new IntPtr(-1), 0, 3, new IntPtr(-1), 0);
            if (hr < 0) Console.WriteLine($"CoSetProxyBlanket = 0x{hr:X8}");
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    private static string Arg(string[] args, string name, string fallback) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;

    public static int Run(string[] args)
    {
        if (args.Length < 5)
        {
            Console.Error.WriteLine("usage: dbdatakit-spike session-flags create|open <name> <storage> <flags> [--hold] [--terminate]");
            return 2;
        }
        var mode = args[1];
        var flags = int.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture);
        var type = Type.GetTypeFromCLSID(new Guid("a9b7a1b9-0671-405c-95f1-e0612cb4ce8f"))!;
        var manager = (ISessionManager)Activator.CreateInstance(type)!;
        AllowImpersonation(manager, typeof(ISessionManager));
        var version = new Version { Major = 3, Minor = 1, Revision = 0 };
        manager.GetVersion(out var runtime);
        Console.WriteLine($"wslc runtime {runtime.Major}.{runtime.Minor}.{runtime.Revision}");
        manager.IsClientVersionSupported(ref version, out var supported);
        Directory.CreateDirectory(args[3]);
        var settings = new SessionSettings
        {
            DisplayName = args[2],
            StoragePath = args[3],
            MaximumStorageSizeMb = ulong.Parse(Arg(args, "--storage-mb", "4096"), System.Globalization.CultureInfo.InvariantCulture),
            CpuCount = 2,
            MemoryMb = uint.Parse(Arg(args, "--memory-mb", "2048"), System.Globalization.CultureInfo.InvariantCulture),
            BootTimeoutMs = uint.Parse(Arg(args, "--boot-ms", "30000"), System.Globalization.CultureInfo.InvariantCulture),
            NetworkingMode = 2,
            FeatureFlags = 1 | 8,
        };
        var watch = Stopwatch.StartNew();
        var hr = manager.CreateSession(ref settings, flags, IntPtr.Zero, out var created);
        Console.WriteLine($"{mode}: CreateSession(flags {flags}) = 0x{hr:X8} in {watch.ElapsedMilliseconds} ms (client supported: {supported})");
        if (hr < 0) return 1;
        AllowImpersonation(created, typeof(ISession));
        var session = (ISession)created;
        var open = session.OpenContainer("no-such-container", out _);
        Console.WriteLine($"{mode}: OpenContainer of a name that does not exist = 0x{open:X8} (0x80040603 means the session answered)");
        if (session.GetTerminationEvent(out var ended) >= 0)
            Console.WriteLine($"{mode}: the session {(WaitForSingleObject(ended, 0) == 0 ? "has terminated" : "is running")}");
        if (args.Contains("--hold"))
        {
            Console.WriteLine($"{mode}: holding the session; process {Environment.ProcessId}");
            Thread.Sleep(Timeout.Infinite);
        }
        if (args.Contains("--terminate"))
        {
            watch.Restart();
            Console.WriteLine($"{mode}: Terminate = 0x{session.Terminate():X8} in {watch.ElapsedMilliseconds} ms");
        }
        return 0;
    }
}
