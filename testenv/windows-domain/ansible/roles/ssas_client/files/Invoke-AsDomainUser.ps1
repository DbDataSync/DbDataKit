# Runs a command line with a domain user's credentials for everything it reaches over the network (what `runas /netonly` does), without that user
# needing any right to sign in on this machine: the process itself stays the caller. Analysis Services then sees the user, and a Kerberos ticket is
# asked for in that user's name. Dot-source this file, then:  Invoke-AsDomainUser -User ssas-reader -Domain LAB -Password $p -CommandLine '...'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class NetOnlyProcess
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb;
        public string lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessWithLogonW(string user, string domain, string password, int logonFlags, string application, string commandLine,
        int creationFlags, IntPtr environment, string currentDirectory, ref STARTUPINFO startup, out PROCESS_INFORMATION info);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr handle, out int code);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr handle, uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    const int LOGON_NETCREDENTIALS_ONLY = 2;
    const int CREATE_NO_WINDOW = 0x08000000;

    /// <summary>Runs the command line and returns its exit code; -1 when it ran longer than the timeout and was ended.</summary>
    public static int Run(string user, string domain, string password, string commandLine, string currentDirectory, int timeoutMilliseconds)
    {
        var startup = new STARTUPINFO();
        startup.cb = Marshal.SizeOf(startup);
        PROCESS_INFORMATION info;
        if (!CreateProcessWithLogonW(user, domain, password, LOGON_NETCREDENTIALS_ONLY, null, commandLine, CREATE_NO_WINDOW, IntPtr.Zero, currentDirectory, ref startup, out info))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            if (WaitForSingleObject(info.hProcess, (uint)timeoutMilliseconds) != 0) { TerminateProcess(info.hProcess, 1); return -1; }
            int code;
            GetExitCodeProcess(info.hProcess, out code);
            return code;
        }
        finally { CloseHandle(info.hProcess); CloseHandle(info.hThread); }
    }
}
'@

function Invoke-AsDomainUser {
    param(
        [Parameter(Mandatory = $true)] [string] $User,
        [Parameter(Mandatory = $true)] [string] $Domain,
        [Parameter(Mandatory = $true)] [string] $Password,
        [Parameter(Mandatory = $true)] [string] $CommandLine,
        [string] $WorkingDirectory = 'C:\lab\ssas',
        [int] $TimeoutSeconds = 600
    )
    [NetOnlyProcess]::Run($User, $Domain, $Password, $CommandLine, $WorkingDirectory, $TimeoutSeconds * 1000)
}
