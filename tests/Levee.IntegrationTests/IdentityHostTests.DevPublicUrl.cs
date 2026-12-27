using System.Net;
using System.Text.RegularExpressions;
using Levee.Identity;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.IntegrationTests;

/// <summary>
/// A Host dev serves at a tunnel's public URL (<c>dotnet levee dev --public-url</c>), for a phone: its dev provider answers there
/// too, and every sign-in, at localhost as well, only by the approval this machine gives the code its page shows.
/// </summary>
public sealed partial class IdentityHostTests
{
    private const string Tunnel = "https://ada-dev.trycloudflare.com/";

    private Task<Microsoft.AspNetCore.Builder.WebApplication> PublicHostAsync(Database db, ArmedCollector collector, string? issuer = Tunnel,
        Action<LeveeIdentityOptions>? identity = null, Action<Microsoft.Extensions.DependencyInjection.IServiceCollection>? also = null) =>
        DevHostAsync(db, Google(collector, also: also), identity: o =>
        {
            o.Variables = name => name == DevShapes.PublicUrlVariable ? Tunnel : Handed(name);
            o.Issuer = issuer is null ? null : new Uri(issuer);
            identity?.Invoke(o);
        });

    private static HttpClient At(Microsoft.AspNetCore.Builder.WebApplication app, string host)
    {
        var http = Client(app);
        http.DefaultRequestHeaders.Host = host;
        return http;
    }

    [GeneratedRegex("<strong>([A-Z2-7]{4})-([A-Z2-7]{4})</strong>")]
    private static partial Regex ShownCode();

    [Theory]
    [InlineData("ada-dev.trycloudflare.com", "https://ada-dev.trycloudflare.com/signin-google")]
    [InlineData("localhost", "https://localhost/signin-google")]
    public async Task While_a_public_url_is_served_a_sign_in_shows_its_code_and_no_form_and_continues_once_this_machine_approves_it(string host, string callback)
    {
        var db = await DatabaseAsync();
        var collector = new ArmedCollector();
        await using var app = await PublicHostAsync(db, collector);
        using var http = At(app, host);

        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
        var picker = Picker(challenged);
        using var waiting = await http.GetAsync(picker.TrimStart('/'), Ct);
        var shown = await waiting.Content.ReadAsStringAsync(Ct);
        var code = ShownCode().Match(shown) is { Success: true } m ? m.Groups[1].Value + m.Groups[2].Value : throw new InvalidOperationException(shown);
        collector.Armed = new DevSignInArm("ada@example.com", null, null, null) { Challenge = code };
        using var continued = await http.GetAsync(picker.TrimStart('/'), Ct);

        Assert.Equal(HttpStatusCode.OK, waiting.StatusCode);
        Assert.Null(FormTokenOf(shown));
        Assert.Contains($"dotnet levee dev signin --challenge {code[..4]}-{code[4..]} --as &lt;your-email&gt;", shown, StringComparison.Ordinal);
        Assert.Contains($"<meta http-equiv=refresh content={DevSignInPages.Refresh}>", shown, StringComparison.Ordinal);
        Assert.Contains($"<a href=\"{picker}\">continue</a>", shown, StringComparison.Ordinal);
        Assert.Equal(code, collector.Asked[0].Challenge);
        Assert.Equal(HttpStatusCode.Redirect, continued.StatusCode);
        Assert.Equal(callback, continued.Headers.Location!.GetLeftPart(UriPartial.Path));
        Assert.NotNull(System.Web.HttpUtility.ParseQueryString(continued.Headers.Location.Query)["code"]);
    }

