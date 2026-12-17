using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features.Authentication;

namespace Levee;

/// <summary>
/// The credentials of the result a Levee entry point maps, read from the request that authenticated it: its default result,
/// a policy's merge of several schemes' (whose ticket names them all), or a result the route read by a scheme of its own.
/// </summary>
internal static class CredentialMappings
{
    /// <summary>The request's authenticated user's: the result its authentication, or its endpoint's policy, made it.</summary>
    public static async Task<CredentialMapping> DefaultAsync(HttpContext http)
    {
        // Only where one of Levee's schemes validated something has the request a credential to map; its default result is
        // read again only then (its handler answers what it answered), never asked of a Host that authenticates nothing.
        if (http.Features.Get<RequestCredentials>() is null)
        {
            return CredentialMapping.None;
        }
        var result = http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult ?? await http.AuthenticateAsync();
        return await OfAsync(http, result, http.User);
    }

    /// <summary>
    /// <paramref name="result"/>'s, as the request's authentication made it, for <paramref name="mapped"/> (its principal, unless
    /// the request's user stands for it): a policy's names every scheme it asked, each asked again (its handler answers what it
    /// answered) to count those that succeeded into it.
    /// </summary>
    public static async Task<CredentialMapping> OfAsync(HttpContext http, AuthenticateResult result, System.Security.Claims.ClaimsPrincipal? mapped = null)
    {
        if (http.Features.Get<RequestCredentials>() is not { } validated || !result.Succeeded || result.Ticket?.AuthenticationScheme is not { Length: > 0 } named)
        {
            return CredentialMapping.None;
        }
        var schemes = named.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var succeeded = 0;
        if (schemes.Length == 1)
        {
            succeeded = 1;
        }
        else
        {
            foreach (var scheme in schemes)
            {
                succeeded += (await http.AuthenticateAsync(scheme)).Succeeded ? 1 : 0;
            }
        }
        return new(validated.Of(schemes), succeeded, mapped ?? result.Principal);
    }

    /// <summary>The request's credentials, made as the first of Levee's schemes validates one.</summary>
    public static RequestCredentials Of(HttpContext http)
    {
        if (http.Features.Get<RequestCredentials>() is not { } validated)
        {
            validated = new RequestCredentials();
            http.Features.Set(validated);
        }
        return validated;
    }
}
