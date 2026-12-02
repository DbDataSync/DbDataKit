using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Http;
using DbDataKit.Connections.Http;
using DbDataKit.Jobs.Http;
using DbDataKit.Secrets;

namespace DbDataKit.Connectors;

/// <summary>
/// The HTTP connection API over the DbDataKit.Jobs library's HTTP client (<see cref="OutsideHttp"/>): the connection's sign-in, timeouts and TLS (<see cref="HttpConnections"/>), its rate limit, a wait as <c>Retry-After</c> says, retries of temporary failures, and paging.
/// A request names a path under the connection's address; a full address, or a path that leaves the connection's origin, is refused before anything is sent.
/// </summary>
public static class HttpConnector
{
    /// <summary>The connection of a definition of kind <c>http</c>. <paramref name="options"/> sets the rate limit, the retries and a dry run; <paramref name="connection"/> a test's handler or clock.</summary>
    public static IHttpConnection Open(ConnectionDefinition definition, ISecretResolver secrets, OutsideHttpOptions? options = null, HttpConnectionOptions? connection = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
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
            var relative = Relative(request.Path, request.Query);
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
            Relative(path, null);
            var style = Style(paging);
            // a link header's next page is checked by the DbDataKit.Jobs library's paging: a link to another origin is refused there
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
            var message = new HttpRequestMessage(new HttpMethod(request.Method), new Uri(relative, UriKind.Relative));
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
    /// The path and query relative to the connection's address. A full address (<c>https://other.example/x</c>), a scheme-relative one (<c>//other.example/x</c>) or a path with <c>..</c> could reach another system or another part of it with the connection's sign-in,
    /// so each is refused naming the reason, never the address.
    /// </summary>
    internal static string Relative(string path, IReadOnlyList<KeyValuePair<string, string?>>? query)
    {
        ArgumentNullException.ThrowIfNull(path);
        var text = path.Replace('\\', '/');
        if (text.StartsWith("//", StringComparison.Ordinal) || text.Contains("://", StringComparison.Ordinal) || Uri.TryCreate(text, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
            throw ApiFailures.Refused(ConnectionApiFailureKind.Permission, "address-outside-connection", "A request names a path under the connection's address; a full address is refused, so the connection's sign-in goes only to its own system.");
        var pathPart = text.Split('?', '#')[0];
        if (pathPart.Split('/').Any(s => s == ".." || Uri.UnescapeDataString(s) == ".."))
            throw ApiFailures.Refused(ConnectionApiFailureKind.Permission, "path-outside-connection", "A request's path may not climb above the connection's address with `..`.");
        var sb = new StringBuilder(text.TrimStart('/'));
        var first = !sb.ToString().Contains('?', StringComparison.Ordinal);
        foreach (var (key, value) in query ?? [])
        {
            if (value is null) continue;
            sb.Append(first ? '?' : '&').Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(value));
            first = false;
        }

        return sb.ToString();
    }

    private static ConnectionApiException Classified(Exception e, CancellationToken caller) => e switch
    {
        ConnectionApiException known => known,
        ApiShapeException shape => new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Syntax, "response-shape"), shape.Message, shape),
        _ => ApiFailures.Exception(HttpFailures.Classify(e, caller), e),
    };
}
