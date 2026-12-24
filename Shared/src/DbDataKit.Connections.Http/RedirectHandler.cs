using System.Net;
using DbDataKit.Connections;

namespace DbDataKit.Connections.Http;

/// <summary>
/// Follows the redirects an API answers with, each as a new request through the rest of the connection's handlers, so every hop is checked against the connection's <c>hosts:</c> lists (<see cref="HostListHandler"/>) and signed in
/// only where the lists give the sign-in (<see cref="HttpHostList.SignsIn"/>), exactly as a request the job sends. A hop off the lists is refused with the code that request would get, before it is sent. 301, 302 and 303 turn a request
/// with a body into a <c>GET</c> (a <c>HEAD</c> stays one), 307 and 308 send the same method and body again. Each hop carries the caller's own headers and none the sign-in added; on a host that gets no sign-in it also loses
/// <c>Authorization</c> and <c>Cookie</c>. After <see cref="MaxRedirects"/> hops the request fails with <c>too-many-redirects</c>.
/// Design: docs/integrations.md#which-hosts-an-http-connection-may-reach
/// </summary>
public sealed class RedirectHandler(HttpHostList hosts, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    /// <summary>The most redirects one request follows.</summary>
    public const int MaxRedirects = 10;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        // what the caller sent, taken before the sign-in adds its header or query to the request object
        var method = request.Method;
        var address = request.RequestUri;
        var headers = request.Headers.Select(h => (h.Key, h.Value.ToArray())).ToList();
        byte[]? body = null;
        List<(string, string[])>? bodyHeaders = null;
        if (request.Content is { } content)
        {
            body = await content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            bodyHeaders = [.. content.Headers.Select(h => (h.Key, h.Value.ToArray()))];
            request.Content = Body(body, bodyHeaders);
        }

        var response = await base.SendAsync(request, ct).ConfigureAwait(false);
        for (var hop = 0; IsRedirect(response.StatusCode) && response.Headers.Location is { } location; hop++)
        {
            if (hop == MaxRedirects)
            {
                response.Dispose();
                throw new ConnectionFailureException(new ConnectionFailure(ConnectionFailureKind.Syntax, "too-many-redirects", HttpFailures.Engine));
            }
            var next = location.IsAbsoluteUri ? location : address is { IsAbsoluteUri: true } from ? new Uri(from, location) : location;
            var status = response.StatusCode;
            response.Dispose();

            if (status is HttpStatusCode.SeeOther && method != HttpMethod.Head || (status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found && method == HttpMethod.Post))
            {
                method = HttpMethod.Get;
                body = null;
                bodyHeaders = null;
            }
            var signed = hosts.SignsIn(next);
            if (!signed)
                headers = [.. headers.Where(h => !h.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase) && !h.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase))];
            address = next;

            using var again = new HttpRequestMessage(method, next) { Version = request.Version, VersionPolicy = request.VersionPolicy };
            foreach (var (key, values) in headers) again.Headers.TryAddWithoutValidation(key, values);
            if (body is not null) again.Content = Body(body, bodyHeaders!);
            response = await base.SendAsync(again, ct).ConfigureAwait(false);
        }
        return response;
    }

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static ByteArrayContent Body(byte[] bytes, List<(string Key, string[] Values)> headers)
    {
        var content = new ByteArrayContent(bytes);
        foreach (var (key, values) in headers) content.Headers.TryAddWithoutValidation(key, values);
        return content;
    }
}
