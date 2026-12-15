using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Examples.Contracts;
using Levee.Client;
using Microsoft.AspNetCore.DataProtection;

namespace Examples.Web;

/// <summary>
/// The member's browser's side of connecting their Acme Drive: the authorization request and its callback, one origin, so the
/// correlation that ties a callback to the browser that started it is this web's alone.
/// </summary>
internal static class DriveConsentEndpoints
{
    private const string Correlation = "__Host-drive-consent";

    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    // begin-snippet: consent-web
    // The attempt, PKCE's verifier and a nonce go in the state, protected and time-limited; the nonce in a cookie of this browser's,
    // so a callback this browser didn't start (a code another member's flow made) finishes nothing.
    public static IEndpointRouteBuilder MapDriveConsent(this IEndpointRouteBuilder app)
    {
        app.MapGet("/{tenant}/drive/{connection:guid}/connect", async (string tenant, Guid connection, HttpContext http, LeveeClient platform,
            IDataProtectionProvider keys, IConfiguration configuration, TimeProvider time, CancellationToken ct) =>
        {
            var started = new ConsentState(connection, tenant, Guid.CreateVersion7(time.GetUtcNow()), Random(), Random());
            if (!(await platform.SendAsync(new ConnectDrive(connection, tenant, started.Attempt), ct)).IsSuccess)
            {
                return Results.Problem("The connection couldn't be started.");
            }
            http.Response.Cookies.Append(Correlation, started.Nonce, new CookieOptions
            {
                HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/", MaxAge = Lifetime,
            });
            var state = Protector(keys).Protect(JsonSerializer.Serialize(started), Lifetime);
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(started.Verifier)));
            return Results.Redirect($"{configuration["AcmeDrive:AuthorizeUrl"]}?response_type=code&client_id={Uri.EscapeDataString(configuration["AcmeDrive:ClientId"]!)}"
                + $"&redirect_uri={Uri.EscapeDataString(configuration["AcmeDrive:RedirectUrl"]!)}&scope=files.read%20offline_access"
                + $"&state={Uri.EscapeDataString(state)}&code_challenge={challenge}&code_challenge_method=S256");
        });

        app.MapGet("/drive/callback", async (string code, string state, HttpContext http, LeveeClient platform, IDataProtectionProvider keys, CancellationToken ct) =>
        {
            var nonce = http.Request.Cookies[Correlation];
            http.Response.Cookies.Delete(Correlation, new CookieOptions { Secure = true, Path = "/" });
            if (Opened(keys, state) is not { } started || nonce is null
                || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(nonce), Encoding.ASCII.GetBytes(started.Nonce)))
            {
                return Results.BadRequest();
            }
            var consented = await platform.SendAsync(new ConsentDrive(started.Connection, started.Tenant, started.Attempt, code, started.Verifier), ct);
            return consented.IsSuccess ? Results.LocalRedirect($"~/{started.Tenant}/drive/{started.Connection}") : Results.Problem("The Drive wasn't connected.");
        });
        return app;
    }
    // end-snippet

    private sealed record ConsentState(Guid Connection, string Tenant, Guid Attempt, string Verifier, string Nonce);

    private static ITimeLimitedDataProtector Protector(IDataProtectionProvider keys) => keys.CreateProtector("examples.drive-consent").ToTimeLimitedDataProtector();

    private static ConsentState? Opened(IDataProtectionProvider keys, string state)
    {
        try
        {
            return JsonSerializer.Deserialize<ConsentState>(Protector(keys).Unprotect(state));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static string Random() => Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
