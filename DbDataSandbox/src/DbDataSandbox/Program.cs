using DbDataSandbox;

using var stop = new CancellationTokenSource();
// systemd stops the service with SIGTERM; the open runs are closed and their folders deleted before the program ends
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
return await SandboxProgram.RunAsync(args, Console.Out, Console.Error, stop.Token);
