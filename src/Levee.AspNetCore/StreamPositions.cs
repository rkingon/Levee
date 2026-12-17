using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace Levee.AspNetCore;

/// <summary>
/// A resumable stream's positions as its reader holds them: the handler's own, sealed under the Host's key ring with what
/// it's bound to (<see cref="Dispatcher.ResumeBinding"/>) and when it stops holding (<see cref="LeveeOptions.SubscriptionResume"/>).
/// Opaque to the reader, who sends one back as <c>Last-Event-ID</c>; any replica sharing the key ring opens it.
/// </summary>
internal sealed class StreamPositions(IDataProtectionProvider protection, LeveeOptions options, TimeProvider time)
{
    /// <summary>The longest position a reader is handed, sealed: it's sent back as a header, and by a web in a URL.</summary>
    public const int MostToken = 2048;

    private readonly ITimeLimitedDataProtector _seal = protection.CreateProtector("Levee.SubscriptionPosition").ToTimeLimitedDataProtector();

    /// <summary><paramref name="position"/> sealed for its reader; null where it can't be sent whole, so the reader holds none.</summary>
    public string? Seal(string binding, string position)
    {
        if (position.Length > Resumable.MostPosition)
        {
            return null;
        }
        var token = _seal.Protect(JsonSerializer.Serialize(new Sealed(binding, position)), time.GetUtcNow() + options.SubscriptionResume);
        return token.Length <= MostToken ? token : null;
    }

    /// <summary>The handler's position <paramref name="token"/> holds, for a stream bound as <paramref name="binding"/>; null for anything else.</summary>
    public string? Open(string token, string binding)
    {
        if (token.Length > MostToken)
        {
            return null;
        }
        try
        {
            var opened = JsonSerializer.Deserialize<Sealed>(_seal.Unprotect(token, out var expires));
            return expires > time.GetUtcNow() && opened is { } held && CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(held.Binding), System.Text.Encoding.UTF8.GetBytes(binding)) ? held.Position : null;
        }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }

    private sealed record Sealed(string Binding, string Position);
}
