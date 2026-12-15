using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Levee.Web.Tests;

/// <summary>
/// Over a store of the web's own, a rotated refresh token is ended however its replica goes: the provider's word that revoking
/// a token ends what it rotated into is required as the web starts, the token a refresh is claimed for stays where every
/// replica finds it, and a refresh no one published has that token revoked, with or without the browser.
/// </summary>
public sealed partial class SignInTests
{
    private PendingRevocations Revoker => _web!.Services.GetServices<IHostedService>().OfType<PendingRevocations>().Single();

    /// <summary>
    /// A provider that rotates each refresh token and, asked to revoke one, ends every token rotated from it: what the web's
    /// declaration says of it.
    /// </summary>
    private Func<string, Task<HttpResponseMessage>> Rotating(ConcurrentBag<string> revoked, Action? answering = null) => form =>
    {
        if (form.Contains("token_type_hint", StringComparison.Ordinal))
        {
            revoked.Add(System.Web.HttpUtility.ParseQueryString(form)["token"]!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
        if (form.Contains("refresh_token=next-refresh", StringComparison.Ordinal))
        {
            return Task.FromResult(revoked.Contains("first-refresh") || revoked.Contains("next-refresh") ? Refused() : Tokens("later-access", "later-refresh", 900));
        }
        answering?.Invoke();
        return Task.FromResult(Tokens("next-access", "next-refresh", 900));
    };

    [Fact]
    public async Task A_web_over_a_store_of_its_own_starts_only_once_it_says_its_provider_revokes_what_a_token_rotated_into()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => WebAsync(declares: false));

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:Authority"] = "https://identity.test/", ["Identity:ClientId"] = "web", ["Identity:ClientSecret"] = "web-secret",
        });
        builder.Services.AddAppSignIn();
        builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration);
        await using var overIdentity = builder.Build();
        overIdentity.MapLeveeSignIn();
        await overIdentity.StartAsync(Ct);

        Assert.StartsWith($"This web keeps its sessions in a store of its own ({nameof(MemorySessions)})", refused.Message, StringComparison.Ordinal);
        Assert.Contains("o.ProviderRevokesRotatedTokens = true", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rotation_whose_replica_stopped_before_the_store_kept_it_is_ended_by_another_replica_with_the_browser_gone()
    {
        var (revoked, rotated) = (new ConcurrentBag<string>(), false);
        _provider = Rotating(revoked, () => Volatile.Write(ref rotated, true));
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        var generation = (await StateAsync(cookie))!.Generation;
        _time.Advance(TimeSpan.FromMinutes(6));
        // The provider rotates the token; the store takes nothing more from the replica that asked.
        _sessions!.BeforeWrite = () => Volatile.Read(ref rotated) ? throw new InvalidOperationException("The store didn't answer.") : Task.CompletedTask;
        using (await SendAsync("/anyone", cookie, htmx: true))
        {
        }
        var claimed = await StateAsync(cookie);
        // That replica stops: the successor it held goes with it.
        _web!.Services.GetRequiredService<WebSessions>().Unpublished.Clear();
        _sessions.BeforeWrite = null;

        await Revoker.RevokeAsync(Ct);
        var early = revoked.ToList();
        _time.Advance(SessionRefreshes.Lifetime);
        await Revoker.RevokeAsync(Ct);

        Assert.NotNull(claimed!.Refreshing);
        Assert.Equal(generation, claimed.Generation);
        Assert.Empty(early);
        Assert.Equal(["first-refresh"], revoked.Distinct());
        // What it rotated into, which no replica ever kept, is ended with it.
        Assert.Equal(HttpStatusCode.BadRequest, (await _provider("grant_type=refresh_token&refresh_token=next-refresh")).StatusCode);
        var ended = await StateAsync(cookie);
        Assert.Equal((true, null), (ended!.Uncertain, ended.Unrevoked));
        Assert.Empty(await _sessions.RevokingAsync(Ct));
    }

    [Fact]
    public async Task A_refresh_published_in_time_leaves_another_replicas_revoker_nothing_to_end()
    {
        var revoked = new ConcurrentBag<string>();
        _provider = Rotating(revoked);
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        _time.Advance(TimeSpan.FromMinutes(6));

        using var refreshed = await SendAsync("/anyone", cookie, htmx: true);
        _time.Advance(SessionRefreshes.Lifetime);
        await Revoker.RevokeAsync(Ct);

        Assert.Equal("next-access", await refreshed.Content.ReadAsStringAsync(Ct));
        Assert.Empty(revoked);
        Assert.False((await StateAsync(cookie))!.Uncertain);
        Assert.Empty(await _sessions!.RevokingAsync(Ct));
    }

    [Fact]
    public async Task A_session_that_ends_while_its_refresh_is_claimed_keeps_the_claimed_token_to_revoke()
    {
        var revoked = new ConcurrentBag<string>();
        _provider = Rotating(revoked);
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        await using (var scope = _web!.Services.CreateAsyncScope())
        {
            // A replica's claim, its holder gone before anything was published.
            var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.Request.Headers.Cookie = cookie;
            var sessions = WebSessions.Of(http);
            Assert.True((await sessions.UpdateAsync((await sessions.LoadAsync(http)).Selected!, null,
                s => s with { Refreshing = new("gone", _time.GetUtcNow() + SessionRefreshes.Lifetime) }, Ct)).Written);
            // Its session ended before any revoker took the claim as abandoned.
            Assert.NotNull(await sessions.EndAsync(http, WebSessions.EndedHere));
        }

        var ended = await StateAsync(cookie);
        await Revoker.RevokeAsync(Ct);

        Assert.Equal(["first-refresh"], ended!.Unrevoked);
        Assert.Equal(["first-refresh"], revoked.Distinct());
    }

    [Fact]
    public async Task A_sign_outs_token_is_kept_while_the_provider_names_no_revocation_endpoint_and_revoked_once_it_does()
    {
        var revoked = new ConcurrentBag<string>();
        _provider = Rotating(revoked);
        await WebAsync();
        var configuration = _web!.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme).Configuration!;
        var named = configuration.RevocationEndpoint;
        configuration.RevocationEndpoint = null;
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        using (await SendAsync("/leave", cookie, method: HttpMethod.Post))
        {
        }
        await Revoker.RevokeAsync(Ct);
        var kept = await StateAsync(cookie);
        configuration.RevocationEndpoint = named;
        await Revoker.RevokeAsync(Ct);

        Assert.Equal(["first-refresh"], kept!.Unrevoked);
        Assert.Equal(["first-refresh"], revoked.Distinct());
        Assert.Null((await StateAsync(cookie))!.Unrevoked);
    }
}
