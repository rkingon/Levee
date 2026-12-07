using Levee.Identity;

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

// begin-snippet: guest-attestation
// A native app's guest, checked by the app's own vendor (App Attest, Play Integrity) before it's started: a device it vouches
// for is counted on its own, a grant with no evidence is counted by its address, and evidence that doesn't hold starts none.
internal sealed class DeviceAttestation(IDeviceVerifier verifier) : IGuestAttestation
{
    public async Task<GuestAttestation> AttestAsync(GuestAttempt attempt, CancellationToken ct)
    {
        if (attempt.Evidence is not { } evidence)
        {
            return GuestAttestation.Unattested;
        }
        return await verifier.DeviceAsync(attempt.ClientId, evidence, ct) is { } device ? GuestAttestation.Attested(device) : GuestAttestation.Refused;
    }
}
// end-snippet

/// <summary>The app's client of its attestation vendor: the device's stable key when the evidence holds, null when it doesn't.</summary>
internal interface IDeviceVerifier
{
    Task<string?> DeviceAsync(string clientId, string evidence, CancellationToken ct);
}
