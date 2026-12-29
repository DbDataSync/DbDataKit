using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using DbDataKit.Connections;
using DbDataKit.Connections.Http;
using DbDataKit.Dialect;
using DbDataKit.Jobs;
using DbDataKit.Jobs.Api;
using DbDataKit.Secrets;

namespace DbDataKit.Jobs.Http;

/// <summary>How <see cref="OutsideHttp"/> behaves. The defaults are the careful ones.</summary>
public sealed record OutsideHttpOptions
{
    /// <summary>The connection's name, for the rate limit shared by every task of the process that uses it.</summary>
    public string Connection { get; init; } = "http";

    /// <summary>How many times a request is sent in all when a failure is temporary: 4 is the first try and three more.</summary>
    public int MaxAttempts { get; init; } = 4;

    /// <summary>The wait before try <c>n + 1</c> (n from 1) when the system did not say how long: 0.5 s, 1 s, 2 s.</summary>
    public Func<int, TimeSpan> Backoff { get; init; } = n => TimeSpan.FromMilliseconds(500 * Math.Pow(2, n - 1));

    /// <summary>The longest wait inside one call, for a back-off or for what Retry-After says. A system that asks for more than this is not waited for: the call fails as temporary and the runner's retry of the task (with its own schedule) comes back later.</summary>
    public TimeSpan MaxWait { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>At most this many requests in this period, shared by the process (<see cref="RateLimits"/>); null for none.</summary>
    public (int Permits, TimeSpan Period)? Limit { get; init; }

    /// <summary>A POST or PATCH is sent again after a temporary failure only when it carries an idempotency key (the header <see cref="IdempotencyHeader"/>) or this is true: a repeated create is a duplicate.</summary>
    public bool RetryUnsafeMethods { get; init; }

    public string IdempotencyHeader { get; init; } = "Idempotency-Key";

    /// <summary>A response held in memory (<see cref="ApiResponse"/>) is at most this large; a download is a stream (<see cref="OutsideHttp.OpenReadAsync"/>).</summary>
    public long MaxBufferedBytes { get; init; } = 64L << 20;

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>How a wait is made; a test records the waits instead of sleeping.</summary>
    public Func<TimeSpan, CancellationToken, Task>? Delay { get; init; }

    /// <summary>
    /// A dry run (plan 27a IX16, <c>IRun.DryRun</c>): a request that changes something (anything but GET, HEAD and OPTIONS) is not sent. It is listed (<see cref="OutsideHttp.WouldSend"/>, and <see cref="OnWouldSend"/> as it happens) and answered with
    /// 204 and no body, so a job that reads the answer of a write sees an empty one. Reads go out as they would. The guarantee is for this client: a job that sends through a client of its own is not guarded.
    /// </summary>
    public bool DryRun { get; init; }

    /// <summary>Told what a dry run would have sent, one line each (method, address, size of the body, idempotency key): <c>run.WouldDo</c> puts it in the run's log. Never the body or a header.</summary>
    public Action<string>? OnWouldSend { get; init; }
}

/// <summary>A response read to its end: the status, the headers, the body as bytes. No secret is in it and none of it is put in a failure message.</summary>
public sealed class ApiResponse(HttpStatusCode status, IReadOnlyDictionary<string, string[]> headers, byte[] body)
{
    public HttpStatusCode Status { get; } = status;

    public IReadOnlyDictionary<string, string[]> Headers { get; } = headers;

    public byte[] Body { get; } = body;

    public string Text => Encoding.UTF8.GetString(Body);

    public string? Header(string name) => Headers.TryGetValue(name, out var values) ? string.Join(", ", values) : null;

    /// <summary>The body as JSON; the element stays valid after the response is dropped.</summary>
    public JsonElement Json()
    {
        try { using var document = JsonDocument.Parse(Body); return document.RootElement.Clone(); }
        catch (JsonException ex) { throw new ApiShapeException("The response is not JSON.", ex); }
    }

