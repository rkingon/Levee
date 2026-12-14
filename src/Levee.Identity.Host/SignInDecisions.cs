using System.Security.Claims;
using System.Text.Json;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using OpenIddict.Abstractions;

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
internal sealed partial class SignInDecisions(SignInMethods methods, Dispatcher dispatcher, IServiceProvider services, StaffUnit staff,
    [FromKeyedServices(IdentitySchema.Login)] NpgsqlDataSource identity, ILogger<SignInDecisions> log, StaffOptions? staffKept = null)
{
    public bool Declared => methods.Decider is not null;

    /// <summary>The kind the attempt is admitted as, null when it's refused; unanswered when the app couldn't say, which refuses nothing for good.</summary>
    public async Task<Decided> DecideAsync(SignInAttempt attempt, CancellationToken ct)
    {
        if (methods.Decider is not { } decider)
        {
            return new(attempt.Guest ? Caller.Guest : Caller.Person);
        }
        Guid? grant = null;
        if (!attempt.Guest)
        {
            try
            {
                var addresses = await VerifiedAddresses.OfAsync(services, new Dispatcher.Member(attempt.Subject), decider.Operation.Name, ct);
                var standing = await dispatcher.MemberStandingAsync(attempt.Subject, addresses, ct);
                grant = staffKept?.Declared == true ? await staff.MatchAsync(attempt.Subject, addresses, ct) : null;
                attempt = attempt with { Memberships = standing.Memberships, Invitations = standing.Invitations, Staff = grant is not null };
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
        var kind = (attempt.Guest, answered.Value) switch
        {
            (true, SignInAs.Guest) => Caller.Guest,
            (false, SignInAs.Person) => Caller.Person,
            (false, SignInAs.Staff) => Caller.Staff,
            _ => (Caller?)null,
        };
        // Staff by the platform's grant are held to it as each token is used; staff by the app's own data aren't Levee's to hold.
        return new(kind, StaffGrant: kind == Caller.Staff ? grant : null);
    }

    /// <summary>
    /// Whether the app admits <paramref name="attempt"/> to the client its sign-in is for, asked before a guest's work moves
    /// into the person, as the authorization request the sign-in returns to asks it: that request's client, found through
    /// the return addresses the provider's pages carry one inside another. A sign-in on the provider's own pages is for no
    /// client, so nothing's asked; one for a client that isn't registered (removed meanwhile, or none read) is refused, since
    /// no client could take it, whether or not the app declares a decision.
    /// </summary>
    public async Task<Admission> AdmitsAsync(HttpContext http, string returnUrl, SignInAttempt attempt, CancellationToken ct)
    {
        if (ClientOf(http.Request.PathBase, returnUrl) is not { } client)
        {
            return Admission.Admitted;
        }
        if (client.Length == 0 || await ThirdPartyAsync(client, ct) is not { } thirdParty)
        {
            return Admission.Refused;
        }
        if (methods.Decider is null)
        {
            return Admission.Admitted;
        }
        // As the authorization request asks a third-party client's: a delegate's tokens carry no session, and only a person consents.
        var decided = await DecideAsync(attempt with { Client = client, ThirdParty = thirdParty, Session = thirdParty ? null : attempt.Session }, ct);
        return decided switch
        {
            { Unanswered: true } => Admission.Unanswered,
            { Kind: null } => Admission.Refused,
            { Kind: not Caller.Person } when thirdParty => Admission.Refused,
            _ => Admission.Admitted,
        };
    }

    /// <summary>
    /// The client of the authorization request <paramref name="returnUrl"/> is, or that a page of the provider's own it goes
    /// on to returns to in turn (Register's passkey, through Code, then Passkeys); "" for an authorization request naming
    /// no one client, or a chain of the provider's pages longer than it's followed or naming two returns, whose client can't be
    /// read; null for an address that's neither.
    /// </summary>
    internal static string? ClientOf(PathString pathBase, string? returnUrl)
    {
        var (authorize, pages) = (pathBase.Add("/" + IdentityEndpoints.Authorize).Value, pathBase.Add("/" + SignInPages.Area + "/Account/").Value!);
        for (var depth = 0; depth < 4 && returnUrl is { Length: > 0 }; depth++)
        {
            var at = returnUrl.IndexOf('?', StringComparison.Ordinal);
            var (path, query) = at < 0 ? (Reached(returnUrl), []) : (Reached(returnUrl[..at]), QueryHelpers.ParseQuery(returnUrl[at..]));
            if (string.Equals(path.TrimEnd('/'), authorize, StringComparison.OrdinalIgnoreCase))
            {
                return query.TryGetValue(OpenIddictConstants.Parameters.ClientId, out var client) && client is [{ Length: > 0 } id] ? id : "";
            }
            // An app's own page's returnUrl is the app's to mean: only the provider's pages go on to theirs.
            if (!path.StartsWith(pages, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            if (!query.TryGetValue("returnUrl", out var next) || next.Count == 0)
            {
                return null;
            }
            // Two, and which the page goes on to is the page's binding's to say: none that can be read here.
            if (next is not [{ } inner])
            {
                return "";
            }
            returnUrl = inner;
        }
        return returnUrl is { Length: > 0 } ? "" : null;
    }

    /// <summary>
    /// Whether <paramref name="client"/> is a third party's, read from its row as it is now; null when none is registered. Never
    /// OpenIddict's entity cache, which a removal by another replica or the Tool doesn't reach.
    /// </summary>
    private async Task<bool?> ThirdPartyAsync(string client, CancellationToken ct)
    {
        await using var command = identity.CreateCommand("""select "Properties" from identity."OpenIddictApplications" where "ClientId" = $1""");
        command.Parameters.Add(new() { Value = client });
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }
        if (reader.IsDBNull(0))
        {
            return false;
        }
        using var properties = JsonDocument.Parse(reader.GetString(0));
        return properties.RootElement.ValueKind == JsonValueKind.Object && properties.RootElement.TryGetProperty(ThirdParty.Property, out var kind)
            && kind.ValueKind == JsonValueKind.String;
    }

    private static readonly Uri Here = new("https://levee.invalid/");

    /// <summary>
    /// The path a browser asks for, and the server routes, from one it's sent to: its dot segments resolved, a backslash read
    /// as a slash, its escapes undone; so <c>/connect/./authorize/</c> is the authorization endpoint, as OpenIddict takes it.
    /// </summary>
    internal static string Reached(string path) =>
        Uri.TryCreate(Here, path.Split('#')[0], out var resolved) ? Uri.UnescapeDataString(resolved.AbsolutePath) : path;

    /// <summary>The kind admitted; with <see cref="StaffGrant"/>, the platform's grant a staff session is held to.</summary>
    public readonly record struct Decided(Caller? Kind, bool Unanswered = false, Guid? StaffGrant = null);

    [LoggerMessage(LogLevel.Error, "o.SignIn.Decides made {Made}, not the declared {Declared}, so the sign-in is refused.")]
    private static partial void LogMisplaced(ILogger logger, string made, string declared);

    [LoggerMessage(LogLevel.Warning, "The memberships, invitations and staff grant {Operation} is asked with couldn't be read, so it isn't asked.")]
    private static partial void LogUnread(ILogger logger, Exception exception, string operation);

    [LoggerMessage(LogLevel.Warning, "The sign-in decision {Operation} answered {Code}: {Message}")]
    private static partial void LogFailed(ILogger logger, string operation, string code, string message);
}

/// <summary>What the app's decision answered for a sign-in a guest's work would move into (<see cref="SignInDecisions.AdmitsAsync"/>).</summary>
internal enum Admission
{
    Admitted,
    Refused,

    /// <summary>The app couldn't say just now: nothing refused for good.</summary>
    Unanswered,
}

/// <summary>
/// Levee's staff unit: a signing-in person matched to the platform's grant, and a staff token's grant asked after, each in a
/// platform unit of its own as the system subject that matches staff, so what it reads is the grant as it is now.
/// </summary>
internal sealed class StaffUnit(Dispatcher dispatcher)
{
    private static readonly SystemPrincipal Matcher = new(StaffText.Matcher);

    public Task<Guid?> MatchAsync(string subject, IReadOnlyList<string> addresses, CancellationToken ct) =>
        dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Matcher, "staff's match",
            (unit, token) => unit.GetRequiredService<IStaffStore>().MatchAsync(subject, addresses, token), ct);

    public Task<bool> LiveAsync(Guid grant, string subject, CancellationToken ct) =>
        dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true), Matcher, "a staff token's grant",
            (unit, token) => unit.GetRequiredService<IStaffStore>().LiveAsync(grant, subject, token), ct);

    /// <summary>A staff token's claim naming the platform's grant it was issued under, read as it's used.</summary>
    public const string Claim = "levee_staff";

    /// <summary>The platform's grant <paramref name="token"/> was issued under; null when it names none, or none that's a grant's id.</summary>
    public static Guid? HeldBy(ClaimsPrincipal token) => Guid.TryParse(token.GetClaim(Claim), out var grant) ? grant : null;
}
