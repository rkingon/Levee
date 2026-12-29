using System.Collections.Frozen;
using System.Security.Cryptography;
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
}