    public T? Json<T>(JsonSerializerOptions? options = null)
    {
        try { return JsonSerializer.Deserialize<T>(Body, options ?? JsonSerializerOptions.Web); }
        catch (JsonException ex) { throw new ApiShapeException($"The response is not the JSON of a {typeof(T).Name}.", ex); }
    }
}

/// <summary>A response that is not what the call expected (not JSON, not an array where a page of items was expected). Permanent: asking again gets the same answer. The message holds no part of the body.</summary>
public sealed class ApiShapeException(string message, Exception? inner = null) : Exception(message, inner)
{
    public bool IsTemporary => false;
}

/// <summary>
/// The HTTP client of an integration (plan 27a IX10) over a connection's signed-in <see cref="HttpClient"/>: it waits for a rate limit, sends, and **classifies** what goes wrong with the connection's own classification (<see cref="HttpFailures"/>), so the runner's retry reads it:
/// a temporary failure (429, 5xx, 408, a network failure or timeout) is first retried inside the call with a back-off, and a 429 waits as Retry-After says (the whole connection waits: <see cref="RateLimit.Hold"/>); what is still failing after that, or a wait longer than
/// <see cref="OutsideHttpOptions.MaxWait"/>, is thrown as a <see cref="ConnectionFailureException"/> with <c>IsTemporary</c> true, which the runner retries as a task. 401, 403, 404 and the other 4xx are thrown at once and are permanent. No response body, header or address is put in a failure.
/// </summary>
public sealed class OutsideHttp : IDisposable
{
    private readonly HttpClient _client;
    private readonly HttpConnectionClient? _owned;
    private readonly OutsideHttpOptions _o;
    private readonly RateLimit? _limit;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public OutsideHttp(HttpClient client, OutsideHttpOptions? options = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _o = options ?? new OutsideHttpOptions();
        _delay = _o.Delay ?? ((d, ct) => Task.Delay(d, _o.Time, ct));
        _limit = _o.Limit is { } l ? RateLimits.For(_o.Connection, l.Permits, l.Period) : null;
    }

    private OutsideHttp(HttpConnectionClient owned, OutsideHttpOptions options) : this(owned.Client, options) => _owned = owned;

    /// <summary>
    /// The one place DbDataKit.Jobs makes an HTTP connection's client (<see cref="HttpConnections.Create"/>): the connection's sign-in, timeouts and TLS, with its name as the key of the rate limit. A job that gets the client from elsewhere (a test's fake handler) uses the constructor.
    /// </summary>
    public static OutsideHttp Open(ConnectionDefinition definition, ISecretResolver secrets, OutsideHttpOptions? options = null, HttpConnectionOptions? connection = null) =>
        new(HttpConnections.Create(definition, secrets, connection), (options ?? new OutsideHttpOptions()) with { Connection = definition.Name });

    /// <summary>
    /// The client of an <c>http</c> slot (plan 27a IX10): what <c>Slot&lt;object&gt;.OpenAsync</c> gave (a <see cref="ConnectionGrant"/>) made into a client signed in as the connection says (API key, basic, OAuth 2 client credentials or authorization code, client certificate), inside this task.
    /// The runner resolved every secret of the connection on its side and handed them over for this run only (<see cref="ConnectionGrant.HttpSecrets"/>); none is in the manifest or the log. A dry run (<see cref="ConnectionGrant.DryRun"/>, or <paramref name="run"/>) refuses writes and tells <c>run.WouldDo</c> what it would have sent.
    /// A rotated OAuth 2 refresh token is not written back to the runner's store from a task.
    /// </summary>
    public static OutsideHttp Open(ConnectionGrant grant, IRun? run = null, OutsideHttpOptions? options = null, HttpConnectionOptions? connection = null)
    {
        ArgumentNullException.ThrowIfNull(grant);
        if (grant.HttpDefinition is not { Length: > 0 } text)
            throw new InvalidOperationException($"The slot '{grant.Slot}' is bound to the connection '{grant.Connection}', which is not an http connection the runner handed over a definition for (engine '{grant.Engine}'): bind the slot to a connection of kind http.");
        var loaded = ConnectionDefinitionLoader.LoadHttpConnection(text, $"the connection '{grant.Connection}'");
        if (!loaded.Ok) throw new InvalidOperationException($"The connection '{grant.Connection}' bound to the slot '{grant.Slot}' cannot be used: {string.Join("; ", loaded.Diagnostics.Select(d => d.ToString()))}");
        var o = options ?? new OutsideHttpOptions();
        if (grant.DryRun || run?.DryRun == true) o = o with { DryRun = true };
        if (run is not null && o.OnWouldSend is null) o = o with { OnWouldSend = run.WouldDo };
        return Open(loaded.Definition!, new GrantSecrets(grant.HttpSecrets), o, connection);
    }

