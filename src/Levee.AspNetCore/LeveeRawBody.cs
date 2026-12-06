using System.Buffers;
using Microsoft.AspNetCore.Http;

namespace Levee.AspNetCore;

[Brief("A vendor's callback answered with what an operation returns (a synchronous webhook)",
    Shape = "A Projection route in MapLeveeApi's group, its LeveeBody<T> the vendor's payload; its caller the delegate the Host or Composition supplies: it reads Request.LeveeRawBodyAsync(maxBytes, ct), looks up the connection's secret, verifies the signature over those bytes (an HMAC compared with CryptographicOperations.FixedTimeEquals, or the vendor's public key over timestamp and payload), making the connection's principal, or null for 401. LeveeBody<T> binds the same bytes; a body over the cap is 413. Never a signature checked in the operation, a SystemPrincipal sending what a webhook says, or the stream read twice.",
    Index = "the caller delegate verifying `Request.LeveeRawBodyAsync(maxBytes, ct)`, the route's `LeveeBody<T>` the same bytes",
    Doc = "docs/clients.md#A webhook")]
public static class LeveeHttpRequestExtensions
{
    /// <summary>
    /// The request's body, read once and kept for the request, so a caller delegate verifies a signature over the bytes the
    /// route's <see cref="LeveeBody{T}"/> then binds. A body over <paramref name="maxBytes"/>, by its <c>Content-Length</c>
    /// or as it's read (chunked), throws <see cref="BadHttpRequestException"/> 413: a <c>MapLeveeApi</c> route answers it
    /// as a problem, a hand-written route answers it itself. A later call holds the kept bytes to its own cap.
    /// </summary>
    public static async ValueTask<ReadOnlyMemory<byte>> LeveeRawBodyAsync(this HttpRequest request, int maxBytes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        var body = await LeveeRawBody.ReadAsync(request, maxBytes, ct);
        return body.Length > maxBytes ? throw LeveeRawBody.TooLarge(maxBytes) : body;
    }
}

internal static class LeveeRawBody
{
    private static readonly object Kept = new();

    /// <summary>The body as first read, whoever read it: a delegate verifying it, or a route's <see cref="LeveeBody{T}"/>.</summary>
    public static async ValueTask<byte[]> ReadAsync(HttpRequest request, int maxBytes, CancellationToken ct)
    {
        if (request.HttpContext.Items.TryGetValue(Kept, out var kept) && kept is byte[] read)
        {
            return read;
        }
        if (request.ContentLength > maxBytes)
        {
            throw TooLarge(maxBytes);
        }
        using var body = new MemoryStream();
        var chunk = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            int got;
            while ((got = await request.Body.ReadAsync(chunk, ct)) > 0)
            {
                // Held as it arrives: a chunked body says no length up front.
                if (body.Length + got > maxBytes)
                {
                    throw TooLarge(maxBytes);
                }
                body.Write(chunk, 0, got);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
        var bytes = body.ToArray();
        request.HttpContext.Items[Kept] = bytes;
        return bytes;
    }

    public static BadHttpRequestException TooLarge(int maxBytes) =>
        new($"The body is over the {maxBytes} bytes this route reads: send less.", StatusCodes.Status413PayloadTooLarge);
}
