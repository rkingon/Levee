using Levee.Web;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Examples.Web;

/// <summary>A web whose own page is where a browser whose session ended signs in again, in place of the provider's.</summary>
internal static class SignInAgainPage
{
    public static WebApplication Compose(WebApplicationBuilder builder)
    {
        // begin-snippet: web-sign-in-again
        // A browser whose session ended goes to the app's own page, ?returnUrl= the page it was on, never the provider's.
        builder.Services.AddLeveeWeb(o => o.Paths.SignInAgain = "/log-in");
        var app = builder.Build();
        // The page itself, at each step: where to go back to, and once a code is sent its flow, carried in the address.
        app.MapGet("/log-in", (string? returnUrl, string? flow) => new RazorComponentResult<Components.LogIn>(new { ReturnUrl = returnUrl, Flow = flow }));
        // The phone number posts to the page itself, the code to a step beneath it: both are the page's while a session ends.
        app.MapPost("/log-in", async ([FromForm] string? phone, [FromForm] string? returnUrl, HttpContext http, CancellationToken ct) =>
            await http.SendSignInCodeAsync(phone ?? "", ct) switch
            {
                { IsSuccess: false } refused => LeveeResults.Failure(refused.Error!),
                var sent => Results.LocalRedirect($"~/log-in{QueryString.Create("returnUrl", returnUrl ?? "").Add("flow", sent.Value.Flow)}"),
            });
        // Signed in, the guest's work merged: the web's sign-in sends the person straight back, the address held to the web's own.
        app.MapPost("/log-in/verify", async ([FromForm] string? code, [FromForm] string? flow, [FromForm] string? returnUrl,
            HttpContext http, CancellationToken ct) =>
            await http.SignInWithCodeAsync(code ?? "", flow, ct) is { IsSuccess: false } failed
                ? LeveeResults.Failure(failed.Error!)
                : Results.LocalRedirect($"~/sign-in{QueryString.Create("returnUrl", returnUrl ?? "")}"));
        // end-snippet
        return app;
    }

    public static WebApplication ComposeFirstPartyOnly(WebApplicationBuilder builder)
    {
        // begin-snippet: web-sign-in-first-party-only
        // Signed in only on the app's own page: no provider sign-in is mapped, and everywhere Levee would send a browser to
        // sign in it goes to /log-in, a guest's work still to be moved included.
        builder.Services.AddLeveeWeb(o => (o.Paths.SignIn, o.Paths.SignInAgain) = (null, "/log-in"));
        var app = builder.Build();
        // The page with no link to the provider's: there's none to sign in at.
        app.MapGet("/log-in", (string? returnUrl, string? flow) =>
            new RazorComponentResult<Components.LogIn>(new { ReturnUrl = returnUrl, Flow = flow, AnotherWay = false }));
        app.MapPost("/log-in", async ([FromForm] string? phone, [FromForm] string? returnUrl, HttpContext http, CancellationToken ct) =>
            await http.SendSignInCodeAsync(phone ?? "", ct) switch
            {
                { IsSuccess: false } refused => LeveeResults.Failure(refused.Error!),
                var sent => Results.LocalRedirect($"~/log-in{QueryString.Create("returnUrl", returnUrl ?? "").Add("flow", sent.Value.Flow)}"),
            });
        // Signed in: a guest's start leaves anyone signed in who they are and sends them straight back, the address held
        // to the web's own.
        app.MapPost("/log-in/verify", async ([FromForm] string? code, [FromForm] string? flow, [FromForm] string? returnUrl,
            HttpContext http, CancellationToken ct) =>
            await http.SignInWithCodeAsync(code ?? "", flow, ct) is { IsSuccess: false } failed
                ? LeveeResults.Failure(failed.Error!)
                : LeveeSignIn.SignInAsGuest(returnUrl));
        // end-snippet
        return app;
    }
}
