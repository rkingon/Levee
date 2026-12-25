using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace Levee.Identity;

/// <summary>
/// The dev provider's page, where a challenge it stands in for lands: who signs in (typed, or one picked lately), or, armed
/// by <c>dotnet levee dev signin</c>, no page at all. Mapped beside Identity's own pages, and only where the dev provider is
/// composed, so a Host deployed as it always is has no such route.
/// </summary>
internal static class DevSignInPages
{
    public static void Map(IEndpointRouteBuilder endpoints, string path)
    {
        endpoints.MapGet(path + "/refused", (HttpContext http, string? why) =>
            Page(http, StatusCodes.Status400BadRequest, "Not signed in", Enum.TryParse<DevSignIn.Refused>(why, out var refused) ? Said(refused) : Said(DevSignIn.Refused.Unmarked)))
            .AllowAnonymous().ExcludeFromDescription();
        endpoints.MapGet(path + "/{handle}", ShowAsync).AllowAnonymous().ExcludeFromDescription();
        endpoints.MapPost(path + "/{handle}", PickedAsync).AllowAnonymous().ExcludeFromDescription().DisableAntiforgery();
    }

    private static async Task<IResult> ShowAsync(HttpContext http, string handle, DevSignIn provider, DevSignInCollector collector, ExternalSchemes schemes)
    {
        if (!DevSignIn.LocalHost(http.Request.Host))
        {
            return Page(http, StatusCodes.Status400BadRequest, "Not signed in", Said(DevSignIn.Refused.Host));
        }
        var (pending, why) = provider.Find(http, handle);
        if (pending is null)
        {
            return Page(http, StatusCodes.Status400BadRequest, "Not signed in", Said(why!.Value));
        }
        var (people, _) = provider.People();
        // A login being added to an account is the person's to name, never a command's.
        if (!pending.Link && await collector.TakeAsync(new DevSignInTake(pending.Scheme, SchemeName.PartitionOf(pending.Scheme), pending.WebClient), http.RequestAborted) is { } armed
            && provider.Answer(handle, pending, DevPeople.Named(people, armed.As) ?? DevIdentity.Of(armed.As)) is { } back)
        {
            return Results.Redirect(back);
        }
        return await FormAsync(http, provider, provider.Offering(handle, pending, people), schemes, null, null);
    }

