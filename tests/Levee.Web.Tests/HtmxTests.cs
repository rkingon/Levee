using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web.Tests;

public sealed class HtmxTests
{
    [Fact]
    public void A_request_says_what_htmx_sent()
    {
        var http = Http.Context(htmx: true);
        http.Request.Headers["HX-Target"] = "notes";
        http.Request.Headers["HX-Trigger"] = "save";
        http.Request.Headers["HX-Trigger-Name"] = "text";
        http.Request.Headers["HX-Current-URL"] = "http://web/notes";

        Assert.True(http.Request.IsHtmx());
        Assert.True(http.Request.WantsFragment());
        Assert.Equal("notes", http.Request.HtmxTarget());
        Assert.Equal("save", http.Request.HtmxTrigger());
        Assert.Equal("text", http.Request.HtmxTriggerName());
        Assert.Equal("http://web/notes", http.Request.HtmxCurrentUrl());
    }

    [Theory]
    [InlineData("HX-Boosted")]
    [InlineData("HX-History-Restore-Request")]
    public void A_boosted_navigation_or_a_history_restore_wants_the_page(string header)
    {
        var http = Http.Context(htmx: true);
        http.Request.Headers[header] = "true";

        Assert.False(http.Request.WantsFragment());
    }

    [Fact]
    public void A_request_htmx_didnt_send_says_so()
    {
        var http = Http.Context();

        Assert.False(http.Request.IsHtmx());
        Assert.False(http.Request.WantsFragment());
        Assert.Null(http.Request.HtmxTarget());
    }

    [Fact]
    public async Task Events_add_up_into_one_trigger_header()
    {
        var http = Http.Context(htmx: true);
        http.Response.Trigger(Cleared).Trigger(LeveeEvents.Toast, new ToastDetail("Saved.")).Trigger(Saved, new NoteSaved("Ship it", 2));
        http.Response.HxRetarget("#form").HxReswap("outerHTML").HxPushUrl("/notes/1");

        await StartAsync(http);

        var triggers = JsonDocument.Parse(http.Response.Headers["HX-Trigger"].ToString()).RootElement;
        Assert.Equal(JsonValueKind.Null, triggers.GetProperty("notes-cleared").ValueKind);
        Assert.Equal("Saved.", triggers.GetProperty("levee:toast").GetProperty("message").GetString());
        Assert.Equal("info", triggers.GetProperty("levee:toast").GetProperty("kind").GetString());
        // camelCase, as the build's events.d.ts types it.
        Assert.Equal("""{"text":"Ship it","wordCount":2}""", triggers.GetProperty("note-saved").GetRawText());
        Assert.Equal("#form", http.Response.Headers["HX-Retarget"]);
        Assert.Equal("outerHTML", http.Response.Headers["HX-Reswap"]);
        Assert.Equal("/notes/1", http.Response.Headers["HX-Push-Url"]);
    }

    [Fact]
    public void Where_to_go_is_a_header_each()
    {
        var http = Http.Context(htmx: true);

        http.Response.HxLocation("/a").HxRedirect("/b").HxReplaceUrl("/c").HxRefresh();

        Assert.Equal("/a", http.Response.Headers["HX-Location"]);
        Assert.Equal("/b", http.Response.Headers["HX-Redirect"]);
        Assert.Equal("/c", http.Response.Headers["HX-Replace-Url"]);
        Assert.Equal("true", http.Response.Headers["HX-Refresh"]);
    }

    [Fact]
    public async Task A_sign_in_mid_page_hands_the_page_the_signed_in_callers_token()
    {
        var http = Http.Context(htmx: true, services => services.AddAntiforgery());
        var signedIn = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "ada")], "test"));

        http.RotateAntiforgery(signedIn);
        await StartAsync(http);

        Assert.Same(signedIn, http.User);
        var token = JsonDocument.Parse(http.Response.Headers["HX-Trigger"].ToString()).RootElement.GetProperty("levee:antiforgery").GetProperty("token").GetString();
        Assert.False(string.IsNullOrEmpty(token));
        Assert.Contains(".AspNetCore.Antiforgery", http.Response.Headers.SetCookie.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("note saved")]
    [InlineData("")]
    [InlineData("-saved")]
    public void An_event_a_listener_cant_name_is_refused(string name)
    {
        Assert.Throws<ArgumentException>(() => new HxEvent(name));
        Assert.Throws<ArgumentException>(() => new HxEvent<NoteSaved>(name));
    }

    private static readonly HxEvent Cleared = new("notes-cleared");

    private static readonly HxEvent<NoteSaved> Saved = new("note-saved");

    private sealed record NoteSaved(string Text, int WordCount);

    private static Task StartAsync(HttpContext http) => Http.StartAsync(http);
}
