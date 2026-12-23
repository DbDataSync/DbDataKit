using DbDataKit.Failures;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Hosting;

/// <summary>
/// A request that ends in an exception: its detail is made (<see cref="FailureDetail.From"/>), kept in the process's store and written to the
/// log with its id, and the caller gets a 500 whose body holds the classified words and the id (<c>{"error": "... (failure 7f3a...)",
/// "failure": "7f3a..."}</c>), which they can give an administrator. A request the caller gave up on, one the server could not read
/// (<see cref="BadHttpRequestException"/>) and one whose answer has started go on as before; the last is still kept and logged.
/// Design: docs/error-handling.md#error-handling
/// </summary>
public sealed class FailureDetailMiddleware(RequestDelegate next, IFailureDetails failures, ILogger<FailureDetailMiddleware> log)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException && context.RequestAborted.IsCancellationRequested) throw; // the caller left: nothing failed
            if (ex is BadHttpRequestException) throw; // the server answers it with its own status
            var detail = Keep(ex, context);
            if (context.Response.HasStarted) throw; // the client sees a broken answer, the administrator the detail
            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsJsonAsync(new { error = detail.Answer, failure = detail.Id });
        }
    }

    private FailureDetail Keep(Exception ex, HttpContext context)
    {
        var detail = FailureDetail.From(ex, $"{context.Request.Method} {context.Request.Path}");
        failures.Keep(detail);
        log.LogError(ex, "The request {Where} failed: failure {Failure} ({Words})", detail.Where, detail.Id, detail.Words);
        return detail;
    }
}
