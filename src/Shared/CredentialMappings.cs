using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// The credentials of the result a Levee entry point maps, read from the request that authenticated it: its default result,
/// a policy's merge of several schemes', or a result the route read by a scheme of its own.
/// </summary>
internal static class CredentialMappings
{
    /// <summary>The token a result carries, as the handler that validated it kept it in the result's properties.</summary>
    private const string Token = "access_token";

    /// <summary>
    /// The request's authenticated user's: the result its authentication, or its endpoint's policy, made it. A user set since
    /// (which takes the result with it) has none: its own claims are its caller.
    /// </summary>
    public static Task<CredentialMapping> DefaultAsync(HttpContext http) =>
        http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult is { } result && ReferenceEquals(result.Principal, http.User)
            ? OfAsync(http, result)
            : Task.FromResult(CredentialMapping.None);

    /// <summary>
    /// <paramref name="result"/>'s, for its principal: the credential its own token was validated as; else, where it's a
    /// policy's merge, those of the schemes it names, each as that scheme's handler answered this request (a scheme that forwards
    /// followed to the one it forwards to), never asked anew of the authentication service, with how many of them succeeded.
    /// </summary>
    public static async Task<CredentialMapping> OfAsync(HttpContext http, AuthenticateResult result)
    {
        if (Validated(http) is not { } validated || !result.Succeeded || result.Ticket is not { AuthenticationScheme: { Length: > 0 } named } ticket)
        {
            return CredentialMapping.None;
        }
        if (validated.Of(http, ticket.Properties.GetTokenValue(Token), named) is { } own)
        {
            return new([own], 1, result.Principal);
        }
        var succeeded = 0;
        var found = new List<ValidatedCredential>();
        foreach (var scheme in named.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (await AnsweredAsync(http, scheme) is { Succeeded: true, Ticket: { } answered })
            {
                succeeded++;
                if (validated.Of(http, answered.Properties.GetTokenValue(Token), answered.AuthenticationScheme) is { } credential)
                {
                    found.Add(credential);
                }
            }
        }
        return found.Count == 0 ? CredentialMapping.None : new(found, succeeded, result.Principal);
    }

    /// <summary>The request's credentials, made as the first of Levee's schemes validates one, and ended as the request is.</summary>
    public static void Add(HttpContext http, string token, ValidatedCredential credential)
    {
        if (http.Features.Get<RequestCredentials<HttpContext>>() is not { } validated || !validated.Holds(http))
        {
            validated = new RequestCredentials<HttpContext>(http);
            http.Features.Set(validated);
            http.Response.RegisterForDispose(new Ending(validated));
        }
        validated.Add(token, credential);
    }

    private static RequestCredentials<HttpContext>? Validated(HttpContext http) =>
        http.Features.Get<RequestCredentials<HttpContext>>() is { } validated && validated.Holds(http) ? validated : null;

    /// <summary>
    /// What <paramref name="scheme"/>'s handler answered this request, before any claims transformation: a handler authenticates
    /// once a request and keeps its answer, so this validates nothing again. One that forwards is followed as it forwards itself.
    /// </summary>
    private static async Task<AuthenticateResult?> AnsweredAsync(HttpContext http, string scheme)
    {
        var handlers = http.RequestServices.GetRequiredService<IAuthenticationHandlerProvider>();
        for (var hops = 0; hops < 8; hops++)
        {
            if (await handlers.GetHandlerAsync(http, scheme) is not { } handler)
            {
                return null;
            }
            if (Forwarded(handler, http, scheme) is not { } target)
            {
                return await handler.AuthenticateAsync();
            }
            scheme = target;
        }
        return null;
    }

    /// <summary>Where <paramref name="handler"/> forwards authentication, as ASP.NET Core's handler resolves it; null where it answers itself.</summary>
    private static string? Forwarded(IAuthenticationHandler handler, HttpContext http, string scheme)
    {
        // AuthenticationHandler<TOptions>.Options, public on every handler of ASP.NET Core's shape, whatever its options' type.
        var options = handler.GetType().GetProperties().FirstOrDefault(p => p.Name == "Options" && typeof(AuthenticationSchemeOptions).IsAssignableFrom(p.PropertyType))
            ?.GetValue(handler) as AuthenticationSchemeOptions;
        var target = options?.ForwardAuthenticate ?? options?.ForwardDefaultSelector?.Invoke(http) ?? options?.ForwardDefault;
        return target is null || string.Equals(target, scheme, StringComparison.OrdinalIgnoreCase) ? null : target;
    }

    private sealed class Ending(RequestCredentials<HttpContext> validated) : IDisposable
    {
        public void Dispose() => validated.End();
    }
}
