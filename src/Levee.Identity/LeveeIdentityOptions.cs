using Microsoft.AspNetCore.Identity;

namespace Levee.Identity;

/// <summary>What of sign-in is the app's to choose; the rest is composed the same way in every app (<c>AddLeveeIdentity</c>).</summary>
public sealed class LeveeIdentityOptions
{
    /// <summary>How long an access token is honored: a web refreshes it before then with its refresh token.</summary>
    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>How long a refresh token lasts unused: how long a session outlives its last request.</summary>
    public TimeSpan RefreshTokenLifetime { get; set; } = TimeSpan.FromDays(14);

    /// <summary>The issuer tokens name; null takes the Host's own address, as each request reaches it.</summary>
    public Uri? Issuer { get; set; }

    /// <summary>Identity's own options: password rules, lockout's thresholds, what an account must confirm before signing in.</summary>
    public Action<IdentityOptions>? Identity { get; set; }

    /// <summary>How people sign in: each method the app supports, declared; what isn't declared has no page and stores nothing.</summary>
    public SignInMethods SignIn { get; } = new();
}