    [Fact]
    public async Task An_approved_sign_in_whose_browser_was_held_from_the_app_shows_its_own_browser_the_way_back_and_no_other()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db, guests: false);
        var collector = new ArmedCollector();
        await using var app = await PublicHostAsync(db, collector);
        using var http = At(app, "ada-dev.trycloudflare.com");
        using var other = At(app, "ada-dev.trycloudflare.com");
        var authorize = "/connect/authorize?" + NativeAuthorization().Url;

        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", authorize));
        var picker = Picker(challenged);
        var shown = await ShownAsync(http, picker);
        var code = ShownCode().Match(shown) is { Success: true } m ? m.Groups[1].Value + m.Groups[2].Value : throw new InvalidOperationException(shown);
        collector.Armed = new DevSignInArm("ada@example.com", null, null, null) { Challenge = code };
        using var continued = await http.GetAsync(picker.TrimStart('/'), Ct);
        // The browser held the redirect on to the app, so its page refreshed once more.
        using var again = await http.GetAsync(picker.TrimStart('/'), Ct);
        var returning = await again.Content.ReadAsStringAsync(Ct);
        using var elsewhere = await other.GetAsync(picker.TrimStart('/'), Ct);

        Assert.Equal(HttpStatusCode.Redirect, continued.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.DoesNotContain("http-equiv=refresh", returning, StringComparison.Ordinal);
        Assert.Contains($"<a href=\"{authorize}\">return to it</a>", WebUtility.HtmlDecode(returning), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, elsewhere.StatusCode);
    }

    [Fact]
    public async Task While_a_public_url_is_served_an_arm_held_to_no_code_or_anothers_is_never_taken_and_a_post_is_refused()
    {
        var db = await DatabaseAsync();
        var collector = new ArmedCollector { Armed = new DevSignInArm("mallory@example.com", null, null, null) { Challenge = "AAAAAAAA" } };
        await using var app = await PublicHostAsync(db, collector);
        using var http = At(app, "ada-dev.trycloudflare.com");

        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
        var picker = Picker(challenged);
        using var waiting = await http.GetAsync(picker.TrimStart('/'), Ct);
        collector.Armed = new DevSignInArm("mallory@example.com", null, null, "web");
        using var again = await http.GetAsync(picker.TrimStart('/'), Ct);
        using var posted = await PostPickAsync(http, picker, "null", ("email", "mallory@example.com"));

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (waiting.StatusCode, again.StatusCode));
        Assert.NotNull(collector.Armed);
        Assert.Equal(HttpStatusCode.Forbidden, posted.StatusCode);
        Assert.Contains("takes no form", WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task While_a_public_url_is_served_a_name_neither_this_machines_nor_its_own_is_refused()
    {
        var db = await DatabaseAsync();
        await using var app = await PublicHostAsync(db, new ArmedCollector());
        using var http = At(app, "evil.example");

        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));

        Assert.Equal(HttpStatusCode.Redirect, challenged.StatusCode);
        Assert.Contains("/refused?why=Host", challenged.Headers.Location!.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_collector_that_hands_back_an_arm_held_to_no_code_signs_no_one_in()
    {
        var db = await DatabaseAsync();
        var collector = new UnreadingCollector { Armed = new DevSignInArm("mallory@example.com", null, null, null) };
        await using var app = await DevHostAsync(db, Google(collector), identity: o =>
        {
            o.Variables = name => name == DevShapes.PublicUrlVariable ? Tunnel : Handed(name);
            o.Issuer = new Uri(Tunnel);
        });
        using var http = At(app, "ada-dev.trycloudflare.com");

        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
        using var page = await http.GetAsync(Picker(challenged).TrimStart('/'), Ct);

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Matches(ShownCode(), await page.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>A collector of before approvals: it reads no code, and hands back whatever it's armed with.</summary>
    private sealed class UnreadingCollector : ArmedCollector
    {
        public override Task<DevSignInArm?> TakeAsync(DevSignInTake take, CancellationToken ct)
        {
            var armed = Armed;
            Armed = null;
            return Task.FromResult(armed);
        }
    }

    [Theory]
    [InlineData("https://localhost/", "its issuer is https://localhost/")]
    [InlineData("https://ada-dev.trycloudflare.com/auth/", "its issuer is https://ada-dev.trycloudflare.com/auth/")]
    [InlineData(null, "its issuer is unset")]
    public async Task While_a_public_url_is_served_an_issuer_of_another_refuses_the_start(string? issuer, string said)
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => PublicHostAsync(db, new ArmedCollector(), issuer));

        Assert.Contains($"dotnet levee dev serves the Host at {Tunnel} (--public-url), and {said}", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task While_a_public_url_is_served_third_parties_documents_arent_fetched_from_this_machine_and_the_start_says_so()
    {
        var db = await DatabaseAsync();
        var logged = new System.Collections.Concurrent.ConcurrentQueue<string>();

        await using var app = await PublicHostAsync(db, new ArmedCollector(), identity: o => o.ThirdPartyClients(localhost: true),
            also: s => s.AddLogging(l => l.AddProvider(new TestOutputLogs(logged.Enqueue))));

        Assert.False(ThirdParty.FetchesLocalhost(app.Services.GetRequiredService<LeveeIdentityOptions>(), app.Services));
        Assert.Contains(logged, l => l.Contains("so third-party clients' documents aren't fetched from this machine", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_sign_in_waiting_on_approval_says_its_code_where_dev_prints_the_Hosts_lines()
    {
        var db = await DatabaseAsync();
        var logged = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await using var app = await PublicHostAsync(db, new ArmedCollector(), also: s => s.AddLogging(l => l.AddProvider(new TestOutputLogs(logged.Enqueue))));
        using var http = At(app, "ada-dev.trycloudflare.com");

        using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Google"), ("ReturnUrl", "/"));
        var shown = await ShownAsync(http, Picker(challenged));
        var code = ShownCode().Match(shown) is { Success: true } m ? $"{m.Groups[1].Value}-{m.Groups[2].Value}" : throw new InvalidOperationException(shown);

        Assert.Single(logged, l => l.Contains($"dotnet levee dev signin --challenge {code} --as <your-email>", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_Host_signing_in_by_password_alone_still_has_its_issuer_held_to_the_public_url()
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => HostAsync(db, m => m.Passwords(), identity: o =>
        {
            o.Variables = name => name == DevShapes.PublicUrlVariable ? Tunnel : Handed(name);
            o.Issuer = new Uri("https://localhost/");
        }, environment: "Development"));

        Assert.Contains($"dotnet levee dev serves the Host at {Tunnel} (--public-url), and its issuer is https://localhost/", refused.Message, StringComparison.Ordinal);
    }
}
