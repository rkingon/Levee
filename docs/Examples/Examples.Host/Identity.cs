using System.Security.Claims;
using System.Text.Json;
using Levee.Identity;
using Microsoft.AspNetCore.Authentication;

namespace Examples.Host;

internal static class Identity
{
    // An app whose people sign in with an external provider validates its tokens instead of AddLeveeIdentity.
    public static void AddExternalProvider(this WebApplicationBuilder builder)
    {
        // begin-snippet: host-sign-in
        // The access token a web's sign-in saved and forwards, validated against the identity provider; its claims keep their names.
        builder.Services.AddAuthentication().AddJwtBearer(options =>
        {
            options.Authority = builder.Configuration["Identity:Authority"];
            options.Audience = builder.Configuration["Identity:Audience"];
            options.MapInboundClaims = false;
        });
        // end-snippet
    }

    // An app that trusts Google to vouch for the address an invitation names.
    public static void AddGoogleVouching(this WebApplicationBuilder builder)
    {
        // begin-snippet: vouched-email
        // Google's word on an email, as Google says to take it: verified, and its own mailbox or its Workspace domain's. It
        // matches an invitation and nothing else: never an account's address, which only a code confirms.
        builder.Services.AddLeveeIdentity(builder.Configuration, builder.Environment, o => o.SignIn
                .ExternalLogins()
                .EmailVouchedBy("Google", google => google.FindFirstValue("email_verified") == "true"
                    && google.FindFirstValue(ClaimTypes.Email) is { } email
                    && (email.EndsWith("@gmail.com", StringComparison.OrdinalIgnoreCase)
                        || google.FindFirstValue("hd") is { Length: > 0 } domain && email.EndsWith("@" + domain, StringComparison.OrdinalIgnoreCase))
                    ? email : null))
            .AddGoogle(google =>
            {
                google.ClientId = builder.Configuration["Google:ClientId"]!;
                google.ClientSecret = builder.Configuration["Google:ClientSecret"]!;
                // Google's handler maps neither; "true" only for a JSON true, so nothing else reads as verified.
                google.ClaimActions.MapCustomJson("email_verified",
                    user => user.TryGetProperty("email_verified", out var verified) && verified.ValueKind == JsonValueKind.True ? "true" : null);
                google.ClaimActions.MapJsonKey("hd", "hd");
            });
        // end-snippet
    }
}
