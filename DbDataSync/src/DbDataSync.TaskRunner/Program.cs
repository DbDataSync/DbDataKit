using DbDataSync.TaskRunner.Runner;

// "--runner": started by a Runner as the task of a package; the Runner is Sync's only scheduler.
if (args is ["--runner", ..])
    return await RunnerEntry.RunAsync(args[1..]);

Console.Error.WriteLine("The Sync engine runs as a task of a Runner, which starts it with --runner for a published replication set.");
return 2;
