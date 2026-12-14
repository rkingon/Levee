using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using Levee.AspNetCore;
using Levee.Generated;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Levee.Tests;

/// <summary>A caller its credential limits: an API key or a registered client, held to its access words and its scope key, whatever the policy grants.</summary>
public sealed record Limited(string Subject, string ScopeKey, IReadOnlySet<string> Access) : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal;

/// <summary>A third-party client acting for a member, in the one partition and with the words the member consented to.</summary>
public sealed record Acting(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal;

/// <summary>A person as a job restored them.</summary>
public sealed record Restored(string Subject) : Principal(Subject), IMemberPrincipal;

/// <summary>Grants everything, so what refuses is Levee's own.</summary>
internal sealed class GrantsAll : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult<Error?>(null);
}

/// <summary>The key table as the resolver reads it, in memory: what each test issues, revokes and sees touched.</summary>
internal sealed class KeyTable(TimeProvider time) : IApiKeyStore
{
    public ConcurrentDictionary<string, (StoredApiKey Key, bool Revoked, string Lead)> Rows { get; } = new();

    public int Touches;

    /// <summary>The leads the test Host declares: keys issued under acmek_, and ones under oldk_ still read.</summary>
    public static CredentialLeads Leads { get; } = new() { ApiKeys = new("acmek_", "oldk_") };

    public string Issue(string scope, params string[] access) => IssueUnder(Leads.ApiKeys!.Current, scope, access);

    public string IssueUnder(string lead, string scope, params string[] access)
    {
        var (prefix, key, hash) = ApiKeyText.Make(lead);
        Rows[prefix] = (new StoredApiKey(Guid.NewGuid(), hash, scope, access, null), false, lead);
        return key;
    }

    public void Revoke(string key) => Rows[key.Split('_')[1]] = Rows[key.Split('_')[1]] with { Revoked = true };

    public Task<StoredApiKey?> ResolveAsync(string lead, string prefix, CancellationToken ct) =>
        Task.FromResult(Rows.TryGetValue(prefix, out var row) && !row.Revoked && row.Lead == lead ? row.Key : null);

    public Task TouchAsync(Guid id, CancellationToken ct)
    {
        Interlocked.Increment(ref Touches);
        foreach (var (prefix, row) in Rows.Where(r => r.Value.Key.Id == id))
        {
            Rows[prefix] = row with { Key = row.Key with { LastUsedAt = time.GetUtcNow() } };
        }
        return Task.CompletedTask;
    }
}

