using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using DbDataKit.Connections;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Http;
using DbDataKit.Connections.Http;
using DbDataKit.Jobs.Http;
using DbDataKit.Secrets;

namespace DbDataKit.Connectors;

/// <summary>
/// The HTTP connection API over the DbDataKit.Jobs library's HTTP client (<see cref="OutsideHttp"/>): the connection's sign-in, timeouts and TLS (<see cref="HttpConnections"/>), its rate limit, a wait as <c>Retry-After</c> says, retries of temporary failures, and paging.
/// A request names a path under the connection's address, or a full address on a host the connection lists (<c>hosts.extra</c>); any other address, a denied host and a path that climbs above the connection's address are refused before anything is sent.
/// The sign-in goes only to the endpoint's host and the hosts the connection marks for it (<c>hosts.sign_in</c>). An open connection (<c>hosts.extra: ["*"]</c>) opens only when the caller allows it (<see cref="HttpConnectionOptions.AllowAnyHost"/>).
/// Design: docs/integrations.md#which-hosts-an-http-connection-may-reach
/// </summary>
public static class HttpConnector
{
    /// <summary>The connection of a definition of kind <c>http</c>. <paramref name="options"/> sets the rate limit, the retries and a dry run; <paramref name="connection"/> a test's handler or clock.</summary>
    public static IHttpConnection Open(ConnectionDefinition definition, ISecretResolver secrets, OutsideHttpOptions? options = null, HttpConnectionOptions? connection = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (HttpHostList.IsOpenSpec(definition.Hosts) && connection?.AllowAnyHost != true)
            throw ApiFailures.Refused(ConnectionApiFailureKind.Permission, "any-host-not-allowed",
                $"The connection '{definition.Name}' reaches any host (`hosts.extra: [\"*\"]`), and open connections are not allowed here. " +
                (connection?.AnyHostSetting is { } setting ? $"An administrator allows them with `{setting}`, " : "An administrator allows them in this service's settings, ") +
                "or the connection lists the hosts it reaches instead.");
        try { return new HttpApiConnection(OutsideHttp.Open(definition, secrets, options, connection)); }
        catch (Exception e) when (e is ConnectionFailureException or SecretNotSetException or ArgumentException)
        {
            throw e is ArgumentException
                ? new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Unsupported, "not-an-http-connection"), e.Message, e)
                : ApiFailures.Exception(HttpFailures.Classify(e), e);
        }
    }

    /// <summary>The HTTP connection API over a client already made (a test's recorded answers); the connection disposes it.</summary>
    public static IHttpConnection Over(OutsideHttp client) => new HttpApiConnection(client ?? throw new ArgumentNullException(nameof(client)));

    private sealed class HttpApiConnection(OutsideHttp http) : IHttpConnection
    {
        public async Task<HttpApiResponse> SendAsync(HttpApiRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            var relative = Target(request.Path, request.Query, http.Hosts, http.BaseAddress);
            try
            {
                var response = await http.SendForAnyStatusAsync(() => Message(request, relative), cancellationToken).ConfigureAwait(false);
                return new HttpApiResponse((int)response.Status, response.Headers.ToDictionary(h => h.Key, h => (IReadOnlyList<string>)h.Value, StringComparer.OrdinalIgnoreCase), response.Body);
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested) { throw Classified(e, cancellationToken); }
        }

        public async IAsyncEnumerable<HttpApiPage> PagesAsync(string path, HttpPaging paging, IReadOnlyList<KeyValuePair<string, string?>>? query = null, string? resumeFrom = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(paging);
            Target(path, null, http.Hosts, http.BaseAddress);
            var style = Style(paging);
            // a link header's next page to another host is checked against the connection's host list before it is sent, like every request
            var pages = http.PagesAsync(path, style, Parameters(query), resumeFrom, cancellationToken).GetAsyncEnumerator(cancellationToken);
            await using (pages.ConfigureAwait(false))
            {
                while (true)
                {
                    try
                    {
                        if (!await pages.MoveNextAsync().ConfigureAwait(false)) yield break;
                    }
                    catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested) { throw Classified(e, cancellationToken); }
                    var page = pages.Current;
                    yield return new HttpApiPage(page.Number, page.Items, page.Resume);
                }
            }
        }

        /// <summary>The DbDataKit.Jobs library's paging takes the query by name: a name given twice keeps its last value.</summary>
        private static Dictionary<string, string?>? Parameters(IReadOnlyList<KeyValuePair<string, string?>>? query)
        {
            if (query is null) return null;
            var byName = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var (name, value) in query)
                if (value is not null) byName[name] = value;
            return byName;
        }

        public ValueTask DisposeAsync()
        {
            http.Dispose();
            return ValueTask.CompletedTask;
        }

        private static HttpRequestMessage Message(HttpApiRequest request, string relative)
        {
            var message = new HttpRequestMessage(new HttpMethod(request.Method), new Uri(relative, relative.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? UriKind.Absolute : UriKind.Relative));
            if (request.Body is { } body)
            {
                message.Content = new ByteArrayContent(body);
                message.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(request.ContentType ?? "application/octet-stream");
            }

            foreach (var (name, value) in request.Headers)
                if (!message.Headers.TryAddWithoutValidation(name, value)) message.Content?.Headers.TryAddWithoutValidation(name, value);
            if (request.IdempotencyKey is { } key) message.Headers.TryAddWithoutValidation("Idempotency-Key", key);
            return message;
        }

        private static PagingStyle Style(HttpPaging paging) => paging switch
        {
            HttpOffsetPaging o => new OffsetPaging { ItemsPath = o.ItemsPath, PageSize = o.PageSize, OffsetParameter = o.OffsetParameter, LimitParameter = o.LimitParameter },
            HttpCursorPaging c => new CursorPaging { ItemsPath = c.ItemsPath, CursorParameter = c.CursorParameter, NextCursorPath = c.NextCursorPath, LimitParameter = c.LimitParameter, PageSize = c.PageSize },
            HttpLinkHeaderPaging l => new LinkHeaderPaging { ItemsPath = l.ItemsPath },
            _ => throw ApiFailures.Refused(ConnectionApiFailureKind.Unsupported, "paging-style", $"The paging style {paging.GetType().Name} is not one the HTTP connection API version 1 has."),
        };
    }

    /// <summary>
    /// The address a request is sent to: a path relative to the connection's address, or a full address on a host the connection reaches. A scheme-relative address (<c>//other.example/x</c>), a path with <c>..</c>, a full address on the endpoint's host
    /// outside the endpoint's path, and a full address on a host the connection does not list (or with no host list at all) could reach another system or another part of it with the connection's sign-in, so each is refused naming the reason, never the address.
    /// </summary>
    internal static string Target(string path, IReadOnlyList<KeyValuePair<string, string?>>? query, HttpHostList? hosts = null, Uri? baseAddress = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        var text = path.Replace('\\', '/');
        var absolute = !text.StartsWith("//", StringComparison.Ordinal) && Uri.TryCreate(text, UriKind.Absolute, out var a) && a.Scheme is "http" or "https" ? a : null;
        if (text.StartsWith("//", StringComparison.Ordinal) || absolute is null && text.Contains("://", StringComparison.Ordinal) || absolute is not null && (hosts is null || baseAddress is null))
            throw OutsideConnection();
        var pathPart = text.Split('?', '#')[0];
        if (pathPart.Split('/').Any(s => s == ".." || Uri.UnescapeDataString(s) == ".."))
            throw ApiFailures.Refused(ConnectionApiFailureKind.Permission, "path-outside-connection", "A request's path may not climb above the connection's address with `..`.");
        if (absolute is not null)
        {
            switch (hosts!.Check(absolute))
            {
                case HttpHostVerdict.NotListed: throw OutsideConnection();
                case HttpHostVerdict.Denied: throw ApiFailures.Refused(ConnectionApiFailureKind.Permission, "host-denied", "A request's host is denied by the connection's `hosts.deny`, so nothing was sent.");
                case HttpHostVerdict.Scheme: throw ApiFailures.Refused(ConnectionApiFailureKind.Permission, "host-scheme", "A request to another host than the connection's endpoint uses `https`, or the endpoint's own scheme.");
            }
            if (HttpHostList.Normal(absolute.Host) == hosts.EndpointHost && !absolute.AbsolutePath.StartsWith(baseAddress!.AbsolutePath, StringComparison.Ordinal))
                throw ApiFailures.Refused(ConnectionApiFailureKind.Permission, "path-outside-connection", "A full address on the connection's own host stays under the connection's address.");
        }

        var sb = new StringBuilder(absolute is null ? text.TrimStart('/') : text);
        var first = !sb.ToString().Contains('?', StringComparison.Ordinal);
        foreach (var (key, value) in query ?? [])
        {
            if (value is null) continue;
            sb.Append(first ? '?' : '&').Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(value));
            first = false;
        }

        return sb.ToString();
    }

    private static ConnectionApiException OutsideConnection() =>
        ApiFailures.Refused(ConnectionApiFailureKind.Permission, "address-outside-connection",
            "A request names a path under the connection's address, or a full address on a host the connection lists in `hosts.extra`; any other address is refused, so the connection's sign-in goes only to its own system.");

    private static ConnectionApiException Classified(Exception e, CancellationToken caller) => e switch
    {
        ConnectionApiException known => known,
        // a paging link the host list refused before it was sent: the same refusal as a request's
        ConnectionFailureException { Failure.Code: "address-outside-connection" } => new ConnectionApiException(OutsideConnection().Failure, "A page's link names a host the connection does not list in `hosts.extra`, so it was not followed.", e),
        ConnectionFailureException { Failure.Code: "host-denied" or "host-scheme" } refused => new ConnectionApiException(ApiFailures.From(refused.Failure), "A page's link names a host the connection's `hosts.deny` refuses, or another scheme than `https`, so it was not followed.", e),
        ApiShapeException shape => new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Syntax, "response-shape"), shape.Message, shape),
        _ => ApiFailures.Exception(HttpFailures.Classify(e, caller), e),
    };
}
