using System.Net.Http.Headers;
using System.Text.Json;

namespace Levee;

/// <summary>A platform's failure answer, read back into its error the one way every reader does (Levee.Client, an app's own sender).</summary>
internal static class ProblemResponse
{
    public static async Task<Error> ReadAsync(HttpResponseMessage response, TimeProvider time, CancellationToken ct)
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
        // holds one, however much of its stream was read before. No problem runs to MaxBody, so a body past it is something
        // else answering, and isn't held: refused by its declared length before a byte is read, or as the buffer reaches it.
        byte[] body;
        try
        {
            if (response.Content.Headers.ContentLength > MaxBody)
            {
                return TooLarge(response, time);
            }
            await response.Content.LoadIntoBufferAsync(MaxBody, ct);
            if (response.Content.Headers.ContentLength > MaxBody)
            {
                return TooLarge(response, time);
            }
            body = await response.Content.ReadAsByteArrayAsync(ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Unreachable("The platform didn't answer in time.", RetryAfter(response.Headers.RetryAfter, time));
        }
        // A body cut off is an IOException (HttpIOException) as it's read; one that won't decode as its encoding says, an
        // InvalidDataException.
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException && !ct.IsCancellationRequested)
        {
            return Unreachable($"The platform's answer broke off: {e.Message}", RetryAfter(response.Headers.RetryAfter, time));
        }
        // Whoever answered (the platform, or a gateway in front of it) may say when to come back.
        var retryAfter = RetryAfter(response.Headers.RetryAfter, time);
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

    private static Error TooLarge(HttpResponseMessage response, TimeProvider time) =>
        Unreachable($"The platform answered {(int)response.StatusCode} with more than {MaxBody} bytes, which no problem of its own runs to.",
            RetryAfter(response.Headers.RetryAfter, time));

    /// <summary>When the platform says to come back: after a delay, or at a time, which is a delay from now.</summary>
    public static TimeSpan? RetryAfter(RetryConditionHeaderValue? header, TimeProvider time) =>
        header?.Delta ?? (header?.Date is { } at ? (at - time.GetUtcNow() is { Ticks: > 0 } wait ? wait : TimeSpan.Zero) : null);

    public static bool Is(HttpResponseMessage response, string mediaType) =>
        string.Equals(response.Content.Headers.ContentType?.MediaType, mediaType, StringComparison.OrdinalIgnoreCase);

    public static Error Unreachable(string message, TimeSpan? retryAfter) =>
        retryAfter is { } wait ? Error.Unavailable(LeveeErrors.Unreachable, message, wait) : Error.Unavailable(LeveeErrors.Unreachable, message);
}
