using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Identity;

/// <summary>
/// The words a staff consent's page showed as writes, carried in its own form (<see cref="ThirdParty.ShownField"/>), sealed to that
/// consent: what its answer is read against, so a word that became a write after the page was shown (a deploy, another tab) is
/// never granted from a box ticked when it read.
/// </summary>
internal static class ConsentShown
{
    private static IDataProtector Protector(HttpContext http) =>
        http.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector("Levee.Identity.ConsentShown");

    public static string Seal(HttpContext http, Guid consent, string application, IEnumerable<string> writes) =>
        Protector(http).Protect(string.Join(' ', [consent.ToString("N"), application, .. writes.Order(StringComparer.Ordinal)]));

    /// <summary>
    /// The writes <paramref name="consent"/>'s page showed for the client <paramref name="application"/>, as its form posted them back;
    /// none where the form carries no such field, one sealed for another consent or another application under the same client id (a
    /// client forgotten and known again since), or one that doesn't open (a page an earlier Host rendered): every write then reads as unshown.
    /// </summary>
    public static IReadOnlySet<string> Of(HttpContext http, Guid consent, string application)
    {
        if (!http.Request.HasFormContentType || http.Request.Form[ThirdParty.ShownField] is not [{ Length: > 0 } sealedText])
        {
            return FrozenSet<string>.Empty;
        }
        try
        {
            var opened = Protector(http).Unprotect(sealedText).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return opened is [var named, var client, .. var writes] && named == consent.ToString("N") && client == application
                ? writes.ToFrozenSet(StringComparer.Ordinal) : FrozenSet<string>.Empty;
        }
        catch (CryptographicException)
        {
            return FrozenSet<string>.Empty;
        }
    }

    /// <summary>
    /// What a member's consent page showed, sealed to that consent and client: the words it would grant at the partition chosen and the
    /// writes among them, and the partitions it listed. The answer is read against it, so nothing is granted that the page didn't
    /// show, and a choice the page listed that's gone since is shown again rather than refused.
    /// </summary>
    public static string Seal(HttpContext http, MemberShown shown) =>
        GrantProtector(http).Protect(JsonSerializer.Serialize(shown));

    /// <summary>
    /// What <paramref name="consent"/>'s member page showed for <paramref name="application"/>, as its form posted it back; null where it
    /// carries none, one for another consent or application, or one that doesn't open (a page an earlier Host rendered).
    /// </summary>
    public static MemberShown? Grant(HttpContext http, Guid consent, string application)
    {
        if (!http.Request.HasFormContentType || http.Request.Form[ThirdParty.ShownField] is not [{ Length: > 0 } sealedText])
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<MemberShown>(GrantProtector(http).Unprotect(sealedText)) is { } shown && shown.Consent == consent && shown.Application == application
                ? shown : null;
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Where a page of a member's partitions starts, sealed for the page's own selection, so a parent's key it sorts by is never
    /// in the page.
    /// </summary>
    public static string Seal(HttpContext http, ReachCursor cursor) => CursorProtector(http).Protect(JsonSerializer.Serialize(cursor));

    /// <summary>The cursor <paramref name="sealedText"/> holds; null where it's empty or doesn't open.</summary>
    public static ReachCursor? Cursor(HttpContext http, string sealedText)
    {
        if (sealedText.Length == 0)
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<ReachCursor>(CursorProtector(http).Unprotect(sealedText)) is { Partition.Length: > 0 } cursor ? cursor : null;
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// What a consent page's radio posts for <paramref name="key"/>, a choice as Levee keeps it: a partition's key as it is; a
    /// parent's (<see cref="ThirdParty.ParentChoice"/>) sealed to <paramref name="consent"/>, so the page carries no parent's key.
    /// </summary>
    public static string Wire(HttpContext http, Guid consent, string key) =>
        ThirdParty.ChosenParent(key) is { } parent
            ? ThirdParty.ParentChoice(Base64UrlEncode(ParentProtector(http, consent).Protect(System.Text.Encoding.UTF8.GetBytes(parent))))
            : key;

    /// <summary>
    /// The choice <paramref name="posted"/> makes, as Levee keeps it: a partition's key as posted, a parent's opened; null for
    /// none, or a parent's sealed to another consent or that doesn't open.
    /// </summary>
    public static string? Kept(HttpContext http, Guid consent, string? posted)
    {
        if (string.IsNullOrEmpty(posted))
        {
            return null;
        }
        if (ThirdParty.ChosenParent(posted) is not { } wire)
        {
            return posted;
        }
        try
        {
            return ThirdParty.ParentChoice(System.Text.Encoding.UTF8.GetString(ParentProtector(http, consent).Unprotect(Base64UrlDecode(wire))));
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null;
        }
    }

    private static string Base64UrlEncode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string text)
    {
        var padded = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '='));
    }

    private static IDataProtector ParentProtector(HttpContext http, Guid consent) =>
        http.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector("Levee.Identity.ConsentShown.Parent", consent.ToString("N"));

    private static IDataProtector CursorProtector(HttpContext http) =>
        http.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector("Levee.Identity.ConsentShown.Cursor");

    private static IDataProtector GrantProtector(HttpContext http) =>
        http.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector("Levee.Identity.ConsentShown.Member");
}

/// <summary>
/// What a member's consent page showed: <see cref="ConsentShown.Seal(HttpContext, MemberShown)"/>. <paramref name="Chosen"/> is the
/// choice whose words it showed, as Levee keeps it: a parent is granted only from the page that showed it chosen.
/// </summary>
internal sealed record MemberShown(Guid Consent, string Application, string[] Granted, string[] Writes, string[] Listed, string? Chosen = null)
{
    /// <summary>Whether <paramref name="granted"/>, with <paramref name="writes"/> among it, is what the page showed.</summary>
    public bool Shows(IReadOnlyCollection<string> granted, IReadOnlyCollection<string> writes) =>
        granted.Count == Granted.Length && granted.All(Granted.Contains) && writes.Count == Writes.Length && writes.All(Writes.Contains);
}
