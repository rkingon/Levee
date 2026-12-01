using Azure.Identity;
using Levee;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Examples.Composition;

// begin-snippet: provider-oauth-key-ring
// The Key Vault key the key ring's keys are protected with, as settings: set everywhere but Development, which may keep
// its ring unprotected.
[Settings("KeyRing")]
internal sealed record KeyRingSettings(Uri? KeyId = null);

public static class KeyRingComposition
{
    // Connections' OAuth grants are encrypted with the app's key ring, which AddLeveePostgres's store keeps beside them: the
    // app named, so every node reads the same grants, and its keys protected by a key the database doesn't hold.
    public static IServiceCollection AddKeyRing(this IServiceCollection services, IHostEnvironment environment)
    {
        var keys = services.AddDataProtection().SetApplicationName("Acme.Billing");
        if (!environment.IsDevelopment())
        {
            keys.ProtectKeysWithAzureKeyVault(
                s => s.GetRequiredService<KeyRingSettings>().KeyId?.AbsoluteUri ?? throw new InvalidOperationException("KeyRing:KeyId isn't set: outside Development it names the Key Vault key the ring's keys are protected with."),
                _ => new DefaultAzureCredential());
        }
        return services;
    }
}
// end-snippet
