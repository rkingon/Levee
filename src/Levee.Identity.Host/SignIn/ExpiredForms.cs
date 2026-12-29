using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Core.Infrastructure;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Levee.Identity;

/// <summary>
/// A form on the sign-in pages whose antiforgery token no longer holds (another tab signed in or out since it rendered, the
/// browser's cookie gone) is the page it was on again, its token fresh and <see cref="Notice"/> shown, never a blank 400:
/// a post is never replayed, so the person sends it again. A script's request (its token in the header, or a passkey's
/// options) is told to reload.
/// </summary>
internal sealed class ExpiredForms : IAsyncAlwaysRunResultFilter
{
    public static readonly ExpiredForms Instance = new();

    /// <summary>The query a page is shown with again; the layout shows <see cref="Notice"/> for it.</summary>
    public const string Marker = "expired";

    /// <summary>
    /// A form posting to another page than its own names the page it's on (its own address, its return included), since what
    /// it posts can't say: Register's code form sends a return of its own making.
    /// </summary>
    public const string FormPage = "FormPage";

    public const string Notice = "This page expired. Please try again.";

    /// <summary>A script's request, or a form that can't be read: there's no page to show it again on.</summary>
    public const string Reload = "This page expired. Reload it and try again.";

    public static bool Shown(HttpContext http) => http.Request.Query[Marker] == "1";

    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        if (context.Result is IAntiforgeryValidationFailedResult && context.ActionDescriptor is PageActionDescriptor page)
        {
            context.Result = await AgainAsync(context, page.ViewEnginePath) is { } again
                ? new SeeOther(again)
                : new ContentResult { StatusCode = StatusCodes.Status400BadRequest, ContentType = "text/plain; charset=utf-8", Content = Reload };
        }
        await next();
    }

    /// <summary>
    /// The page the form was on, as its own GET shows it, from what the post carried, the page's own values alone; null for a
    /// script's request, or a form that can't be read.
    /// </summary>
    private static async Task<string?> AgainAsync(ResultExecutingContext context, string page)
    {
        var http = context.HttpContext;
        var header = http.RequestServices.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.HeaderName;
        if (!http.Request.HasFormContentType || header is not null && http.Request.Headers.ContainsKey(header) || Scripted(context, page))
        {
            return null;
        }
        IFormCollection form;
        try
        {
            form = await http.Request.ReadFormAsync(http.RequestAborted);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or BadHttpRequestException)
        {
            return null;
        }
        string? Posted(string name) => form.TryGetValue(name, out var value) && value is [{ Length: > 0 } one] ? one : null;
        var url = http.RequestServices.GetRequiredService<IUrlHelperFactory>().GetUrlHelper(context);
        // A consent's selection echoes its client's parameters, which may name anything: its consent is the address's alone.
        if (page == "/Account/Consent")
        {
            return Guid.TryParse((string?)http.Request.Query["id"], out var consent) ? Shown(http, url, page, new { id = consent }) : null;
        }
        var pages = SignInPages.Of(http);
        if (Posted(FormPage) is { } named && Addresses.Local(http, named) == named)
        {
            var path = Path(named);
            var back = Addresses.Local(http, QueryHelpers.ParseQuery(named[path.Length..]).FirstOrDefault(p => string.Equals(p.Key, "returnUrl", StringComparison.OrdinalIgnoreCase)).Value.ToString());
            // The page it names, while it's still routed (the Host may have dropped passkeys since), else the sign-in page.
            var registers = SignInPages.Is(path, http.Request.PathBase.Add(pages.Page(nameof(LeveeIdentityPages.Register))))
                && SignInPages.IsRouted(nameof(LeveeIdentityPages.Register), http.RequestServices.GetRequiredService<SignInMethods>(), thirdParty: false);
            return Shown(http, url, registers ? "/Account/Register" : "/Account/Login", new { returnUrl = back });
        }
        var returnUrl = Addresses.Local(http, Posted("ReturnUrl") ?? (string?)http.Request.Query["returnUrl"]);
        return page switch
        {
            "/Account/Code" when Posted("flow") is { } flow => Shown(http, url, page, new { flow }),
            "/Account/Passkeys" => Shown(http, url, page, new Dictionary<string, object?>
            {
                ["add"] = Posted("Add") == "true" ? true : null, ["returnUrl"] = returnUrl, [LoginProofs.Parameter] = Posted(LoginProofs.Parameter),
            }),
            "/Account/Login" or "/Account/Register" or "/Account/Logout" => Shown(http, url, page, new { returnUrl }),
            // Posted from the sign-in page (a code's first send, an external login), or from a page of an external login's own,
            // whose pending state may be another tab's newer one: the sign-in page reads it and changes nothing.
            "/Account/Code" or "/Account/ExternalLogin" => Shown(http, url, "/Account/Login", new { returnUrl }),
            "/Account/Device" => Shown(http, url, page, new { user_code = Posted("user_code") }),
            _ => Shown(http, url, page, new { }),
        };
    }

    /// <summary>
    /// A passkey's options on Levee's own page, which only <see cref="PasskeyScript"/> asks: it posts the form's fields, its
    /// token among them under whatever name the Host gives it, and no header, so a page shown again would reach it as JSON that
    /// isn't. The handler is named as Razor Pages selects it.
    /// </summary>
    private static bool Scripted(ResultExecutingContext context, string page)
    {
        if (context.ActionDescriptor is not CompiledPageActionDescriptor { ModelTypeInfo: { } model } || model.Assembly != typeof(ExpiredForms).Assembly)
        {
            return false;
        }
        var handler = Convert.ToString(context.RouteData.Values["handler"], System.Globalization.CultureInfo.InvariantCulture) is { Length: > 0 } routed ? routed
            : context.HttpContext.Request.Query.TryGetValue("handler", out var asked) ? asked[0] : null;
        return page is "/Account/Login" or "/Account/Register" && string.Equals(handler, "PasskeyOptions", StringComparison.OrdinalIgnoreCase)
            || page == "/Account/Passkeys" && string.Equals(handler, "Options", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A post the browser's cookie outdated as it was answered (another tab, or another browser, moved the account's stamp since
    /// it was sent): its page again, as a token that no longer holds is answered, changing nothing. A browser holding the newer
    /// sign-in sees the page; one signed out is asked to sign in.
    /// </summary>
    public static IActionResult Again(PageModel model) =>
        new SeeOther(Shown(model.HttpContext, model.Url, model.PageContext.ActionDescriptor.ViewEnginePath, new { }));

    /// <summary>
    /// A form posted to a route of the provider's rather than its own page (a consent's answer, to the authorization endpoint):
    /// the route names <paramref name="page"/>, the page it was on, since no page filter knows it.
    /// </summary>
    public static IResult Again(string page) => new SeeOther(page);

    private static string Path(string address) => address.IndexOfAny(['?', '#']) is var end and >= 0 ? address[..end] : address;

    private static string Shown(HttpContext http, IUrlHelper url, string page, object values)
    {
        var route = new Microsoft.AspNetCore.Routing.RouteValueDictionary(values) { ["area"] = SignInPages.Area, [Marker] = "1" };
        return url.Page(page, route) ?? Addresses.Local(http, null);
    }

    /// <summary>A post answered with the page to GET: 303, so no browser replays the post.</summary>
    private sealed class SeeOther(string location) : IActionResult, IResult
    {
        public Task ExecuteResultAsync(ActionContext context) => ExecuteAsync(context.HttpContext);

        public Task ExecuteAsync(HttpContext http)
        {
            http.Response.StatusCode = StatusCodes.Status303SeeOther;
            http.Response.Headers.Location = location;
            return Task.CompletedTask;
        }
    }
}