    /// <summary>Makes the <see cref="OutsideHttp"/> of a slot typed <see cref="OutsideHttp"/>: set as <c>RemoteRunOptions.SlotFactory</c> (the task host does), so <c>Slot&lt;OutsideHttp&gt;.OpenAsync</c> returns the client. Any other slot type gets the grant, as before.</summary>
    public static object SlotFactory(ConnectionGrant grant, Type type)
    {
        if (type == typeof(OutsideHttp)) return Open(grant);
        if (type.IsAssignableFrom(typeof(ConnectionGrant))) return grant;
        throw new InvalidOperationException($"The slot '{grant.Slot}' is typed {type.Name}; the runner hands out a {nameof(ConnectionGrant)}, and a client of an http connection is an {nameof(OutsideHttp)}.");
    }

    /// <summary>The secrets the runner handed a task, by the reference as written; nothing else resolves. Each value it gives is registered with the process's redactor.</summary>
    private sealed class GrantSecrets(IReadOnlyDictionary<string, string> values) : ISecretResolver
    {
        public ValueTask<SecretValue> ResolveAsync(SecretRef reference, CancellationToken ct = default)
        {
            if (!values.TryGetValue(reference.ToString(), out var value)) throw new SecretNotFoundException(reference.ToString());
            Redactor.Process.Register(value);
            return ValueTask.FromResult(SecretValue.From(value));
        }
    }

    /// <summary>The same for a connection file: loaded with the typed loader of HTTP connections (<see cref="ConnectionDefinitionLoader.LoadHttpConnection"/>), which refuses a file of another kind naming it. A file with errors is an <see cref="ArgumentException"/> that lists them.</summary>
    public static OutsideHttp OpenYaml(string yaml, string file, ISecretResolver secrets, OutsideHttpOptions? options = null, HttpConnectionOptions? connection = null)
    {
        var loaded = ConnectionDefinitionLoader.LoadHttpConnection(yaml, file);
        if (!loaded.Ok) throw new ArgumentException($"The connection file '{file}' cannot be used: {string.Join("; ", loaded.Diagnostics.Select(d => d.ToString()))}", nameof(yaml));
        return Open(loaded.Definition!, secrets, options, connection);
    }

    public Uri? BaseAddress => _client.BaseAddress;

    /// <summary>The hosts the connection may reach and sign in to, when the client was made from an API connection's file; null for a client made elsewhere (a test's handler), which follows a link to its own origin only.</summary>
    public HttpHostList? Hosts => _owned?.Hosts;

    private readonly List<string> _wouldSend = [];

    /// <summary>What a dry run would have sent, in order (empty unless <see cref="OutsideHttpOptions.DryRun"/>).</summary>
    public IReadOnlyList<string> WouldSend
    {
        get { lock (_wouldSend) return [.. _wouldSend]; }
    }

    private static readonly HashSet<string> Reads = new(StringComparer.OrdinalIgnoreCase) { "GET", "HEAD", "OPTIONS" };

    /// <summary>
    /// Refuses, before anything is sent, a request that would leave the connection: with a host list, one the list does not allow; without one (a client made elsewhere), one that is not on the client's own origin (scheme, host and port), since that
    /// client's headers can carry a sign-in. A <c>Host</c> header that names another host than the address is refused too: it would send the request to another site behind the same server. The request is sent to the address that was checked.
    /// </summary>
    private void Check(HttpRequestMessage request)
    {
        var origin = _client.BaseAddress;
        var target = request.RequestUri is null ? origin : request.RequestUri.IsAbsoluteUri || origin is null ? request.RequestUri : new Uri(origin, request.RequestUri);
        if (target is not { IsAbsoluteUri: true }) return;   // no base address and a relative path: HttpClient refuses it itself
        var endpoint = Hosts?.EndpointHost ?? origin?.Host;
        var code = Hosts is not null ? HostListHandler.Code(Hosts.Check(target))
            : origin is null || target.Scheme != origin.Scheme || target.Port != origin.Port || HttpHostList.Normal(target.IdnHost) != HttpHostList.Normal(origin.IdnHost) ? "address-outside-connection" : null;
        // the list allows any scheme it lists; only http and https can be sent
        if (code is null && target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps) code = "address-outside-connection";
        if (code is not null) throw HostListHandler.Refused(code, _o.Connection, target, endpoint);
        if (request.Headers.Host is { } named && !string.Equals(named, target.Authority, StringComparison.OrdinalIgnoreCase) && !string.Equals(named, $"{target.Host}:{target.Port}", StringComparison.OrdinalIgnoreCase))
        {
            var other = Uri.TryCreate($"{target.Scheme}://{named}", UriKind.Absolute, out var parsed) ? parsed : target;
            throw HostListHandler.Refused("address-outside-connection", _o.Connection, other, null);
        }
        request.RequestUri = target;
    }

