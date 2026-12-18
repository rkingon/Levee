using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace Levee.Web;

/// <summary>
/// The cookies Levee.Web sets, each named for its web (<c>.Levee.Antiforgery.Acme.Admin</c>): an app's webs all run on
/// localhost in development, and a browser sends a host's cookies to every port, so one name two webs share is one web's
/// sign-in signing the other out. In Development each is named for its checkout as well: two checkouts of one web on
/// localhost each hold keys the other can't open, so each would read the other's cookie as one to clear.
/// </summary>
internal static partial class LeveeCookies
{
    public const string Antiforgery = "Antiforgery";

    public const string DevelopmentSignIn = "DevelopmentSignIn";

    /// <summary>A test's session, whole in its cookie (<c>LeveeWebSession</c>).</summary>
    public const string SignIn = "SignIn";

    /// <summary>A browser's credential for a session the store keeps, one cookie per session.</summary>
    public const string Session = "Session";

    /// <summary>A sign-in's one same-site step, taken (<see cref="GuestMerge.BounceAsync"/>).</summary>
    public const string Bounce = "Bounce";

    /// <summary>A first-party sign-in's flow in this browser, one cookie per flow (<see cref="FirstPartyFlow"/>).</summary>
    public const string SignInFlow = "SignInFlow";

    /// <summary>The sign-out page's one same-site step, taken (<c>GET</c> at <see cref="LeveeWebPaths.SignOut"/>).</summary>
    public const string SignOutStep = "SignOutStep";

    /// <summary>ASP.NET's own antiforgery cookie, named for the key ring rather than the web.</summary>
    private const string AspNetAntiforgery = ".AspNetCore.Antiforgery.";

    /// <param name="web">The web's application name, <c>IHostEnvironment.ApplicationName</c>.</param>
    public static string Name(string cookie, string web) => $".Levee.{cookie}.{NotInAName().Replace(web, "-")}";

    /// <summary>The cookie's name for this web, and in Development for its checkout, by where its content root is.</summary>
    public static string Name(string cookie, IHostEnvironment environment) => environment.IsDevelopment()
        ? Name(cookie, environment.ApplicationName) + "." + Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(environment.ContentRootPath)))))[..8]
        : Name(cookie, environment.ApplicationName);

    /// <summary>Whether an antiforgery cookie's name is still ASP.NET's default, not one the app chose.</summary>
    public static bool AspNetDefault(string? name) => name is null || name.StartsWith(AspNetAntiforgery, StringComparison.Ordinal);

    [GeneratedRegex("[^A-Za-z0-9._-]")]
    private static partial Regex NotInAName();
}
