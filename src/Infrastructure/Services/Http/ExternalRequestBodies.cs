using System.Net;
using System.Net.Http.Json;
using System.Text;

namespace Infrastructure.Services.Http;

internal static class ExternalRequestBodies
{
    private const int StoredByteLimit = 32 * 1024;
    private const int TextReadLimit = 128 * 1024;
    private const int AiReadLimit = 512 * 1024;

    public static async Task<Snapshot> ReadRequestAsync(
        HttpContent content,
        string service,
        IReadOnlyCollection<string> secrets,
        CancellationToken cancellationToken)
    {
        if (!CanRead(content) || (content is not ByteArrayContent && content is not JsonContent))
        {
            return Metadata(content);
        }

        var limit = ReadLimit(service);
        if (content.Headers.ContentLength > limit)
        {
            return Metadata(content);
        }

        using var buffer = new BoundedBuffer(limit);
        try
        {
            await content.CopyToAsync(buffer, cancellationToken);
            return Capture(buffer.ToArray(), content, service, secrets);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Metadata(content);
        }
    }

    public static async Task<Snapshot> ReadResponseAsync(
        HttpResponseMessage response,
        string service,
        IReadOnlyCollection<string> secrets,
        CancellationToken cancellationToken)
    {
        var content = response.Content;
        var limit = ReadLimit(service);
        if (!CanRead(content) || content.Headers.ContentLength > limit ||
            (service == "S3" && response.Headers.Contains("x-amz-meta-title")))
        {
            return Metadata(content);
        }

        if (content is ByteArrayContent)
        {
            return await ReadRequestAsync(content, service, secrets, cancellationToken);
        }

        var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (buffer.Length <= limit)
        {
            var remaining = limit + 1 - (int)buffer.Length;
            var read = await stream.ReadAsync(chunk.AsMemory(0, Math.Min(remaining, chunk.Length)), cancellationToken);
            if (read == 0)
            {
                var body = buffer.ToArray();
                var replacement = new ByteArrayContent(body);
                CopyHeaders(content, replacement);
                response.Content = replacement;
                content.Dispose();
                return Capture(body, replacement, service, secrets);
            }

            buffer.Write(chunk, 0, read);
        }

        // The bounded prefix belongs to the caller's response even when it exceeds the journal limit.
        response.Content = new ReplayContent(content, buffer.ToArray());
        return Metadata(content);
    }

    public static Snapshot ReadBuffered(
        HttpContent content,
        string service,
        IReadOnlyCollection<string> secrets)
    {
        if (CanRead(content) && content is ByteArrayContent && content.Headers.ContentLength <= TextReadLimit)
        {
            var body = content.ReadAsByteArrayAsync();
            if (body.IsCompletedSuccessfully)
            {
                return Capture(body.Result, content, service, secrets);
            }
        }

        return Metadata(content);
    }

    public static Snapshot Metadata(HttpContent content)
    {
        if (content == null || content.Headers.ContentLength == 0)
        {
            return new Snapshot(null, false, null);
        }

        var mediaType = content.Headers.ContentType?.MediaType ?? "unknown type";
        var size = content.Headers.ContentLength is long length ? $"{length} bytes" : "unknown length";
        return new Snapshot($"[body omitted: {mediaType}, {size}]", true, null);
    }

    private static bool CanRead(HttpContent content)
    {
        if (content == null || content.Headers.ContentLength == 0 || content.Headers.ContentEncoding.Count > 0)
        {
            return false;
        }

        var mediaType = content.Headers.ContentType?.MediaType;
        return mediaType != null && mediaType != "text/event-stream" &&
            (mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ||
            mediaType.Contains("json", StringComparison.OrdinalIgnoreCase) ||
            mediaType.Contains("xml", StringComparison.OrdinalIgnoreCase) ||
            mediaType == "application/x-www-form-urlencoded");
    }

    private static int ReadLimit(string service)
    {
        return service is "OpenAI" or "Claude" ? AiReadLimit : TextReadLimit;
    }

    private static Snapshot Capture(byte[] body, HttpContent content, string service, IReadOnlyCollection<string> secrets)
    {
        if (body.Length == 0)
        {
            return new Snapshot(null, false, null);
        }

        var raw = Decode(body, content.Headers.ContentType?.CharSet);
        var sanitized = ExternalRequestCapture.SanitizeText(raw, content.Headers.ContentType?.MediaType, service, secrets);
        if (Encoding.UTF8.GetByteCount(sanitized) > StoredByteLimit)
        {
            var prefix = new byte[StoredByteLimit];
            Encoding.UTF8.GetEncoder().Convert(sanitized.AsSpan(), prefix.AsSpan(), true, out _, out var count, out _);
            return new Snapshot(Encoding.UTF8.GetString(prefix, 0, count), true, raw);
        }

        return new Snapshot(sanitized, false, raw);
    }

    private static string Decode(byte[] body, string charset)
    {
        if (string.IsNullOrEmpty(charset))
        {
            return Encoding.UTF8.GetString(body);
        }

        try
        {
            return Encoding.GetEncoding(charset.Trim('"')).GetString(body).TrimStart('\uFEFF');
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8.GetString(body);
        }
    }

    private static void CopyHeaders(HttpContent source, HttpContent target)
    {
        foreach (var header in source.Headers)
        {
            target.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
    }

    internal sealed class Snapshot
    {
        public Snapshot(string body, bool truncated, string raw)
        {
            Body = body;
            Truncated = truncated;
            Raw = raw;
        }

        public string Body { get; }

        public bool Truncated { get; }

        public string Raw { get; }
    }

    private sealed class ReplayContent : HttpContent
    {
        private readonly HttpContent _original;
        private readonly byte[] _prefix;

        public ReplayContent(HttpContent original, byte[] prefix)
        {
            _original = original;
            _prefix = prefix;
            CopyHeaders(original, this);
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext context)
        {
            return SerializeToStreamAsync(stream, context, CancellationToken.None);
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext context, CancellationToken cancellationToken)
        {
            await stream.WriteAsync(_prefix.AsMemory(), cancellationToken);
            var remainder = await _original.ReadAsStreamAsync(cancellationToken);
            await remainder.CopyToAsync(stream, cancellationToken);
        }

        protected override bool TryComputeLength(out long length)
        {
            var known = _original.Headers.ContentLength;
            length = known.GetValueOrDefault();
            return known.HasValue;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _original.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class BoundedBuffer : MemoryStream
    {
        private readonly int _limit;

        public BoundedBuffer(int limit)
        {
            _limit = limit;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            CheckLimit(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            CheckLimit(buffer.Length);
            base.Write(buffer);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            CheckLimit(count);
            return base.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            CheckLimit(buffer.Length);
            return base.WriteAsync(buffer, cancellationToken);
        }

        private void CheckLimit(int length)
        {
            if (Position + length > _limit)
            {
                throw new IOException("Outbound request body exceeds the journal limit.");
            }
        }
    }
}