    /// <summary>In a dry run, a request that is not a read is listed and not sent: the answer is 204 with no body.</summary>
    private async Task<ApiResponse?> RefuseWriteAsync(Func<HttpRequestMessage> make, CancellationToken ct)
    {
        using var request = make();
        Check(request);
        if (Reads.Contains(request.Method.Method)) return null;
        var size = request.Content is null ? 0 : (await request.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).Length;
        var key = request.Headers.TryGetValues(_o.IdempotencyHeader, out var keys) ? $", {_o.IdempotencyHeader} {string.Join(",", keys)}" : "";
        // the address without its query: a query can carry a key, and the line goes to a log
        var address = request.RequestUri;
        var shown = address is { IsAbsoluteUri: true } ? address.GetLeftPart(UriPartial.Path) : address?.OriginalString.Split('?')[0];
        var line = $"{request.Method.Method} {shown} ({size} byte(s){key})";
        lock (_wouldSend) _wouldSend.Add(line);
        _o.OnWouldSend?.Invoke(line);
        return new ApiResponse(HttpStatusCode.NoContent, new Dictionary<string, string[]>(), []);
    }

    /// <summary>GET a path (relative to the connection's address) or a full address the connection reaches, with a query.</summary>
    public Task<ApiResponse> GetAsync(string path, IEnumerable<KeyValuePair<string, string?>>? query = null, CancellationToken ct = default) =>
        SendAsync(() => new HttpRequestMessage(HttpMethod.Get, Url(path, query)), ct);

    /// <summary>Send a JSON body. <paramref name="idempotencyKey"/> makes the request safe to repeat: it is sent in the idempotency header and the request is then retried after a temporary failure even when it is a POST.</summary>
    public Task<ApiResponse> SendJsonAsync(HttpMethod method, string path, object? body, string? idempotencyKey = null, CancellationToken ct = default) =>
        SendAsync(() =>
        {
            var request = new HttpRequestMessage(method, Url(path, null)) { Content = body is null ? null : new StringContent(JsonSerializer.Serialize(body, JsonSerializerOptions.Web), Encoding.UTF8, "application/json") };
            if (idempotencyKey is not null) request.Headers.TryAddWithoutValidation(_o.IdempotencyHeader, idempotencyKey);
            return request;
        }, ct);

    /// <summary>Sends a request made by <paramref name="make"/> (called once per try, so the body is new each time) and reads the whole response (up to <see cref="OutsideHttpOptions.MaxBufferedBytes"/>).</summary>
    public Task<ApiResponse> SendAsync(Func<HttpRequestMessage> make, CancellationToken ct = default) => SendAsync(make, anyStatus: false, ct);

    /// <summary>
    /// Sends as <see cref="SendAsync(Func{HttpRequestMessage}, CancellationToken)"/> does, with the same waits and retries of a temporary failure, but returns the last response whatever its status instead of throwing for one that is not a success:
    /// for a caller that reads an API's error body (a <c>422</c> that says which field is wrong) and decides what to do. A failure with no response (the network, a timeout) still throws.
    /// </summary>
    public Task<ApiResponse> SendForAnyStatusAsync(Func<HttpRequestMessage> make, CancellationToken ct = default) => SendAsync(make, anyStatus: true, ct);

    private async Task<ApiResponse> SendAsync(Func<HttpRequestMessage> make, bool anyStatus, CancellationToken ct)
    {
        if (_o.DryRun && await RefuseWriteAsync(make, ct).ConfigureAwait(false) is { } refused) return refused;
        using var response = await SendCoreAsync(make, ct, anyStatus).ConfigureAwait(false);
        var length = response.Content.Headers.ContentLength;
        if (length > _o.MaxBufferedBytes) throw new ApiShapeException($"The response is {length} bytes; a response held in memory is at most {_o.MaxBufferedBytes}. Read it as a stream (OpenReadAsync).");
        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int n;
        while ((n = await body.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            buffer.Write(chunk, 0, n);
            if (buffer.Length > _o.MaxBufferedBytes) throw new ApiShapeException($"The response is larger than {_o.MaxBufferedBytes} bytes; a response held in memory is at most that. Read it as a stream (OpenReadAsync).");
        }

        return new ApiResponse(response.StatusCode, Headers(response), buffer.ToArray());
    }

    /// <summary>A download as a stream: the request is sent, classified and retried as <see cref="SendAsync(Func{HttpRequestMessage}, CancellationToken)"/> until the headers are in; the body is then read as the caller reads it (a failure in the middle of a body is the caller's, and the step that holds it recovers).</summary>
    public async Task<Stream> OpenReadAsync(string path, IEnumerable<KeyValuePair<string, string?>>? query = null, CancellationToken ct = default)
    {
        var response = await SendCoreAsync(() => new HttpRequestMessage(HttpMethod.Get, Url(path, query)), ct).ConfigureAwait(false);
        return new ResponseStream(await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), response);
    }

