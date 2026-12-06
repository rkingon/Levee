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
}
