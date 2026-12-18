using System.Net;

namespace Levee.Identity;

/// <summary>
/// An app's check that a public first-party client (a native app registered <c>firstParty: true</c>) is its own app on a real
/// device (Apple's App Attest, Google's Play Integrity), asked at every step of a first-party sign-in: the send, the
/// verification and the grant. A public client is refused every step while no attestation is registered
/// (<c>services.AddScoped&lt;IFirstPartyAttestation, ...&gt;()</c>). A confidential web is never asked: its secret is its proof.
/// </summary>
public interface IFirstPartyAttestation
{
    Task<FirstPartyAttestation> AttestAsync(FirstPartyAttempt attempt, CancellationToken ct);
}

/// <summary>Which step of a first-party sign-in an attestation is asked for.</summary>
public enum FirstPartyStep
{
    /// <summary>A code asked for an address.</summary>
    Send,

    /// <summary>The code checked: the address proved.</summary>
    Verify,

    /// <summary>The verification redeemed for a sign-in.</summary>
    SignIn,
}

/// <summary>
/// A step to judge: the client asking, its <c>levee_attestation</c> (at the token endpoint, <c>levee_attestation_token</c>), the
/// step, and <see cref="Request"/>, the digest of this very request the evidence must sign, so evidence made for another
/// step, input, challenge or provider is refused: base64url(SHA-256(UTF-8 of <c>levee-first-party/1\n{issuer}\n{step}\n{client_id}\n</c>
/// followed by the step's inputs: <c>{login_hint}</c> to send; <c>{sha256(auth_session)}\n{code}</c> to verify;
/// <c>{sha256(auth_session)}\n{sha256(verification)}\n{scope}</c> to sign in (<c>scope</c> as the request sends it, empty for
/// none), each hash base64url)), the step lower-cased. Replaying evidence is the verifier's to refuse, on every replica (App
/// Attest's counter, Play Integrity's nonce).
/// </summary>
public sealed class FirstPartyAttempt(string clientId, string evidence, FirstPartyStep step, string request, IPAddress? address)
{
    public string ClientId { get; } = clientId;

    public string Evidence { get; } = evidence;

    public FirstPartyStep Step { get; } = step;

    public string Request { get; } = request;

    /// <summary>The address the Host sees the request from.</summary>
    public IPAddress? Address { get; } = address;

    // Never the evidence: a log line or an exception's message would carry it.
    public override string ToString() => $"{nameof(FirstPartyAttempt)} {{ ClientId = {ClientId}, Step = {Step} }}";
}

/// <summary>What an attestation made of a step: refused, or attested by an instance of the app.</summary>
public sealed class FirstPartyAttestation
{
    private FirstPartyAttestation(string? instance) => Instance = instance;

    /// <summary>Not the app, or not this request: the step answers <c>unauthorized_client</c>.</summary>
    public static FirstPartyAttestation Refused { get; } = new(null);

    /// <summary>
    /// Attested by the app's instance <paramref name="instanceKey"/> names, a key the app derives from the attestation that stays
    /// the same for that installation (App Attest's key id): a challenge sent for one instance is verified and redeemed only by it.
    /// </summary>
    public static FirstPartyAttestation Attested(string instanceKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceKey);
        return new(instanceKey);
    }

    internal string? Instance { get; }

    public override string ToString() => Instance is null ? "Refused" : "Attested";
}
