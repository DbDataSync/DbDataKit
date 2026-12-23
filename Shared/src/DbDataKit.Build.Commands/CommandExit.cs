namespace DbDataKit.Build.Commands;

/// <summary>The exit codes of Build's commands, the same in the command line and when a host runs a command in process: 0 done, 1 findings, 2 used wrongly, 3 not built yet, 4 another run holds the lock, 70 the tool failed.</summary>
public static class CommandExit
{
    public const int Ok = 0, Findings = 1, Usage = 2, NotImplemented = 3, Busy = 4, Internal = 70;
}
