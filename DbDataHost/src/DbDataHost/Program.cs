using DbDataHost;

// on Windows, started by the service manager as the service DbDataKit: the same command, hosted so the service manager can stop it
if (OperatingSystem.IsWindows() && Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService())
    return await WindowsServiceHost.RunAsync(args);

using var stop = new CancellationTokenSource();
// systemd stops the service with SIGTERM; the host stops watching and leaves the service containers running, so a host that starts again adopts them
using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, context =>
{
    context.Cancel = true;
    stop.Cancel();
});
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};
return await HostProgram.RunAsync(args, Console.Out, Console.Error, stop.Token);
