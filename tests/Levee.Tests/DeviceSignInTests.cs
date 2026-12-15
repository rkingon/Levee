using System.Globalization;
using System.Net;
using System.Text;
using Levee.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Levee.Tests;

/// <summary>A device signing a person in: its code asked for, and its polling paced as the provider asks, to an answer.</summary>
public sealed class DeviceSignInTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-06T12:00:00Z", CultureInfo.InvariantCulture));
    private readonly List<(TimeSpan At, string Form)> _polls = [];
    private readonly Queue<Func<HttpResponseMessage>> _answers = new();

    private sealed class Provider(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request);
    }

    private static Func<HttpResponseMessage> Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        () => new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static Func<HttpResponseMessage> Error(string error) => Json($$"""{"error":"{{error}}"}""", HttpStatusCode.BadRequest);

    private readonly List<Uri> _asked = [];

    /// <summary>What the provider's discovery says, as Levee.Identity writes it for an issuer at <paramref name="issuer"/>.</summary>
    private static string Discovery(string issuer, string device = "connect/device", string token = "connect/token") =>
        $$"""{"issuer":"{{issuer}}","device_authorization_endpoint":"{{issuer.TrimEnd('/')}}/{{device}}","token_endpoint":"{{issuer.TrimEnd('/')}}/{{token}}"}""";

    private LeveeDeviceSignIn Device(string address = "https://identity.test/", string? discovery = null)
    {
        var start = _time.GetUtcNow();
        var provider = new Provider(async request =>
        {
            _asked.Add(request.RequestUri!);
            if (request.Method == HttpMethod.Get)
            {
                return request.RequestUri!.AbsolutePath.EndsWith("/.well-known/openid-configuration", StringComparison.Ordinal)
                    ? Json(discovery ?? Discovery(address))()
                    : new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            var form = await request.Content!.ReadAsStringAsync(Ct);
            _polls.Add((_time.GetUtcNow() - start, form));
            return _answers.Dequeue()();
        });
        return new LeveeDeviceSignIn(new Uri(address), "cli", provider) { Time = _time };
    }

    [Theory]
    [InlineData("https://example.test/auth")]
    [InlineData("https://example.test/auth/")]
    public async Task A_provider_mounted_under_a_path_is_asked_where_its_discovery_says(string address)
    {
        _answers.Enqueue(Json("""{"device_code":"device-secret","user_code":"WDJB-MJHT","verification_uri":"https://example.test/auth/account/Device","expires_in":600}"""));

        var started = await Device(address, Discovery("https://example.test/auth/", device: "oauth/device")).StartAsync(Ct);

        Assert.True(started.IsSuccess);
        Assert.Equal(["https://example.test/auth/.well-known/openid-configuration", "https://example.test/auth/oauth/device"], _asked.Select(u => u.AbsoluteUri));
    }

    [Fact]
    public async Task A_redirect_from_the_provider_is_followed_nowhere()
    {
        _answers.Enqueue(() => new HttpResponseMessage(HttpStatusCode.TemporaryRedirect) { Headers = { Location = new Uri("https://example.test/other/connect/token") } });

        var refreshed = await Device("https://example.test/auth/").RefreshAsync("refresh-secret", Ct);

        Assert.Equal(LeveeErrors.Unreachable, refreshed.Error!.Code);
        Assert.Single(_polls);
        Assert.DoesNotContain(_asked, u => u.AbsolutePath.StartsWith("/other", StringComparison.Ordinal));
    }

    [Fact]
    public void A_device_takes_no_transport_of_the_callers_only_a_proxy()
    {
        var taken = typeof(LeveeDeviceSignIn).GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.ParameterType).ToList();

        Assert.DoesNotContain(taken, t => typeof(HttpMessageHandler).IsAssignableFrom(t) || typeof(Delegate).IsAssignableFrom(t));
        Assert.Contains(typeof(IWebProxy), taken);
    }

    [Fact]
    public async Task A_redirect_is_followed_nowhere_by_the_devices_own_transport()
    {
        var (token, other) = (0, 0);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var provider = builder.Build();
        provider.MapGet("/auth/.well-known/openid-configuration", (HttpContext http) =>
            Results.Content(Discovery($"http://{http.Request.Host}/auth/"), "application/json"));
        provider.MapPost("/auth/connect/token", () =>
        {
            token++;
            return Results.Redirect("/auth/other", permanent: false, preserveMethod: true);
        });
        provider.MapPost("/auth/other", () =>
        {
            other++;
            return Results.Json(new { access_token = "a", expires_in = 60 });
        });
        await provider.StartAsync(Ct);
        using var device = new LeveeDeviceSignIn(new Uri(provider.Urls.Single() + "/auth/"), "cli");

        var refreshed = await device.RefreshAsync("refresh-secret", Ct);

        Assert.Equal(LeveeErrors.Unreachable, refreshed.Error!.Code);
        Assert.Equal((1, 0), (token, other));
    }

    [Fact]
    public async Task An_endpoint_of_another_mount_on_the_same_origin_is_sent_nothing()
    {
        var discovery = """{"issuer":"https://example.test/auth/","device_authorization_endpoint":"https://example.test/auth/connect/device","token_endpoint":"https://example.test/other/connect/token"}""";

        var refreshed = await Device("https://example.test/auth/", discovery).RefreshAsync("refresh-secret", Ct);

        Assert.Equal(LeveeErrors.Unreachable, refreshed.Error!.Code);
        Assert.Empty(_polls);
    }

    [Fact]
    public async Task Another_issuers_discovery_on_the_same_origin_is_sent_nothing()
    {
        var refreshed = await Device("https://example.test/auth/", Discovery("https://example.test/other/")).RefreshAsync("refresh-secret", Ct);

        Assert.Equal(LeveeErrors.Unreachable, refreshed.Error!.Code);
        Assert.Empty(_polls);
        Assert.Equal(["https://example.test/auth/.well-known/openid-configuration"], _asked.Select(u => u.AbsoluteUri));
    }

    private static DeviceAuthorization Code(int interval = 5, int expires = 600) =>
        new("device-secret", "WDJB-MJHT", new Uri("https://identity.test/Identity/Account/Device"), null,
            DateTimeOffset.Parse("2026-12-06T12:00:00Z", CultureInfo.InvariantCulture).AddSeconds(expires), TimeSpan.FromSeconds(interval));

    /// <summary>Runs <paramref name="waiting"/>, moving the clock a second at a time until it's answered.</summary>
    private async Task<T> AsTimePassesAsync<T>(Task<T> waiting)
    {
        while (!waiting.IsCompleted)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(1, Ct);
        }
        return await waiting;
    }

    [Fact]
    public async Task Starting_asks_for_a_refresh_token_and_answers_what_to_show()
    {
        _answers.Enqueue(Json("""{"device_code":"device-secret","user_code":"WDJB-MJHT","verification_uri":"https://identity.test/Identity/Account/Device","verification_uri_complete":"https://identity.test/Identity/Account/Device?user_code=WDJB-MJHT","expires_in":600}"""));

        var started = await Device().StartAsync(Ct);

        Assert.Contains("scope=offline_access", _polls.Single().Form, StringComparison.Ordinal);
        Assert.Equal(("WDJB-MJHT", "device-secret"), (started.Value.UserCode, started.Value.DeviceCode));
        Assert.Equal(TimeSpan.FromSeconds(5), started.Value.Interval);
        Assert.Equal(_time.GetUtcNow().AddMinutes(10), started.Value.Expires);
        Assert.NotNull(started.Value.VerificationUriComplete);
    }

    [Fact]
    public async Task Waiting_polls_at_its_interval_slower_when_asked_and_after_a_poll_that_didnt_arrive()
    {
        _answers.Enqueue(Error("authorization_pending"));
        _answers.Enqueue(Error("slow_down"));
        _answers.Enqueue(() => throw new HttpRequestException("timed out"));
        _answers.Enqueue(Json("""{"access_token":"the-persons","refresh_token":"next","expires_in":900}"""));

        var tokens = await AsTimePassesAsync(Device().WaitAsync(Code(), Ct));

        Assert.Equal(("the-persons", "next"), (tokens.Value.AccessToken, tokens.Value.RefreshToken));
        // 5s, then 5s more, then 10s (slowed down), then 20s (doubled after the poll that didn't arrive).
        Assert.Equal([5, 10, 20, 40], _polls.Select(p => (int)p.At.TotalSeconds));
        Assert.All(_polls, p => Assert.Contains("device_code=device-secret", p.Form, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Waiting_ends_when_the_person_denies_it_or_the_code_expires()
    {
        _answers.Enqueue(Error("access_denied"));
        var denied = await AsTimePassesAsync(Device().WaitAsync(Code(), Ct));
        _answers.Enqueue(Error("expired_token"));
        var expired = await AsTimePassesAsync(Device().WaitAsync(Code(), Ct));
        for (var i = 0; i < 3; i++)
        {
            _answers.Enqueue(Error("authorization_pending"));
        }
        var unanswered = await AsTimePassesAsync(Device().WaitAsync(Code(interval: 5, expires: 12), Ct));

        Assert.Equal((ErrorKind.Forbidden, LeveeErrors.DeviceDenied), (denied.Error?.Kind, denied.Error?.Code));
        Assert.Equal((ErrorKind.Unauthenticated, LeveeErrors.DeviceExpired), (expired.Error?.Kind, expired.Error?.Code));
        Assert.Equal((ErrorKind.Unauthenticated, LeveeErrors.DeviceExpired), (unanswered.Error?.Kind, unanswered.Error?.Code));
    }

    [Fact]
    public async Task Waiting_throws_the_callers_cancellation()
    {
        using var cancel = new CancellationTokenSource();
        var waiting = Device().WaitAsync(Code(), cancel.Token);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Empty(_polls);
    }

    [Fact]
    public async Task A_refresh_refused_is_a_sign_in_to_do_again()
    {
        _answers.Enqueue(Json("""{"access_token":"again","refresh_token":"after","expires_in":900}"""));
        _answers.Enqueue(Error("invalid_grant"));

        var refreshed = await Device().RefreshAsync("next", Ct);
        var refused = await Device().RefreshAsync("after", Ct);

        Assert.Equal("again", refreshed.Value.AccessToken);
        Assert.Contains("grant_type=refresh_token", _polls[0].Form, StringComparison.Ordinal);
        Assert.Equal((ErrorKind.Unauthenticated, LeveeErrors.Unauthenticated), (refused.Error?.Kind, refused.Error?.Code));
    }

    [Fact]
    public async Task Waiting_never_outlasts_the_code()
    {
        var expired = await Device().WaitAsync(Code(expires: 0), Ct);
        _answers.Enqueue(() => throw new HttpRequestException("timed out"));
        var slowed = await AsTimePassesAsync(Device().WaitAsync(Code(interval: 5, expires: 12), Ct));

        Assert.Equal(LeveeErrors.DeviceExpired, expired.Error?.Code);
        Assert.Equal(LeveeErrors.DeviceExpired, slowed.Error?.Code);
        // One poll at five seconds, then a wait cut to the code's last seven, not the doubled ten.
        Assert.Equal([5], _polls.Select(p => (int)p.At.TotalSeconds));
        Assert.Equal(DateTimeOffset.Parse("2026-12-06T12:00:12Z", CultureInfo.InvariantCulture), _time.GetUtcNow());
    }

    [Fact]
    public async Task A_code_answered_with_a_number_that_isnt_one_is_unreachable()
    {
        _answers.Enqueue(Json("""{"device_code":"d","user_code":"u","verification_uri":"https://identity.test/Identity/Account/Device","expires_in":"600"}"""));

        var started = await Device().StartAsync(Ct);

        Assert.Equal(LeveeErrors.Unreachable, started.Error?.Code);
    }
}
