using Levee.Testing;

namespace Examples.Tests;

public static class WebSessions
{
    // begin-snippet: web-test-session
    // Signed in as the web's sign-in signs in, with no provider: the web's own cookie holding the caller's access token, which
    // each platform call the page makes forwards as its bearer.
    public static async Task SignInAsync(HttpRequestMessage request, IServiceProvider web) =>
        request.Headers.Add("Cookie", await LeveeWebSession.CookieAsync(web, "the-callers-token", ("sub", "ada"), ("levee_caller", "person")));
    // end-snippet
}
