using System.Reflection;
using System.Runtime.InteropServices;
using DbDataKit.Hosting.Children;
using DbDataKit.Jobs;
using DbDataKit.Runner.Protocol;
using Grpc.Core;

namespace DbDataKit.Runner.EngineHost;

/// <summary>The job a task host runs for a task, and how it runs it.</summary>
/// <param name="Job">The job class.</param>
/// <param name="Options">The options of the run; <see cref="RemoteRunOptions.AnyTaskName"/> is set when one class serves tasks of many names.</param>
public sealed record TaskHostJob(Type Job, RemoteRunOptions Options);

/// <summary>
/// One run of one task in a process the runner started: the stop signals, the watch on the parent (a child never outlives its runner), the endpoint and token from the environment, the job for the task, the run through
/// <see cref="RemoteJobHost"/>, and the exit code (<see cref="TaskHostExitCodes"/>). The Runner's task host and the program of each runtime package run through it, so they end and fail the same way.
/// </summary>
public static class TaskHostRun
{
    /// <summary>
    /// Runs the task the environment names. <paramref name="program"/> starts each line written to standard error. <paramref name="jobFor"/> answers the job for the task's name; it throws
    /// <see cref="InvalidOperationException"/>, <see cref="BadImageFormatException"/>, <see cref="FileLoadException"/>, <see cref="FileNotFoundException"/> or <see cref="ReflectionTypeLoadException"/> when it has none.
    /// <paramref name="ended"/> is called with the result after the end message was sent.
    /// </summary>
    public static async Task<int> RunAsync(string program, Func<string, TaskHostJob> jobFor, Action<RunResult>? ended = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(program);
        ArgumentNullException.ThrowIfNull(jobFor);
        using var cancel = new CancellationTokenSource();
        using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            TryCancel(cancel);
        });
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            TryCancel(cancel);
        };

        var parentPid = int.TryParse(Environment.GetEnvironmentVariable(ChildEnvironment.ParentPidVariable), out var pid) ? pid : 0;
        var parentStart = long.TryParse(Environment.GetEnvironmentVariable(ChildEnvironment.ParentStartVariable), out var ticks) ? ticks : 0;
        _ = ParentDeathMonitor.Start(parentPid, parentStart, () =>
        {
            Console.Error.WriteLine($"{program}: the runner (pid {parentPid}) is gone; stopping.");
            Environment.Exit(TaskHostExitCodes.ParentGone);
        }, cancel.Token);

        RunnerEndpoint endpoint;
        string token;
        try
        {
            (endpoint, token) = RunnerEndpoint.FromEnvironment();
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return Fail(program, TaskHostExitCodes.BadEnvironment, ex.Message);
        }

        var taskName = Environment.GetEnvironmentVariable(RunnerProtocolNames.TaskVariable);
        if (string.IsNullOrWhiteSpace(taskName))
            return Fail(program, TaskHostExitCodes.BadEnvironment, $"{RunnerProtocolNames.TaskVariable} is not set: the runner names the task a task host runs.");

        TaskHostJob job;
        try
        {
            job = jobFor(taskName);
        }
        catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or FileNotFoundException or ReflectionTypeLoadException or InvalidOperationException)
        {
            return Fail(program, TaskHostExitCodes.PackageFailure, $"No job could be found for the task '{taskName}': {Describe(ex)}");
        }

        try
        {
            var result = await RemoteJobHost.RunAsync(job.Job, endpoint, token, cancel.Token, job.Options).ConfigureAwait(false);
            ended?.Invoke(result);
            return TaskHostExitCodes.Ended;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return Fail(program, TaskHostExitCodes.Stopped, "The task host was asked to stop before the run ended.");
        }
        catch (Exception ex) when (ex is RunnerProtocolException or IOException or RpcException or ArgumentException)
        {
            return Fail(program, TaskHostExitCodes.RunnerFailure, $"The run could not be carried out against the runner at {endpoint}: {ex.Message}");
        }
        catch (Exception ex)
        {
            // the exception's text can hold a value: the runner keeps its detail with the run and shows the words and the id
            return FailWithDetail(TaskHostExitCodes.HostFailure, ex, $"the task host, running the task '{taskName}'");
        }
    }

    /// <summary>
    /// Ends with <paramref name="code"/> after telling the runner the failure's detail on standard error (<see cref="RunnerProtocolNames.FailureLinePrefix"/>),
    /// redacted with what this process knows. Design: docs/error-handling.md#who-reads-a-failures-detail
    /// </summary>
    [DbDataKit.Failures.FailureEdge("the task process, before it exits")]
    private static int FailWithDetail(int code, Exception exception, string where)
    {
        var detail = DbDataKit.Failures.FailureLog.Detail(exception, where);
        Console.Error.WriteLine(RunnerProtocolNames.FailureLinePrefix + DbDataKit.Failures.FailureDetailJson.Write(detail));
        return code;
    }

    private static string Describe(Exception ex) => ex is ReflectionTypeLoadException { LoaderExceptions: { Length: > 0 } inner }
        ? string.Join("; ", inner.Where(e => e is not null).Select(e => e!.Message).Distinct())
        : ex.Message;

    private static void TryCancel(CancellationTokenSource source)
    {
        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // the run is over
        }
    }

    private static int Fail(string program, int code, string message)
    {
        Console.Error.WriteLine($"{program}: {message}");
        return code;
    }
}
