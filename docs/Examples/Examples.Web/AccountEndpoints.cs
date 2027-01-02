using System.Security.Claims;
using Examples.Contracts;
using Levee.Client;
using Levee.Web;

namespace Examples.Web;

/// <summary>A person's own account, as the web ends it.</summary>
internal static class AccountEndpoints
{
    public static IEndpointRouteBuilder MapAccount(this IEndpointRouteBuilder app)
    {
        // begin-snippet: own-account-delete-web
        // Deleted, then signed out: the web's session ends with the account, and the browser lands on the web's sign-in. Refused (the
        // last owner of another tenant), neither their account nor their tenant has ended, and they stay signed in to read why.
        app.MapPost("/account/delete", async (HttpContext http, LeveeClient platform, CancellationToken ct) =>
            await platform.SendAsync(new DeleteAccount(http.User.FindFirstValue("sub")!), ct) is { IsSuccess: false } refused
                ? LeveeResults.Failure(refused.Error!)
                : LeveeSignIn.SignOut($"{http.Request.PathBase}/start"));
        // end-snippet
        return app;
    }
}
