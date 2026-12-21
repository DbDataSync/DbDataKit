using DbDataKit.Containers.Spike;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting.WindowsServices;

// dbdatakit-spike <mode> [options]; README.md beside spike.ps1 says how the owner runs the spike.
//
//   serve [--data DIR]                    the spike's service (spike.ps1 install registers it as DbDataKitSpike under NT SERVICE\DbDataKitSpike);
//                                         run from a console, it is the same program without the service manager
//   control <check> [--arg k=v]... [--password-stdin] [--data DIR]
//                                         asks the running service for a check and prints its record; also control status, soak-on,
//                                         soak-off and remove
//   client front --server NAME [--source local|remote] [--mb N] [--out DIR]
//                                         the checks through the front and to the published ports (S15 to S18)
//   session-flags create|open NAME STORAGE FLAGS [--hold] [--terminate]
//                                         a lab probe of the session flags wslc's session manager takes (SessionFlagsProbe.cs)
//   client negotiate --url URL [--out DIR]
//                                         a sign-in to the container's Negotiate endpoint (S21)
if (args.Length == 0)
{
    Console.Error.WriteLine("usage: dbdatakit-spike serve | control <check> | client front | client negotiate; see Program.cs");
    return 2;
}

var options = Options.Parse(args, args[0] is "control" or "client" ? 2 : 1);
switch (args[0])
{
    case "serve":
        {
            var settings = SpikeSettings.Load(options.Get("data") ?? Program.DefaultData);
            var app = Front.Build(settings, WindowsServiceHelpers.IsWindowsService());
            await app.RunAsync();
            return 0;
        }
    case "control" when args.Length > 1:
        return await ControlClient.RunAsync(args[1], options);
    case "session-flags":
        return SessionFlagsProbe.Run(args);
    case "client" when args.Length > 1 && args[1] == "front":
        return await Client.FrontAsync(options);
    case "client" when args.Length > 1 && args[1] == "piece":
        return await Client.PieceAsync(options);
    case "client" when args.Length > 1 && args[1] == "negotiate":
        return await Client.NegotiateAsync(options);
    default:
        Console.Error.WriteLine($"dbdatakit-spike: no mode '{string.Join(' ', args.Take(2))}'");
        return 2;
}

/// <summary>The program's defaults.</summary>
public partial class Program
{
    /// <summary>The data folder spike.ps1 installs into.</summary>
    public const string DefaultData = @"C:\ProgramData\DbDataKitSpike";
}