    private static async Task<IResult> PickedAsync(HttpContext http, string handle, DevSignIn provider, ExternalSchemes schemes)
    {
        var request = http.Request;
        if (!DevSignIn.LocalHost(request.Host))
        {
            return Page(http, StatusCodes.Status400BadRequest, "Not signed in", Said(DevSignIn.Refused.Host));
        }
        // The page sends no referrer, so a browser posts its form as Origin: null; the form's token is what proves the page.
        if (request.Headers.Origin.ToString() is { Length: > 0 } origin && origin != "null" && origin != request.Scheme + Uri.SchemeDelimiter + request.Host)
        {
            return Page(http, StatusCodes.Status403Forbidden, "Not signed in", Said(DevSignIn.Refused.Origin));
        }
        var (pending, why) = provider.Find(http, handle);
        if (pending is null)
        {
            return Page(http, StatusCodes.Status400BadRequest, "Not signed in", Said(why!.Value));
        }
        var form = await request.ReadFormAsync(http.RequestAborted);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(form[FormField].ToString()), Encoding.UTF8.GetBytes(FormToken(pending))))
        {
            return Page(http, StatusCodes.Status403Forbidden, "Not signed in", Said(DevSignIn.Refused.Origin));
        }
        var (who, problem) = form["person"].ToString() is { Length: > 0 } person ? Offered(person, pending.People)
            : form["pick"].ToString() is { Length: > 0 } pick ? Offered(pick, pending.Recent)
            : Typed(form["email"], form["subject"], form["name"], form["claims"]);
        if (who is null)
        {
            return await FormAsync(http, provider, pending, schemes, problem, form);
        }
        if (provider.Answer(handle, pending, who) is not { } back)
        {
            return Page(http, StatusCodes.Status400BadRequest, "Not signed in", Said(DevSignIn.Refused.Expired));
        }
        http.Response.Cookies.Delete(DevSignIn.BindingCookie(handle), new CookieOptions { Path = PickerOf(http) + "/" + handle });
        return Results.Redirect(back);
    }

    private static (DevIdentity? Who, string? Problem) Offered(string chosen, IReadOnlyList<DevIdentity> offered) =>
        int.TryParse(chosen, NumberStyles.None, CultureInfo.InvariantCulture, out var at) && at < offered.Count
            ? (offered[at], null)
            : (null, "That identity isn't among those offered: type one.");

    /// <summary>Who the form names: an email or a subject at least, the subject the email lower-cased where it's left empty.</summary>
    internal static (DevIdentity? Who, string? Problem) Typed(string? email, string? subject, string? name, string? claims)
    {
        List<KeyValuePair<string, string>> said = [];
        foreach (var line in (claims ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            var equals = line.IndexOf('=', StringComparison.Ordinal);
            var (type, value) = equals > 0 ? (line[..equals].Trim(), line[(equals + 1)..].Trim()) : ("", "");
            if (!ClaimFits(type, value))
            {
                return (null, $"\"{line}\" isn't a claim: one type=value a line, the type without spaces, the value {DevSignIn.LongestValue} characters at most.");
            }
            said.Add(new(type, value));
        }
        return Person(email, subject, name, said);
    }

    /// <summary>Who an email, a subject, a name and claims say, held as the form holds what's typed: a person declared, or one typed.</summary>
    internal static (DevIdentity? Who, string? Problem) Person(string? email, string? subject, string? name, IReadOnlyList<KeyValuePair<string, string>> claims)
    {
        email = Trimmed(email);
        subject = Trimmed(subject) ?? email?.ToLowerInvariant();
        if (subject is null)
        {
            return (null, "Name who signs in: an email, or a subject.");
        }
        if (new[] { email, subject, Trimmed(name) }.Any(v => v?.Length > DevSignIn.Longest || v?.Any(char.IsControl) == true))
        {
            return (null, $"An email, subject or name is one line of {DevSignIn.Longest} characters at most.");
        }
        if (email is not null && (email.IndexOf('@', StringComparison.Ordinal) is var at && (at <= 0 || at == email.Length - 1)))
        {
            return (null, $"{email} isn't an email: name@domain, or leave it empty and give a subject.");
        }
        if (claims.FirstOrDefault(c => !ClaimFits(c.Key, c.Value)) is { Key: not null } unfit)
        {
            return (null, $"{unfit.Key}={unfit.Value} isn't a claim: the type without spaces, the value {DevSignIn.LongestValue} characters at most.");
        }
        if (claims.FirstOrDefault(c => DevSignIn.Reserved.Contains(c.Key)) is { Key: { } reserved })
        {
            return (null, $"{reserved} is the provider's to say, or a field's above: {string.Join(", ", DevSignIn.Reserved.Order(StringComparer.Ordinal))} can't be claims here.");
        }
        if (claims.Count > DevSignIn.MostClaims)
        {
            return (null, $"{DevSignIn.MostClaims} claims at most.");
        }
        var named = Trimmed(name) ?? (email is null ? subject : email[..email.IndexOf('@', StringComparison.Ordinal)]);
        return (new DevIdentity(subject, email, named, claims), null);
    }

    private static bool ClaimFits(string type, string value) =>
        type.Length is > 0 and <= DevSignIn.Longest && !type.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) && value.Length <= DevSignIn.LongestValue
        && !value.Any(char.IsControl);

    internal const string FormField = "form";

    /// <summary>
    /// What the page's own form carries: a page of another port on this machine is same-site, so the binding cookie rides
    /// its post too, but it can't read this page to learn the token. Derived from the binding, so the binding stays in its cookie.
    /// </summary>
    internal static string FormToken(DevPending pending) =>
        Base64UrlEncoder.Encode(HMACSHA256.HashData(Encoding.UTF8.GetBytes(pending.Binding), "Levee dev sign-in form"u8));

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static async Task<IResult> FormAsync(HttpContext http, DevSignIn provider, DevPending pending, ExternalSchemes schemes, string? problem, IFormCollection? given)
    {
        var offered = await schemes.FindAsync(pending.Scheme, http.RequestAborted);
        var shown = offered?.DisplayName ?? pending.Scheme;
        var e = HtmlEncoder.Default;
        var body = new StringBuilder();
        body.Append(CultureInfo.InvariantCulture, $"<h1>Sign in with {e.Encode(shown)}</h1>");
        body.Append(CultureInfo.InvariantCulture,
            $"<p>Levee's dev provider stands in for {e.Encode(shown)} under <code>dotnet levee dev</code>: whoever you name here signs in through the app's own callback, "
            + $"and nothing is sent to {e.Encode(shown)}. To sign in with the real one, name it in <code>Identity:Dev:Real</code>.</p>");
        if (offered?.Supplied is { } supplied)
        {
            body.Append(CultureInfo.InvariantCulture, $"<p class=quiet>Issuer {e.Encode(supplied.Authority.OriginalString)}");
            if (SchemeName.PartitionOf(pending.Scheme) is { } tenant)
            {
                body.Append(CultureInfo.InvariantCulture, $", the tenant {e.Encode(tenant)}'s");
            }
            body.Append("</p>");
        }
        if (pending.Link)
        {
            body.Append("<p class=quiet>This adds a login to the account signed in.</p>");
        }
        if (problem is not null)
        {
            body.Append(CultureInfo.InvariantCulture, $"<p class=problem role=alert>{e.Encode(problem)}</p>");
        }
        var token = $"<input type=hidden name={FormField} value=\"{FormToken(pending)}\">";
        // The choices a form of their own, so Enter in a typed field submits what's typed, never the first choice.
        if (pending.People.Count > 0 || pending.Recent.Count > 0)
        {
            body.Append(CultureInfo.InvariantCulture, $"<form method=post>{token}");
        }
        if (pending.People.Count > 0)
        {
            body.Append("<p>People:</p><p>");
            for (var i = 0; i < pending.People.Count; i++)
            {
                var person = pending.People[i];
                var claims = string.Join(", ", person.Claims.Select(c => $"{c.Key}={c.Value}"));
                body.Append(CultureInfo.InvariantCulture,
                    $"<button name=person value={i}>{e.Encode(person.Name ?? person.Shown)} <span class=quiet>{e.Encode(claims.Length == 0 ? person.Shown : $"{person.Shown}, {claims}")}</span></button> ");
            }
            body.Append("</p>");
        }
        if (pending.Recent.Count > 0)
        {
            body.Append("<p>Lately:</p><p>");
            for (var i = 0; i < pending.Recent.Count; i++)
            {
                body.Append(CultureInfo.InvariantCulture, $"<button name=pick value={i}>{e.Encode(pending.Recent[i].Shown)}</button> ");
            }
            body.Append("</p>");
        }
        if (pending.People.Count > 0 || pending.Recent.Count > 0)
        {
            body.Append("</form><p>Or someone else:</p>");
        }
        if (provider.People().Problems is { Count: > 0 } unfit)
        {
            body.Append(CultureInfo.InvariantCulture, $"<p class=quiet>Not offered: {e.Encode(string.Join(" ", unfit))}</p>");
        }
        body.Append(CultureInfo.InvariantCulture, $"<form method=post>{token}");
        string Given(string field) => e.Encode(given?[field].ToString() ?? (field == "email" ? pending.Hint : null) ?? "");
        body.Append(CultureInfo.InvariantCulture, $"<label>Email <input name=email type=email autocomplete=off value=\"{Given("email")}\"></label>");
        body.Append(CultureInfo.InvariantCulture, $"<label>Subject <input name=subject autocomplete=off placeholder=\"the email, lower-cased\" value=\"{Given("subject")}\"></label>");
        body.Append(CultureInfo.InvariantCulture, $"<label>Name <input name=name autocomplete=off value=\"{Given("name")}\"></label>");
        body.Append(CultureInfo.InvariantCulture,
            $"<label>Claims, one type=value a line <textarea name=claims rows=4 placeholder=\"hd=acme.com&#10;email_verified=false\">{Given("claims")}</textarea></label>");
        body.Append("<p><button type=submit>Sign in</button></p></form>");
        return Page(http, problem is null ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest, $"Sign in with {shown}", body.ToString(), raw: true,
            sendsTo: pending.WebOrigin);
    }

    internal static string Said(DevSignIn.Refused why) => why switch
    {
        DevSignIn.Refused.Expired => "This sign-in has expired, or was answered already. Start again from the app.",
        DevSignIn.Refused.Unbound => "This sign-in began in another browser, or its cookie is gone. Start again from the app, in this browser.",
        DevSignIn.Refused.Origin => "This form was sent from another page than its own. Start again from the app.",
        DevSignIn.Refused.Host => "The dev provider answers only at localhost, a name under it, or a loopback address. Fix: open the app at http://localhost:<your-port>.",
        DevSignIn.Refused.Client => "The challenge named another client than its scheme's, so it isn't answered. Fix: leave the client id to the scheme's options; an event that changes it can't be stood in for.",
        DevSignIn.Refused.Callback => "The challenge named another callback than its scheme's on this origin, so it isn't answered. Fix: leave redirect_uri to the handler; an event that changes it can't be stood in for.",
        DevSignIn.Refused.Flow => "The challenge asked for another flow than the code, sent back by a GET, so it isn't answered. Fix: leave the response type and mode to Levee under dotnet levee dev.",
        DevSignIn.Refused.Scheme => "The challenge was for another scheme than the one it was sent to. Start again from the app.",
        _ => "This redirect to Levee's dev provider isn't a challenge Levee made, so it isn't answered. Start again from the app.",
    };

    private static string Policy(string nonce, string? sendsTo) =>
        $"default-src 'none'; style-src 'nonce-{nonce}'; form-action 'self'{(sendsTo is null ? "" : " " + sendsTo)}; frame-ancestors 'none'; base-uri 'none'";

    private static string PickerOf(HttpContext http) => (http.Features.Get<Microsoft.AspNetCore.Authentication.IAuthenticationFeature>()?.OriginalPathBase ?? http.Request.PathBase) + IdentityEndpoints.Paths(http).DevSignIn;

    /// <summary>A page of the provider's: nothing cached, sent on, framed or run; styled only by its own sheet.</summary>
    /// <param name="sendsTo">
    /// The web's origin its form's redirects end at: a browser holds every redirect after a form's post to the page's
    /// <c>form-action</c>, and the web runs on another port.
    /// </param>
    private static IResult Page(HttpContext http, int status, string title, string body, bool raw = false, string? sendsTo = null)
    {
        var nonce = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(16));
        var headers = http.Response.Headers;
        headers.CacheControl = "no-store";
        headers["Referrer-Policy"] = "no-referrer";
        headers["X-Frame-Options"] = "DENY";
        headers["X-Content-Type-Options"] = "nosniff";
        headers.ContentSecurityPolicy = Policy(nonce, sendsTo);
        var e = HtmlEncoder.Default;
        var html = $$"""
            <!doctype html><html lang=en><meta charset=utf-8><meta name=viewport content="width=device-width, initial-scale=1">
            <title>{{e.Encode(title)}} (dev)</title>
            <style nonce="{{nonce}}">body{font:16px/1.5 system-ui,sans-serif;max-width:32rem;margin:3rem auto;padding:0 1rem;color:#1b1b1f}label{display:block;margin:.75rem 0}input,textarea{display:block;width:100%;box-sizing:border-box;font:inherit;padding:.4rem}button{font:inherit;padding:.4rem .9rem;margin:.2rem 0}.quiet{color:#5c5c66}.problem{color:#a3141a}code{font-size:.9em}</style>
            <main>{{(raw ? body : $"<h1>{e.Encode(title)}</h1><p>{e.Encode(body)}</p>")}}</main>
            """;
        return Results.Content(html, "text/html; charset=utf-8", Encoding.UTF8, status);
    }
}
