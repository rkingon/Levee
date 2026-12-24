namespace Levee.Web;

/// <summary>Why a consent's begin or callback refused the browser.</summary>
public enum ConsentRefusal
{
    /// <summary>No one is signed in for the consent to act for, 401: they sign in, and begin again.</summary>
    SignInRequired,

    /// <summary>The begin's form no longer holds (rendered before a sign-in, or for someone else), 400: the page again renders one that does.</summary>
    FormExpired,

    /// <summary>The app's begin operation refused it, with its own status.</summary>
    NotBegun,

    /// <summary>
    /// The vendor sent back a browser that began no such consent, or whose consent ended or was begun again since, 400: begin
    /// again.
    /// </summary>
    NotThisBrowsers,

    /// <summary>The app's finish operation refused it, with its own status.</summary>
    NotFinished,
}

/// <summary>A consent that refused the browser, and the way back from it: a page of links alone.</summary>
public sealed class ConsentRefusedState
{
    internal ConsentRefusedState(ConsentRefusal refusal, string back, bool retryable, string traceId, string? reason = null) =>
        (Refusal, Back, Retryable, TraceId, Reason) = (refusal, back, retryable, traceId, reason);

    /// <summary>Why it refused.</summary>
    public ConsentRefusal Refusal { get; }

    /// <summary>
    /// Where the browser goes on from here: the return the app gave the consent's begin (its query and fragment as given, so a
    /// return carries nothing the page mayn't show), held beneath its mount as the way back from a finished consent is; else
    /// the mount's root, as where the browser began no such consent.
    /// </summary>
    public string Back { get; }

    /// <summary>
    /// A callback whose finish the key ring or the store didn't answer just now: the same address again in a moment (a reload)
    /// finishes it where nothing was spent, and where its code was spent already answers that it begins again. Otherwise
    /// <see cref="Back"/> begins again.
    /// </summary>
    public bool Retryable { get; }

    /// <summary>The request's trace id, as the log has it.</summary>
    public string TraceId { get; }

    /// <summary>
    /// In Development alone, the code and message of the operation's refusal (<c>scope.member: …</c>), so the person building
    /// the app sees why without the log; null in any other environment, and where no operation refused.
    /// </summary>
    public string? Reason { get; }
}
