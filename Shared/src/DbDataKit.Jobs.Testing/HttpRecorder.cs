using System.Net.Http.Headers;
using System.Text;

namespace DbDataKit.Jobs.Testing;

/// <summary>
/// Records the exchanges of an HTTP client as an <see cref="HttpRecording"/> while they happen, so a test can replay them later with <see cref="RecordedHttp"/>. It sits where the caller's request enters the
/// connection, above the redirects and the sign-in, so each entry is the request the caller sent and the answer it got, and the sign-in never passes through it.
/// <list type="bullet">
/// <item>A request is kept as its method and address. Its headers and its body are not kept, so a sign-in header or a value the job sent never reaches the file; the address loses its user name and every
/// query parameter that names a credential.</item>
/// <item>An answer is kept with its status, its headers (but a credential or a cookie, <see cref="HttpRecording.IsSecretHeader"/>, and the ones about the transfer itself) and its body: as text when it is
/// text, JSON or XML, otherwise as base64.</item>
/// <item>Every text kept (the address, each header's value, a text body) passes through <c>redact</c>, which replaces each secret the process knows with <c>***</c>.</item>
/// <item>The bodies kept add up to at most <c>maxBytes</c>. The answer that would pass it reaches the caller whole, and recording stops there (<see cref="Truncated"/>): a recording with an answer missing
/// in the middle would replay a different run.</item>
/// </list>
/// Design: docs/integrations.md#recordings-from-a-trial-run
/// </summary>
public sealed class HttpRecorder(Func<string, string>? redact = null, long maxBytes = HttpRecorder.DefaultMaxBytes) : DelegatingHandler
{
    /// <summary>The most bytes of bodies one recording keeps, as the file holds them (text, or base64): 640 KiB, so the file with its addresses and headers stays under the 1 MiB a file of a Workspace draft may be.</summary>
    public const long DefaultMaxBytes = 640L * 1024;

    private static readonly string[] TransferHeaders = ["connection", "keep-alive", "transfer-encoding", "content-length"];

    private readonly Func<string, string> _redact = redact ?? (text => text);
    private readonly List<RecordedExchange> _entries = [];
    private readonly object _gate = new();
    private long _bytes;
    private string? _stopped;

    /// <summary>What was recorded so far, as a recording; <paramref name="endpoint"/> is the connection's address, kept when it holds no secret.</summary>
    public HttpRecording Recording(string? endpoint = null)
    {
        var recording = new HttpRecording();
        lock (_gate)
            foreach (var entry in _entries) recording.Add(entry);
        if (endpoint is not null && _redact(endpoint) == endpoint && Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0 && uri.Scheme is "http" or "https")
            recording.Endpoint = endpoint;
        return recording;
    }

    /// <summary>How many exchanges were recorded.</summary>
    public int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    /// <summary>Why recording stopped before the client did, or null while it records everything.</summary>
    public string? Truncated
    {
        get { lock (_gate) return _stopped; }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // the address the caller asked for, before a redirect or a sign-in in the query changes the request
        var asked = request.RequestUri;
        var method = request.Method.Method;
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (asked is null || Truncated is not null) return response;

        long room;
        lock (_gate) room = maxBytes - _bytes;
        var declared = response.Content.Headers.ContentLength;
        if (declared > room)
        {
            Stop($"an answer of {declared} bytes would pass the recording's limit of {maxBytes} bytes");
            return response;
        }

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var (body, whole) = await ReadUpToAsync(stream, room, cancellationToken).ConfigureAwait(false);
        HttpContent content = whole ? new ByteArrayContent(body) : new StreamContent(new PrefixedStream(body, stream));
        foreach (var header in response.Content.Headers) content.Headers.TryAddWithoutValidation(header.Key, header.Value);
        response.Content = content;
        if (!whole)
        {
            Stop($"an answer passed the recording's limit of {maxBytes} bytes");
            return response;
        }

        var entry = Exchange(method, asked, response, body);
        lock (_gate)
        {
            if (_stopped is not null) return response;
            try { new HttpRecording().Add(entry); }
            catch (RecordingException e)
            {
                // recovery: an exchange the format cannot hold (an address the redaction emptied) ends the recording; the caller still gets its answer
                _stopped = $"the answer to {method} {asked.AbsolutePath} could not be kept: {e.Message}";
                return response;
            }

            _entries.Add(entry);
            _bytes += entry.BodyBase64?.Length ?? Encoding.UTF8.GetByteCount(entry.Body ?? "");
        }

        return response;
    }

    private void Stop(string why)
    {
        lock (_gate) _stopped ??= why;
    }

    private RecordedExchange Exchange(string method, Uri asked, HttpResponseMessage response, byte[] body)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, values) in response.Headers.Concat(response.Content.Headers))
        {
            if (HttpRecording.IsSecretHeader(name) || TransferHeaders.Contains(name.ToLowerInvariant())) continue;
            headers[name] = _redact(string.Join(", ", values));
        }

        string? text = null, base64 = null;
        if (body.Length > 0)
        {
            if (IsText(response.Content.Headers.ContentType) && Utf8(body) is { } decoded) text = _redact(decoded);
            else base64 = Convert.ToBase64String(body);
        }

        return new RecordedExchange(method.ToUpperInvariant(), Address(asked), null, null, (int)response.StatusCode, headers, text, base64, false);
    }

    /// <summary>The address as a recording keeps it: no user name, no parameter that names a credential, each secret the process knows replaced.</summary>
    private string Address(Uri uri)
    {
        var builder = new UriBuilder(uri) { UserName = "", Password = "", Fragment = "" };
        var kept = HttpRecording.Query(uri).Where(q => !HttpRecording.IsSecretQuery(q.Name)).Select(q => Uri.EscapeDataString(q.Name) + (q.Value.Length > 0 ? "=" + Uri.EscapeDataString(q.Value) : "")).ToList();
        builder.Query = string.Join("&", kept);
        return _redact(builder.Uri.AbsoluteUri);
    }

    private static bool IsText(MediaTypeHeaderValue? type)
    {
        var media = type?.MediaType?.ToLowerInvariant();
        return media is not null && (media.StartsWith("text/", StringComparison.Ordinal) || media.EndsWith("json", StringComparison.Ordinal) || media.EndsWith("xml", StringComparison.Ordinal)
            || media is "application/x-www-form-urlencoded" or "application/javascript");
    }

    private static string? Utf8(byte[] body)
    {
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(body); }
        catch (DecoderFallbackException)
        {
            // recovery: a body that is not UTF-8 is kept as base64
            return null;
        }
    }

    /// <summary>Reads at most <paramref name="room"/> bytes; <c>whole</c> is false when the stream had more, and the bytes read are then the start of it.</summary>
    private static async Task<(byte[] Body, bool Whole)> ReadUpToAsync(Stream stream, long room, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0) return (buffer.ToArray(), true);
            buffer.Write(chunk, 0, read);
            if (buffer.Length > room) return (buffer.ToArray(), false);
        }
    }

    /// <summary>The bytes already read from an answer, then the rest of it: what the caller reads when the answer was too large to keep.</summary>
    private sealed class PrefixedStream(byte[] prefix, Stream rest) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_position < prefix.Length)
            {
                var n = Math.Min(buffer.Length, prefix.Length - _position);
                prefix.AsSpan(_position, n).CopyTo(buffer);
                _position += n;
                return n;
            }

            return rest.Read(buffer);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position < prefix.Length) return Read(buffer.Span);
            return await rest.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) rest.Dispose();
            base.Dispose(disposing);
        }
    }
}
