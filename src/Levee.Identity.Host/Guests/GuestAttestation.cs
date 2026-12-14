using System.Net;

namespace Levee.Identity;

/// <summary>
/// An app's check that a native app's guest is started by its own app on a real device (Apple's App Attest, Google's Play
/// Integrity), asked on every guest grant when one is registered (<c>services.AddScoped&lt;IGuestAttestation, ...&gt;()</c>),
/// a web's server's too. Its vendor, its keys and any challenge the app hands out first are the app's; Levee counts what it answers.
/// </summary>
public interface IGuestAttestation
{
    Task<GuestAttestation> AttestAsync(GuestAttempt attempt, CancellationToken ct);
}

/// <summary>
/// A guest grant to judge: the client asking, the token request's <c>levee_attestation</c> as a native app sent it (null when
/// it sent none, and always for a web's server, which checks its own evidence, a captcha, before it asks), and the address
/// counted: the one the Host sees, or a web's visitor's, which the web names.
/// </summary>
public sealed record GuestAttempt(string ClientId, string? Evidence, IPAddress? Address);

/// <summary>
/// What an attestation made of a guest grant: refused (no guest), unattested (counted per client address, as a web's guest is),
/// or attested by a device, counted per device instead.
/// </summary>
public sealed class GuestAttestation
{
    private GuestAttestation(bool refused, string? device) => (IsRefused, Device) = (refused, device);

    /// <summary>No guest: the grant answers <c>invalid_grant</c>.</summary>
    public static GuestAttestation Refused { get; } = new(refused: true, device: null);

    /// <summary>Not attested, and allowed: counted against <see cref="SignInMethods.GuestsPerAddressPerHour"/>.</summary>
    public static GuestAttestation Unattested { get; } = new(refused: false, device: null);

    /// <summary>
    /// Attested by the device <paramref name="deviceKey"/> names, a key the app derives from the attestation that stays the same
    /// for that device (App Attest's key id): counted against <see cref="SignInMethods.GuestsPerDevicePerHour"/>, kept only as a
    /// keyed hash.
    /// </summary>
    public static GuestAttestation Attested(string deviceKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceKey);
        return new(refused: false, deviceKey);
    }

    internal bool IsRefused { get; }

    internal string? Device { get; }
}
