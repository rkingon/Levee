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
        // Whoever answered (the platform, or a gateway in front of it) may say when to come back.
        var retryAfter = RetryAfter(response.Headers.RetryAfter, time);
        if (Is(response, "application/problem+json"))
        {
            try
            {
                // Whole, from the buffer where the response holds one, however much of its stream was read before.
                if (JsonSerializer.Deserialize<ProblemView>(await response.Content.ReadAsByteArrayAsync(ct), LeveeJson.Answers) is { } problem)
                {
                    return ContractWire.ReadProblem(problem, (int)response.StatusCode, retryAfter, message => Unreachable(message, retryAfter));
                }
            }
            catch (JsonException)
            {
            }
            // A body cut off is an IOException (HttpIOException) as it's read; one that won't decode as its encoding says, an
            // InvalidDataException.
            catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException && !ct.IsCancellationRequested)
            {
                return Unreachable($"The platform's answer broke off: {e.Message}", retryAfter);
            }
        }
        return Unreachable($"The platform answered {(int)response.StatusCode} with no problem of its own.", retryAfter);
    }

    /// <summary>When the platform says to come back: after a delay, or at a time, which is a delay from now.</summary>
    public static TimeSpan? RetryAfter(RetryConditionHeaderValue? header, TimeProvider time) =>
        header?.Delta ?? (header?.Date is { } at ? (at - time.GetUtcNow() is { Ticks: > 0 } wait ? wait : TimeSpan.Zero) : null);

    public static bool Is(HttpResponseMessage response, string mediaType) =>
        string.Equals(response.Content.Headers.ContentType?.MediaType, mediaType, StringComparison.OrdinalIgnoreCase);

    public static Error Unreachable(string message, TimeSpan? retryAfter) =>
        retryAfter is { } wait ? Error.Unavailable(LeveeErrors.Unreachable, message, wait) : Error.Unavailable(LeveeErrors.Unreachable, message);
}
