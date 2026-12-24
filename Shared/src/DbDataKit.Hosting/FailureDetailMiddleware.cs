using DbDataKit.Failures;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Hosting;

/// <summary>
/// The edge of every request: one that ends in an exception goes through <see cref="FailureLog.Fail"/>, which keeps its detail in the service's log (when it keeps one) and
/// writes the whole exception to the log with its id, and the caller gets a 500 whose body holds the classified words and the id (<c>{"error": "... (failure 7f3a...)",
/// "failure": "7f3a..."}</c>), which they can give an administrator. A request the caller gave up on, one the server could not read
/// (<see cref="BadHttpRequestException"/>) and one whose answer has started go on as before; the last is still kept and logged.
/// Design: docs/error-handling.md#one-path-for-every-failure
/// </summary>
public sealed class FailureDetailMiddleware(RequestDelegate next, ILogger<FailureDetailMiddleware> log, IFailureDetails? failures = null)
{
    [FailureEdge("every request")]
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

    [FailureEdge("every request")]
    private FailureDetail Keep(Exception ex, HttpContext context) => log.Fail(ex, $"{context.Request.Method} {context.Request.Path}", failures);
}
