using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace Levee.Web;

/// <summary>
/// Who a live page was opened as, and who the browser holding it is signed in as now. A stream keeps the credential it
/// opened with, which the platform rechecks, but the browser's sign-in can change under it (signed out, or another member
/// in another tab), which only the browser's next request carries: so the page's <see cref="HxLive"/> says on the stream's
/// URL whom it was rendered for, the stream refuses to open as anyone else, and, as it goes, asks the browser every
/// <see cref="LeveeWebOptions.LiveRecheck"/> to say who it is now.
/// </summary>
internal static class LiveCaller
{
    /// <summary>The stream's query parameter: the digest of the caller the page was rendered for; absent for no one signed in.</summary>
    public const string Key = "levee-caller";

    /// <summary>Where the browser answers a recheck, under the web's path base: the stream's last word if it's someone else.</summary>
    public const string RecheckPath = "/_levee/live/recheck";

    /// <summary>A live page's stream asks the browser to answer a recheck: its data is the URL to fetch.</summary>
    public const string RecheckEvent = "levee:recheck";

    // What changes as the same sign-in is refreshed, not who it is.
    private static readonly HashSet<string> Passing = new(StringComparer.Ordinal)
    {
        "exp", "iat", "nbf", "auth_time", "sid", "session_state", "at_hash", "c_hash", "s_hash", "nonce", "jti",
    };

    private static readonly ConcurrentDictionary<string, Asked> Waiting = new(StringComparer.Ordinal);

    private sealed record Asked(string Caller, TaskCompletionSource<Error?> Answer);

    /// <summary>
    /// The caller as a digest of their claims (those that say who, not when), the same on every instance of the web; null for
    /// no one signed in.
    /// </summary>
    public static string? Of(ClaimsPrincipal? user)
    {
        // Any identity signed in, not only the first: a principal's first may be one that isn't.
        if (user is null || !user.Identities.Any(i => i.IsAuthenticated))
        {
            return null;
        }
        var claims = user.Claims.Where(c => !Passing.Contains(c.Type)).Select(c => $"{c.Type}\n{c.Value}").Order(StringComparer.Ordinal);
        return Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n\n", claims))).AsSpan(0, 16));
    }

    /// <summary>Why a stream for <paramref name="was"/> mustn't go on where the browser is <paramref name="now"/>, or null when it's the same caller.</summary>
    public static Error? Changed(string? was, string? now) => was == now ? null
        : Error.Of(ErrorKind.Unauthenticated, LeveeErrors.CallerChanged, now is null
            ? "You signed out since this page opened, so its live updates stopped."
            : "You signed in as someone else since this page opened, so its live updates for whoever opened it stopped.");

    /// <summary>A recheck the browser answers by fetching its token; answered with why the stream ends, or null to go on.</summary>
    public static (string Token, Task<Error?> Answered) Ask(string caller)
    {
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
        var asked = new Asked(caller, new TaskCompletionSource<Error?>(TaskCreationOptions.RunContinuationsAsynchronously));
        Waiting[token] = asked;
        return (token, asked.Answer.Task);
    }

    public static void Forget(string token) => Waiting.TryRemove(token, out _);

    /// <summary>
    /// The browser's answer, made as it's signed in now. A token this instance didn't ask (another's, or one forgotten) is no
    /// answer: the stream that asked it, unanswered, ends and opens again, and its opening checks.
    /// </summary>
    public static void Answer(string token, ClaimsPrincipal user)
    {
        if (Waiting.TryRemove(token, out var asked))
        {
            asked.Answer.TrySetResult(Changed(asked.Caller, Of(user)));
        }
    }
}
