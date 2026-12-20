using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Levee;

/// <summary>A platform's failure answer, read back into its error the one way every reader does (Levee.Client, an app's own sender).</summary>
internal static class ProblemResponse
{
    public static Task<Error> ReadAsync(HttpResponseMessage response, TimeProvider time, CancellationToken ct) => ReadAsync(response, time, ct, ct);

    /// <summary>
    /// The failure read within <paramref name="deadline"/>, the sender's own time for the answer: its running out is the
    /// platform out of reach, where <paramref name="ct"/>, the caller's, is thrown.
    /// </summary>
    public static async Task<Error> ReadAsync(HttpResponseMessage response, TimeProvider time, CancellationToken deadline, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.IsSuccessStatusCode)
        {
            throw new ArgumentException($"The response is {(int)response.StatusCode}, a success, which holds no failure to read. Fix: read a success's body as "
                + "its answer, and hand only a failure to Error.FromResponseAsync.", nameof(response));
        }
        ct.ThrowIfCancellationRequested();
        // Read whole before anything is judged: a body that breaks off is the platform out of reach whatever it claimed to be,
        // and a wait given as a time is measured from when the answer finished arriving. From the buffer where the response
        // holds one, however much of its stream was read before.
        byte[]? body;
        try
        {
            body = await BoundedAsync(response.Content, deadline);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Unreachable("The platform didn't answer in time.", RetryAfter(response.Headers.RetryAfter, time));
        }
        // A body cut off is an IOException (HttpIOException) as it's read; one that won't decode as its encoding says, an
        // InvalidDataException.
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException)
        {
            // A transport that breaks the read off as the caller cancels says so with its own exception.
            if (ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(e.Message, e, ct);
            }
            return Unreachable($"The platform's answer broke off: {e.Message}", RetryAfter(response.Headers.RetryAfter, time));
        }
        // Cancelled as the last of the body arrived: the caller's, whatever was read.
        ct.ThrowIfCancellationRequested();
        if (body is null)
        {
            return Unreachable($"The platform answered {(int)response.StatusCode} with more than {MaxBody} bytes, more than a failure is read to.",
                RetryAfter(response.Headers.RetryAfter, time));
        }
        // Whoever answered (the platform, or a gateway in front of it) may say when to come back.
        var retryAfter = RetryAfter(response.Headers.RetryAfter, time);
        // A credential refused before any operation read it (the Host's authentication, an authorization policy in front of the
        // operations) is answered by its status alone: the caller's to fix, not the platform out of reach to try again.
        if (body.Length == 0 && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return (response.StatusCode == HttpStatusCode.Unauthorized
                ? Error.Unauthenticated("The platform answered 401 with no problem: it doesn't accept the caller's credentials, or none was sent.")
                : Error.Forbidden(LeveeErrors.AccessNotGranted, "The platform answered 403 with no problem: it refuses the caller what was asked."))
                with { RetryAfter = retryAfter };
        }
        if (Is(response, "application/problem+json"))
        {
            try
            {
                // As a stream, whose reader skips a byte order mark a span's wouldn't.
                using var content = new MemoryStream(body, writable: false);
                if (await JsonSerializer.DeserializeAsync<ProblemView>(content, LeveeJson.Answers, ct) is { } problem)
                {
                    return ContractWire.ReadProblem(problem, (int)response.StatusCode, retryAfter, message => Unreachable(message, retryAfter));
                }
            }
            catch (JsonException)
            {
            }
        }
        return Unreachable($"The platform answered {(int)response.StatusCode} with no problem of its own.", retryAfter);
    }

    /// <summary>The most of a failure's body read: a problem is a few fields, a field's errors among them.</summary>
    internal const int MaxBody = 1024 * 1024;

    private const int FirstRead = 16 * 1024;

    /// <summary>
    /// The body, or null past <see cref="MaxBody"/>: refused by its declared length before a byte is read, else as what's
    /// copied passes it, whatever its length claims (a decompressed body's is none). Copied as the content copies itself, from
    /// its buffer where it holds one, however much of its stream an earlier read took.
    /// </summary>
    private static async Task<byte[]?> BoundedAsync(HttpContent content, CancellationToken ct)
    {
        if (content.Headers.ContentLength > MaxBody)
        {
            return null;
        }
        using var copied = new Capped((int)Math.Min(content.Headers.ContentLength ?? FirstRead, MaxBody));
        try
        {
            await content.CopyToAsync(copied, ct);
            // A copy whose last write outran the deadline is still past it.
            ct.ThrowIfCancellationRequested();
        }
        catch (PastCap)
        {
            return null;
        }
        return copied.ToArray();
    }

    /// <summary>What a body is copied into, refusing the write that would take it past <see cref="MaxBody"/>: written in order, never sought.</summary>
    private sealed class Capped(int capacity) : Stream
    {
        private readonly MemoryStream _held = new(capacity);

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public byte[] ToArray() => _held.ToArray();

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (_held.Length + buffer.Length > MaxBody)
            {
                throw new PastCap();
            }
            _held.Write(buffer);
        }

        public override void WriteByte(byte value) => Write([value]);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Write(buffer.AsSpan(offset, count));
            return Task.CompletedTask;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _held.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // Neither an IOException nor ObjectDisposedException, which HttpContent.CopyToAsync would wrap as the body breaking off.
    private sealed class PastCap : Exception;

    /// <summary>When the platform says to come back: after a delay, or at a time, which is a delay from now.</summary>
    public static TimeSpan? RetryAfter(RetryConditionHeaderValue? header, TimeProvider time) =>
        header?.Delta ?? (header?.Date is { } at ? (at - time.GetUtcNow() is { Ticks: > 0 } wait ? wait : TimeSpan.Zero) : null);

    public static bool Is(HttpResponseMessage response, string mediaType) =>
        string.Equals(response.Content.Headers.ContentType?.MediaType, mediaType, StringComparison.OrdinalIgnoreCase);

    public static Error Unreachable(string message, TimeSpan? retryAfter) =>
        retryAfter is { } wait ? Error.Unavailable(LeveeErrors.Unreachable, message, wait) : Error.Unavailable(LeveeErrors.Unreachable, message);
}
