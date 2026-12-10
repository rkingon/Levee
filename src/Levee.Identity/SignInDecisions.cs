using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Levee.Identity;

/// <summary>
/// The external login a provider's sign-in was proved by, kept where that sign-in is (its cookie's properties, then the
/// code and the refresh token, in no token a client reads), so the app's decision sees it at every issuance. Kept only where
/// the app decides; bounded, so neither the cookie nor a pending login's grows past what a browser keeps.
/// </summary>
internal static class SignInEvidence
{
    /// <summary>The cookie's property, and the code's and refresh token's claim, holding the login.</summary>
    public const string Login = "levee.login";

    /// <summary>The code's and refresh token's claim holding how the sign-in was proved.</summary>
    public const string Method = "levee.amr";

    public const int MostBytes = 2048;

    public static string Of(string provider, IEnumerable<Claim> claims) =>
        JsonSerializer.Serialize(new Kept(provider, [.. claims.Select(c => new[] { c.Type, c.Value })]));

    public static bool TooLarge(string evidence) => System.Text.Encoding.UTF8.GetByteCount(evidence) > MostBytes;

    public static ExternalSignIn? Read(string? evidence)
    {
        if (string.IsNullOrEmpty(evidence))
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<Kept>(evidence) is { Provider: { Length: > 0 } provider, Claims: { } claims }
                ? new(provider, [.. claims.Where(c => c is [_, _]).Select(c => new Claim(c[0], c[1], ClaimValueTypes.String, provider))])
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record Kept(string Provider, string[][] Claims);
}

/// <summary>
/// Asks the app who signs into which client, as what: its decision operation sent as the system, never cached; undeclared,
/// a person signs in as a person and a guest as a guest.
/// </summary>
internal sealed partial class SignInDecisions(SignInMethods methods, Dispatcher dispatcher, IServiceProvider services, ILogger<SignInDecisions> log)
{
    public bool Declared => methods.Decider is not null;

    /// <summary>The kind the attempt is admitted as, null when it's refused; unanswered when the app couldn't say, which refuses nothing for good.</summary>
    public async Task<Decided> DecideAsync(SignInAttempt attempt, CancellationToken ct)
    {
        if (methods.Decider is not { } decider)
        {
            return new(attempt.Guest ? Caller.Guest : Caller.Person);
        }
        if (!attempt.Guest)
        {
            try
            {
                var addresses = await VerifiedAddresses.OfAsync(services, new Dispatcher.Member(attempt.Subject), decider.Operation.Name, ct);
                var standing = await dispatcher.MemberStandingAsync(attempt.Subject, addresses, ct);
                attempt = attempt with { Memberships = standing.Memberships, Invitations = standing.Invitations };
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogUnread(log, e, decider.Operation.Name);
                return new(null, Unanswered: true);
            }
        }
        var operation = decider.Make(attempt);
        if (operation.GetType() != decider.Operation)
        {
            LogMisplaced(log, operation.GetType().Name, decider.Operation.Name);
            return new(null, Unanswered: true);
        }
        var answered = await dispatcher.SendAsync(operation, SignInCaller.Principal, ct);
        if (!answered.IsSuccess)
        {
            LogFailed(log, decider.Operation.Name, answered.Error.Code, answered.Error.Message);
            return new(null, Unanswered: true);
        }
        // A guest is a guest whatever the app answers, and a person never one: a kind the attempt can't be is a refusal.
        return new((attempt.Guest, answered.Value) switch
        {
            (true, SignInAs.Guest) => Caller.Guest,
            (false, SignInAs.Person) => Caller.Person,
            (false, SignInAs.Staff) => Caller.Staff,
            _ => null,
        });
    }

    public readonly record struct Decided(Caller? Kind, bool Unanswered = false);

    [LoggerMessage(LogLevel.Error, "o.SignIn.Decides made {Made}, not the declared {Declared}, so the sign-in is refused.")]
    private static partial void LogMisplaced(ILogger logger, string made, string declared);

    [LoggerMessage(LogLevel.Warning, "The memberships and invitations {Operation} is asked with couldn't be read, so it isn't asked.")]
    private static partial void LogUnread(ILogger logger, Exception exception, string operation);

    [LoggerMessage(LogLevel.Warning, "The sign-in decision {Operation} answered {Code}: {Message}")]
    private static partial void LogFailed(ILogger logger, string operation, string code, string message);
}
