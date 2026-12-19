using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Server;

namespace Levee.Identity;

/// <summary>
/// An address a first-party client's challenge proved, as the provider signs it for that client: its own type, so it's never
/// taken for an access or identity token, the challenge's id its <c>jti</c>. A client may read the address from it; only the
/// challenge's row, redeemed once, makes it a sign-in.
/// </summary>
internal static class Verifications
{
    public const string Type = "levee-verification+jwt";

    public const string Address = "levee_address";

    public const string Channel = "levee_channel";

    public static string Issue(OpenIddictServerOptions server, string issuer, string client, Guid challenge, CodeChannel channel, string address,
        DateTimeOffset at, DateTimeOffset until) =>
        new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = client,
            TokenType = Type,
            IssuedAt = at.UtcDateTime,
            NotBefore = at.UtcDateTime,
            Expires = until.UtcDateTime,
            SigningCredentials = server.SigningCredentials[0],
            Subject = new ClaimsIdentity([
                new Claim(JwtRegisteredClaimNames.Jti, challenge.ToString()),
                new Claim(Address, address),
                new Claim(Channel, ChannelName(channel)),
            ]),
        });

    /// <summary>
    /// The challenge a verification names, where this provider signed it for <paramref name="client"/> as one; its lifetime is the
    /// challenge row's to hold, read with the provider's own clock as it's redeemed.
    /// </summary>
    public static async Task<Guid?> ReadAsync(OpenIddictServerOptions server, string issuer, string client, string token)
    {
        if (token.Length is 0 or > 8192)
        {
            return null;
        }
        var validated = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            // The issuer it was signed under, exactly: a provider whose issuer changed since signs anew.
            ValidIssuer = issuer,
            ValidAudience = client,
            ValidTypes = [Type],
            ValidAlgorithms = [.. server.SigningCredentials.Select(c => c.Algorithm)],
            IssuerSigningKeys = [.. server.SigningCredentials.Select(c => c.Key)],
            ValidateIssuerSigningKey = true,
            ValidateLifetime = false,
            RequireExpirationTime = true,
        });
        return validated.IsValid && validated.SecurityToken is JsonWebToken jwt && Guid.TryParse(jwt.Id, out var id) ? id : null;
    }

    public static string ChannelName(CodeChannel channel) => channel == CodeChannel.Email ? "email" : "sms";
}
