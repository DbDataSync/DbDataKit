using System.Text;
using System.Text.Json;
using DbDataKit.Connections.Api;

namespace DbDataKit.Connections.Api.Http;

/// <summary>The HTTP connection API's name and version.</summary>
public static class HttpApi
{
    public static ConnectionApiId Id { get; } = new("http", 1);
}

/// <summary>
/// A request to the connection's API. <see cref="Path"/> is relative to the connection's address (<c>orders</c> or <c>v2/orders/17</c>); a full address (<c>https://other.example/x</c>) is refused, so a request reaches the connection's system only.
/// The connection adds its sign-in: a request never carries a key.
/// </summary>
public sealed record HttpApiRequest(string Method, string Path)
{
    /// <summary>The query parameters in order; a parameter whose value is null is left out.</summary>
    public IReadOnlyList<KeyValuePair<string, string?>> Query { get; init; } = [];

    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    public byte[]? Body { get; init; }

    /// <summary>The media type of <see cref="Body"/>; <c>application/octet-stream</c> when there is a body and this is null.</summary>
    public string? ContentType { get; init; }

    /// <summary>A key that makes the request safe to send again: it is sent in the <c>Idempotency-Key</c> header on every try, and a <c>POST</c> or <c>PATCH</c> that carries one is retried after a temporary failure like a <c>GET</c>.</summary>
    public string? IdempotencyKey { get; init; }

    public static HttpApiRequest Get(string path, params KeyValuePair<string, string?>[] query) => new("GET", path) { Query = query };

    /// <summary>A request whose body is <paramref name="body"/> as JSON (web defaults: camelCase names).</summary>
    public static HttpApiRequest Json(string method, string path, object? body, string? idempotencyKey = null) => new(method, path)
    {
        Body = body is null ? null : JsonSerializer.SerializeToUtf8Bytes(body, JsonSerializerOptions.Web),
        ContentType = body is null ? null : "application/json",
        IdempotencyKey = idempotencyKey,
    };
}

/// <summary>A response with a success status, read whole: the status, the headers (names compared without case) and the body.</summary>
public sealed record HttpApiResponse(int Status, IReadOnlyDictionary<string, IReadOnlyList<string>> Headers, byte[] Body)
{
    public string Text => Encoding.UTF8.GetString(Body);

    public string? Header(string name) => Headers.TryGetValue(name, out var values) ? string.Join(", ", values) : null;

    /// <summary>The body as JSON; a body that is not JSON fails with <see cref="ConnectionApiFailureKind.Syntax"/>.</summary>
    public JsonElement Json()
    {
        try
        {
            using var document = JsonDocument.Parse(Body);
            return document.RootElement.Clone();
        }
        catch (JsonException e) { throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Syntax, "body-not-json"), e); }
    }
}

/// <summary>How an API pages its answers. <see cref="ItemsPath"/> is where the items are in a page's JSON, a dotted path of property names (<c>data.items</c>); null when the page is itself the array.</summary>
public abstract record HttpPaging
{
    public string? ItemsPath { get; init; }
}

/// <summary>A page is <c>?offset=N&amp;limit=M</c>; the last page is the one with fewer than M items.</summary>
public sealed record HttpOffsetPaging : HttpPaging
{
    public int PageSize { get; init; } = 100;

    public string OffsetParameter { get; init; } = "offset";

    public string LimitParameter { get; init; } = "limit";
}

/// <summary>A page names the next one by a cursor in its body (<c>next_cursor</c>); the last page has none.</summary>
public sealed record HttpCursorPaging : HttpPaging
{
    public string CursorParameter { get; init; } = "cursor";

    /// <summary>Where the cursor is in a page's JSON, a dotted path.</summary>
    public string NextCursorPath { get; init; } = "next_cursor";

    public string? LimitParameter { get; init; }

    public int? PageSize { get; init; }
}

/// <summary>A page names the next one in its <c>Link</c> header (<c>rel="next"</c>). A link to another origin than the connection's is refused.</summary>
public sealed record HttpLinkHeaderPaging : HttpPaging;

/// <summary>One page of an API's answer: its number (from 1), its items, and what to give as <c>resumeFrom</c> to continue after it (null on the last page).</summary>
public sealed record HttpApiPage(int Number, IReadOnlyList<JsonElement> Items, string? Resume);

/// <summary>
/// A connection to an HTTP API. The connection signs every request in as its binding says, waits as the API's rate limit and <c>Retry-After</c> say, and retries a temporary failure (429, 5xx, a network failure, a timeout) of a request that is safe to repeat.
/// A response that is not a success, after the retries, throws <see cref="ConnectionApiException"/> with the code <c>http-&lt;status&gt;</c>: 401 is a rejected login, 403 a missing permission, 404 and 410 not found, 429 rate limited, 5xx unavailable.
/// </summary>
public interface IHttpConnection : IAsyncDisposable
{
    /// <summary>Sends a request and reads the whole response.</summary>
    Task<HttpApiResponse> SendAsync(HttpApiRequest request, CancellationToken cancellationToken = default);

    /// <summary>The pages of a <c>GET</c>, one request at a time as the caller asks for them (a caller that stops after the first page has sent one request). <paramref name="resumeFrom"/> is the <see cref="HttpApiPage.Resume"/> of an earlier page.</summary>
    IAsyncEnumerable<HttpApiPage> PagesAsync(string path, HttpPaging paging, IReadOnlyList<KeyValuePair<string, string?>>? query = null, string? resumeFrom = null, CancellationToken cancellationToken = default);
}