public sealed class ApiKeyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly IReadOnlySet<string> Member = new HashSet<string> { "member" }.ToFrozenSet();

    private static Principal? FromKey(HttpContext http) => http.User.Identity?.IsAuthenticated != true
        ? new AnonymousPrincipal()
        : new Limited(http.User.FindFirstValue(LeveeClaims.Subject)!, http.User.FindFirstValue(LeveeClaims.Scope)!,
            http.User.FindAll(LeveeClaims.Access).Select(c => c.Value).ToFrozenSet());

    private static async Task<(WebApplication App, KeyTable Keys, FakeTimeProvider Time)> HostAsync(Func<HttpContext, Principal?> principal,
        TimeSpan? recheck = null)
    {
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-06T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var keys = new KeyTable(time);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<TimeProvider>(time)
            .AddSingleton<IAccessPolicy, GrantsAll>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddSingleton(keys)
            .AddScoped<IApiKeyStore>(services => services.GetRequiredService<KeyTable>())
            .AddLeveeOperations(builder.Configuration, o =>
            {
                o.CredentialLeads(KeyTable.Leads);
                o.SubscriptionKeepAlive = TimeSpan.FromMilliseconds(40);
                o.SubscriptionRecheck = recheck ?? TimeSpan.FromMinutes(1);
            });
        builder.Services.AddAuthentication(LeveeApiKeys.Scheme).AddLeveeApiKeys();
        var app = builder.Build();
        app.UseAuthentication();
        app.MapLeveeOperations(principal);
        await app.StartAsync(Ct);
        return (app, keys, time);
    }

    private static async Task<HttpStatusCode> HelloAsync(HttpClient http, string? key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "ops/probe.hello") { Content = JsonContent.Create(new { }) };
        if (key is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        using var response = await http.SendAsync(request, Ct);
        return response.StatusCode;
    }

    [Fact]
    public async Task A_key_that_doesnt_hold_is_refused_as_a_credential_never_answered_as_no_one()
    {
        var (app, keys, _) = await HostAsync(FromKey);
        await using var _ = app;
        using var http = app.GetTestClient();
        var good = keys.Issue("acme:live", "anyone");
        var revoked = keys.Issue("acme:live", "anyone");
        keys.Revoke(revoked);
        var unknown = ApiKeyText.Make("acmek_").Key;
        var wrong = good[..^4] + (good.EndsWith("AAAA", StringComparison.Ordinal) ? "BBBB" : "AAAA");

        Assert.Equal(HttpStatusCode.OK, await HelloAsync(http, null));
        Assert.Equal(HttpStatusCode.OK, await HelloAsync(http, good));
        Assert.Equal(HttpStatusCode.Unauthorized, await HelloAsync(http, unknown));
        Assert.Equal(HttpStatusCode.Unauthorized, await HelloAsync(http, wrong));
        Assert.Equal(HttpStatusCode.Unauthorized, await HelloAsync(http, revoked));
        // Not a key's shape: another scheme's, which this Host has none of, so no one.
        Assert.Equal(HttpStatusCode.OK, await HelloAsync(http, "not-a-key"));
    }

    [Fact]
    public async Task A_key_is_read_under_the_lead_it_was_issued_under_current_or_retired_and_under_no_other()
    {
        var (app, keys, _) = await HostAsync(FromKey);
        await using var _ = app;
        using var http = app.GetTestClient();
        var current = keys.Issue("acme:live", "anyone");
        var retired = keys.IssueUnder("oldk_", "acme:live", "anyone");
        var revokedRetired = keys.IssueUnder("oldk_", "acme:live", "anyone");
        keys.Revoke(revokedRetired);

        Assert.StartsWith("acmek_", current, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, await HelloAsync(http, current));
        // Issued before the app moved off its lead: still the key it was.
        Assert.Equal(HttpStatusCode.OK, await HelloAsync(http, retired));
        Assert.Equal(HttpStatusCode.Unauthorized, await HelloAsync(http, revokedRetired));
        // Its own lead alone, either way: one the app lists, presented with another's public id and secret, is no key.
        Assert.Equal(HttpStatusCode.Unauthorized, await HelloAsync(http, "oldk_" + current["acmek_".Length..]));
        Assert.Equal(HttpStatusCode.Unauthorized, await HelloAsync(http, "acmek_" + retired["oldk_".Length..]));
        // A lead the app doesn't list isn't a key's at all: another scheme's, which this Host has none of.
        Assert.Equal(HttpStatusCode.OK, await HelloAsync(http, "lvk_" + current["acmek_".Length..]));
    }

    [Fact]
    public async Task A_keys_use_is_recorded_once_an_hour()
    {
        var (app, keys, time) = await HostAsync(FromKey);
        await using var _ = app;
        using var http = app.GetTestClient();
        var key = keys.Issue("acme:live", "anyone");

        await HelloAsync(http, key);
        await HelloAsync(http, key);
        time.Advance(TimeSpan.FromMinutes(59));
        await HelloAsync(http, key);
        Assert.Equal(1, keys.Touches);
        time.Advance(TimeSpan.FromMinutes(2));
        await HelloAsync(http, key);
        Assert.Equal(2, keys.Touches);
    }

    [Fact]
    public async Task A_stream_opened_with_a_key_ends_once_the_key_is_revoked()
    {
        // The stream's caller is a member whose key opened it: the policy grants it; only the key's revocation ends it.
        var (app, keys, _) = await HostAsync(http => http.User.Identity?.IsAuthenticated == true ? new Member("ada", "acme") : null,
            recheck: TimeSpan.FromMilliseconds(150));
        await using var _ = app;
        using var http = app.GetTestClient();
        var key = keys.Issue("acme:live", "member");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        using var request = new HttpRequestMessage(HttpMethod.Get, "ops/probe.forever/events");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        var said = new List<string>();
        string? line;
        while ((line = await reader.ReadLineAsync(timeout.Token)) is not null)
        {
            said.Add(line);
            // Revoked once the item is read: revoked on the opening keepalive, a first item slower than the recheck is rightly never sent.
            if (line.Contains("data: {\"number\":1}", StringComparison.Ordinal))
            {
                keys.Revoke(key);
            }
        }

        Assert.Contains(said, l => l.Contains("data: {\"number\":1}", StringComparison.Ordinal));
        Assert.Contains(said, l => l.Contains("\"code\":\"unauthenticated\"", StringComparison.Ordinal));
    }

    private static ServiceProvider Dispatching()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Probe:Greeter"] = "en" }).Build();
        return new ServiceCollection().AddLogging().AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, GrantsAll>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(configuration)
            .BuildServiceProvider();
    }

    [Fact]
    public async Task A_limited_caller_runs_only_what_its_credential_was_issued_in_its_own_scope_key()
    {
        await using var services = Dispatching();
        var dispatcher = services.GetRequiredService<Dispatcher>();
        var live = new Limited("key-1", "acme:live", Member);

        var own = await dispatcher.SendAsync(new WhoAmI("acme:live"), live, Ct);
        var test = await dispatcher.SendAsync(new WhoAmI("acme:test"), live, Ct);
        var platform = await dispatcher.SendAsync(new Reset(), live with { Access = new HashSet<string> { "member", "platform" }.ToFrozenSet() }, Ct);
        var unscoped = await dispatcher.SendAsync(new Myself(), live, Ct);
        var ungranted = await dispatcher.SendAsync(new Hello(), live, Ct);

        Assert.True(own.IsSuccess, own.Error?.Message);
        Assert.True(unscoped.IsSuccess, unscoped.Error?.Message);
        Outcomes(test, ErrorKind.Forbidden, LeveeErrors.ScopeViolation);
        Outcomes(platform, ErrorKind.Forbidden, LeveeErrors.ScopeViolation);
        Outcomes(ungranted, ErrorKind.Forbidden, LeveeErrors.AccessNotGranted);
    }

    [Fact]
    public async Task A_limited_caller_is_listed_only_what_its_credential_was_issued()
    {
        await using var services = Dispatching();
        var dispatcher = services.GetRequiredService<Dispatcher>();

        var listed = await dispatcher.ListedAsync(new Limited("key-1", "acme:live", Member), dispatcher.Catalog.All, Ct);

        Assert.NotEmpty(listed.Value);
        Assert.All(listed.Value, o => Assert.Equal("member", o.Access));
    }

    [Fact]
    public async Task A_job_runs_held_to_the_limit_its_enqueuer_carried_whatever_it_is_restored_as()
    {
        await using var services = Dispatching();
        var dispatcher = services.GetRequiredService<Dispatcher>();
        var restored = new Member("ada", "acme");
        CredentialLimits.Keep(restored, Member, "acme");

        var granted = await dispatcher.SendAsync(new WhoAmI("acme"), restored, Ct);
        // Restored as a principal with no scope of its own, it's still held to its enqueuer's credential's.
        var elsewhere = await dispatcher.SendAsync(new WhoAmI("globex"), restored, Ct);
        var ungranted = await dispatcher.SendAsync(new Hello(), restored, Ct);
        var job = await dispatcher.SendAsync(new Hello(), new JobPrincipal("ada", false) { Access = Member }, Ct);

        Assert.True(granted.IsSuccess, granted.Error?.Message);
        Outcomes(ungranted, ErrorKind.Forbidden, LeveeErrors.AccessNotGranted);
        Outcomes(elsewhere, ErrorKind.Forbidden, LeveeErrors.ScopeViolation);
        Outcomes(job, ErrorKind.Forbidden, LeveeErrors.AccessNotGranted);
    }

    [Fact]
    public async Task A_delegate_and_work_restored_from_one_reach_no_scope_but_the_partition_consented_to()
    {
        await using var services = Dispatching();
        var dispatcher = services.GetRequiredService<Dispatcher>();
        var restored = new Restored("ada");
        CredentialLimits.Keep(restored, Member, "acme");

        // A member's own unscoped read (their memberships, their consents) is no delegate's, nor its job's.
        var unscoped = await dispatcher.SendAsync(new Myself(), new Acting("ada", "acme", "https://client.example/c.json", Member), Ct);
        var job = await dispatcher.SendAsync(new Myself(), restored, Ct);
        // A person, with nothing limiting them, still reads their own.
        var person = await dispatcher.SendAsync(new Myself(), new Restored("ada"), Ct);

        Outcomes(unscoped, ErrorKind.Forbidden, LeveeErrors.ScopeViolation);
        Outcomes(job, ErrorKind.Forbidden, LeveeErrors.ScopeViolation);
        Assert.True(person.IsSuccess, person.Error?.Message);
    }

    private static void Outcomes<T>(Result<T> result, ErrorKind kind, string code) =>
        Assert.Equal((kind, code), (result.Error?.Kind, result.Error?.Code));
}
