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
/// A request to the connection's API. <see cref="Path"/> is relative to the connection's address (<c>orders</c> or <c>v2/orders/17</c>), or a full address on a host the connection lists (<c>https://files.vendor-cdn.net/x</c>); a full address on any other host is refused,
/// so a request reaches only the systems the connection names. The connection adds its sign-in for its own host and the hosts it marks for it: a request never carries a key.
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

/// <summary>A response read whole, whatever its status: the status, the headers (names compared without case) and the body. <see cref="EnsureSuccess"/> turns one that is not a success into the classified failure.</summary>
public sealed record HttpApiResponse(int Status, IReadOnlyDictionary<string, IReadOnlyList<string>> Headers, byte[] Body)
{
    public string Text => Encoding.UTF8.GetString(Body);

    /// <summary>Whether the status is a success (200 to 299).</summary>
    public bool IsSuccess => Status is >= 200 and <= 299;

    /// <summary>
    /// The failure of a status that is not a success, or null for a success. Its code is <c>http-&lt;status&gt;</c>: 401 is a rejected login, 403 a missing permission, 404 and 410 not found, 408 a timeout, 429 rate limited, 5xx unavailable,
    /// 400, 405, 406, 409, 411, 413, 414, 415 and 422 a request that was not accepted, and any other status <see cref="ConnectionApiFailureKind.Other"/>.
    /// </summary>
    public ConnectionApiFailure? Failure => IsSuccess ? null : new ConnectionApiFailure(KindOf(Status), "http-" + Status);

    /// <summary>Returns this response when its status is a success, and otherwise throws <see cref="ConnectionApiException"/> with <see cref="Failure"/>. The exception's message says nothing of the body.</summary>
    public HttpApiResponse EnsureSuccess() => Failure is { } failure ? throw new ConnectionApiException(failure) : this;

    private static ConnectionApiFailureKind KindOf(int status) => status switch
    {
        401 => ConnectionApiFailureKind.Login,
        403 => ConnectionApiFailureKind.Permission,
        404 or 410 => ConnectionApiFailureKind.NotFound,
        408 => ConnectionApiFailureKind.Timeout,
        429 => ConnectionApiFailureKind.RateLimited,
        >= 500 => ConnectionApiFailureKind.Unavailable,
        400 or 405 or 406 or 409 or 411 or 413 or 414 or 415 or 422 => ConnectionApiFailureKind.Syntax,
        _ => ConnectionApiFailureKind.Other,
    };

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

/// <summary>A page names the next one in its <c>Link</c> header (<c>rel="next"</c>). A link to another host is followed only when the connection lists that host, and is refused otherwise.</summary>
public sealed record HttpLinkHeaderPaging : HttpPaging;

/// <summary>One page of an API's answer: its number (from 1), its items, and what to give as <c>resumeFrom</c> to continue after it (null on the last page).</summary>
public sealed record HttpApiPage(int Number, IReadOnlyList<JsonElement> Items, string? Resume);

/// <summary>
/// A connection to an HTTP API. The connection signs every request in as its binding says, waits as the API's rate limit and <c>Retry-After</c> say, and retries a temporary failure (429, 5xx, a network failure, a timeout) of a request that is safe to repeat.
/// </summary>
public interface IHttpConnection : IAsyncDisposable
{
    /// <summary>
    /// Sends a request and reads the whole response, whatever its status once the retries are over: a caller reads an API's error body and decides what to do, or calls <see cref="HttpApiResponse.EnsureSuccess"/> to fail on a status that is not a success.
    /// A failure with no response (the network, a timeout, TLS) throws <see cref="ConnectionApiException"/>.
    /// </summary>
    Task<HttpApiResponse> SendAsync(HttpApiRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// The pages of a <c>GET</c>, one request at a time as the caller asks for them (a caller that stops after the first page has sent one request). <paramref name="resumeFrom"/> is the <see cref="HttpApiPage.Resume"/> of an earlier page.
    /// A page whose status is not a success, after the retries, throws <see cref="ConnectionApiException"/> with the code <c>http-&lt;status&gt;</c>, classified as <see cref="HttpApiResponse.Failure"/> says.
    /// </summary>
    IAsyncEnumerable<HttpApiPage> PagesAsync(string path, HttpPaging paging, IReadOnlyList<KeyValuePair<string, string?>>? query = null, string? resumeFrom = null, CancellationToken cancellationToken = default);
}