    internal async Task<HttpResponseMessage> SendCoreAsync(Func<HttpRequestMessage> make, CancellationToken ct, bool anyStatus = false)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (_limit is not null) await _limit.WaitAsync(_o.Time, _delay, ct).ConfigureAwait(false);
            ConnectionFailure failure;
            TimeSpan? retryAfter = null;
            var repeatable = true;
            HttpResponseMessage? failed = null;
            Exception? error = null;
            try
            {
                using var request = make();
                Check(request);
                repeatable = IsRepeatable(request);
                var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (response.IsSuccessStatusCode) return response;
                failure = HttpFailures.Classify(response.StatusCode);
                retryAfter = RetryAfter(response);
                failed = response;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                if (ex is ConnectionFailureException) throw;
                error = ex;
                failure = HttpFailures.Classify(ex, ct);
            }

            var retry = failure.IsTemporary && repeatable;
            var wait = !retry ? TimeSpan.Zero : failure.Kind == ConnectionFailureKind.RateLimited && retryAfter is { } told ? told : _o.Backoff(attempt);
            if (retry && failure.Kind == ConnectionFailureKind.RateLimited && _limit is not null) _limit.Hold(_o.Time, wait);
            var last = !retry || attempt >= _o.MaxAttempts || wait > _o.MaxWait;
            // the caller that reads any status gets the last response itself; every other ends here with the classified failure
            if (last && anyStatus && failed is not null) return failed;
            failed?.Dispose();
            if (last) throw new ConnectionFailureException(failure, error);
            await _delay(wait, ct).ConfigureAwait(false);
        }
    }

    private bool IsRepeatable(HttpRequestMessage request) =>
        request.Method == HttpMethod.Get || request.Method == HttpMethod.Head || request.Method == HttpMethod.Options || request.Method == HttpMethod.Put || request.Method == HttpMethod.Delete
        || _o.RetryUnsafeMethods || request.Headers.Contains(_o.IdempotencyHeader);

    private TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header is null) return null;
        if (header.Delta is { } delta) return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        if (header.Date is { } date) { var wait = date - _o.Time.GetUtcNow(); return wait < TimeSpan.Zero ? TimeSpan.Zero : wait; }
        return null;
    }

    private static Dictionary<string, string[]> Headers(HttpResponseMessage response)
    {
        var all = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in response.Headers) all[h.Key] = [.. h.Value];
        foreach (var h in response.Content.Headers) all[h.Key] = [.. h.Value];
        return all;
    }

    /// <summary>
    /// A path and its query as one address. A path with one leading slash is under the connection's address; a scheme-relative address (<c>//other.example/x</c>, with slashes or backslashes) names a host, so it is resolved as one and then checked as a full address is.
    /// </summary>
    private string Url(string path, IEnumerable<KeyValuePair<string, string?>>? query)
    {
        var slashed = path.TrimStart().Replace('\\', '/');
        string text;
        if (!slashed.StartsWith("//", StringComparison.Ordinal)) text = path.TrimStart('/');
        else if (_client.BaseAddress is { } origin && Uri.TryCreate(origin, slashed, out var named)) text = named.AbsoluteUri;
        else throw new ConnectionFailureException(new ConnectionFailure(ConnectionFailureKind.Permission, "address-outside-connection", HttpFailures.Engine)
        {
            Explanation = $"Nothing was sent: the address given to the connection '{_o.Connection}' starts with `//` and names no host it reaches.",
        });
        if (query is null) return text;
        var sb = new StringBuilder(text);
        var first = !text.Contains('?', StringComparison.Ordinal);
        foreach (var (key, value) in query)
        {
            if (value is null) continue;
            sb.Append(first ? '?' : '&').Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(value));
            first = false;
        }

        return sb.ToString();
    }

    public void Dispose()
    {
        if (_owned is not null) _owned.Dispose();
        else _client.Dispose();
    }

    private sealed class ResponseStream(Stream inner, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                response.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
