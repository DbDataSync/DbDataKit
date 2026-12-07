using System.Text.Json.Nodes;
using DbDataKit.Containers.Spike;
using DbDataKit.Containers.Spike.Probe;

// The probe runs only inside Linux containers.
[assembly: System.Runtime.Versioning.SupportedOSPlatform("linux")]

// spike-probe <command> [options]: one check from inside a container, printed as JSON on standard output. README.md beside dbdatakit-spike lists
// the checks; each command here is one step of them.
//
//   inspect [--setuid]                        the container's account, capabilities, seccomp and AppArmor state, mounts, and what it may write
//   serve --name N [--http P] [--h2c P] [--socket PATH] [--key-file F]
//                                             an HTTP server: /health, /echo (with the front's signed header checked), /bytes?mb=N, and a
//                                             gRPC-framed stream at /spike.Stream/Pull (on the h2c port)
//   call (--url U | --unix PATH --path P)     one HTTP GET, its status and body
//   tcp HOST:PORT... [--send LINE]            TCP connections, and the first line each answers to LINE
//   dns [--name N]... [--srv N]...            A and AAAA records, and SRV records, through the container's resolver
//   files --dir D [--count N] [--size B]      small-file speed in a folder, and the folder's owner and mode
//   marker --dir D (--write TEXT | --read)    a file that shows whether a volume kept its data
//   hog [--step-mb N]                         takes memory until it is stopped
//   time                                      the container's clock
//   kerberos (check | sql | pg | http | ldap | as-user | negotiate-serve) ...   Kerberos.cs
//   relay (--socket PATH | --connect PATH)    a relay whose frames go over its standard input and output (Relay.cs)
//   run-task --socket S --in D --package D --out D [--mb N]
//                                             a sandboxed run's command in the host channel check (Relay.cs)
//   host-check [--out FILE]                   the host channel check (S25) under Docker, run on the machine, not in a container (DockerHost.cs)
if (args.Length == 0)
{
    Console.Error.WriteLine("usage: spike-probe <command> [options]; see Program.cs");
    return 2;
}

var options = Options.Parse(args, 1);
try
{
    switch (args[0])
    {
        case "inspect":
            Output.Write(Inspect.Run(options));
            return 0;
        case "serve":
            await EchoServer.RunAsync(options);
            return 0;
        case "call":
            {
                var result = await Calls.GetAsync(options);
                Output.Write(result);
                return result["ok"]!.GetValue<bool>() ? 0 : 1;
            }
        case "tcp":
            Output.Write(await Net.TcpAsync(options));
            return 0;
        case "dns":
            Output.Write(await Net.DnsAsync(options));
            return 0;
        case "files":
            Output.Write(Files.Bench(options));
            return 0;
        case "marker":
            Output.Write(Files.Marker(options));
            return 0;
        case "hog":
            Hog.Run(options);
            return 0;
        case "time":
            Output.Write(new JsonObject { ["utc"] = DateTimeOffset.UtcNow.ToString("O") });
            return 0;
        case "kerberos":
            return await Kerberos.RunAsync(options);
        case "relay":
            return await Relay.RunAsync(options);
        case "run-task":
            {
                var result = await RunTask.RunAsync(options);
                Output.Write(result);
                return result["ok"]!.GetValue<bool>() ? 0 : 1;
            }
        case "host-check":
            return await HostCheck.RunAsync(options);
        default:
            Console.Error.WriteLine($"spike-probe: no command '{args[0]}'");
            return 2;
    }
}
catch (Exception e)
{
    Output.Write(new JsonObject { ["ok"] = false, ["error"] = Output.Error(e) });
    return 1;
}
