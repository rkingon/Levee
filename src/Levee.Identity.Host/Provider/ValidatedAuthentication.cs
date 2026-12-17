using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Levee.Identity;

/// <summary>
/// ASP.NET Core's authentication, the Host's claims transformation run inside it as ever: what a staff delegate's token was
/// validated as is carried from the principal its validation marked to the one the transformation makes of it, changed in place,
/// copied or made anew, so the generated mapping makes the delegate of that result and of nothing the request merely carries.
/// </summary>
internal sealed class ValidatedAuthentication(IAuthenticationSchemeProvider schemes, IAuthenticationHandlerProvider handlers,
    IClaimsTransformation transform, IOptions<AuthenticationOptions> options)
    : AuthenticationService(schemes, handlers, new Carrying(transform), options)
{
    private sealed class Carrying(IClaimsTransformation inner) : IClaimsTransformation
    {
        public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            var transformed = await inner.TransformAsync(principal);
            StaffDelegation.Carry(principal, transformed);
            return transformed;
        }
    }
}

/// <summary>
/// A Host taking staff's connections authenticates through <see cref="ValidatedAuthentication"/>: an authentication service of
/// the app's own would make a staff delegate's transformed claims no one's at best, so it's refused as the Host starts.
/// </summary>
internal sealed class ValidatedAuthenticationAtStart : ILeveeStartCheck
{
    public static ValidatedAuthenticationAtStart Instance { get; } = new();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        // Development's challenges sit in front of it and authenticate through it.
        var authentication = services.GetService<IAuthenticationService>() is DevChallenges dev ? dev.Inner : services.GetService<IAuthenticationService>();
        return Task.FromResult<IReadOnlyList<string>>(services.GetService<LeveeIdentityOptions>()?.ThirdParty?.StaffConnections is null
            || authentication is ValidatedAuthentication
                ? []
                : [ValidatedAuthenticationChecks.Replaced.Format(authentication?.GetType().FullName ?? "none")]);
    }
}

internal static class ValidatedAuthenticationChecks
{
    public static readonly StartupCheck Replaced = new("Sign-in",
        "The Host takes staff's connections (t.Staff()), and its IAuthenticationService is {0}, not the one the Host's sign-in registers, which carries what a "
        + "staff connection's token was validated as through the Host's claims transformation: without it, a staff delegate couldn't be told from claims the "
        + "Host made since. Fix: remove the app's own IAuthenticationService registration; the app's IClaimsTransformation runs as before, inside the Host's.");
}
