namespace Levee;

/// <summary>
/// Which authentication schemes sign-in offers as external logins: one definition, compiled into the Host's start (which
/// refuses an offered scheme no external logins declare, and external logins with none offered) and LEVEE280, so the build
/// refuses only what the start would.
/// </summary>
internal static class OfferedSchemes
{
    /// <summary>A scheme is offered where it carries a display name: the name the sign-in page shows it by.</summary>
    public static bool Offers(string? displayName) => !string.IsNullOrEmpty(displayName);
}
