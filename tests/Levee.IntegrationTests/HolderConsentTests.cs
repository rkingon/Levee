using System.Net;
using System.Security.Claims;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Http;
using Levee.Oxbow;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A person's consent for an agent's connection, as the app's own role keeps it: begun and finished by a signed-in admin holding
/// none, for the agent's row alone, kept pending until the app confirms it in its own write, and from then on sent by the agent's
/// calls alone; and a consent the app decides on, confirmed with its write or not at all, rejected whatever it answers after.
/// </summary>
public sealed class HolderConsentTests : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Callback = "/agents/drive/callback";

    private static readonly Uri Site = new("https://app.test/");

    private readonly PostgresFixture _postgres;
    private readonly DirectoryInfo _ring = Directory.CreateTempSubdirectory("levee-ring-");
    private readonly SharedWire _api;
    private readonly SharedWire _tokens;
    private readonly System.Collections.Concurrent.ConcurrentQueue<(string Path, string? Authorization)> _sends = new();
    private int _issued;
    private WebApplication? _app;
    private readonly string _tenant = $"t{Guid.CreateVersion7():N}";

    public HolderConsentTests(PostgresFixture postgres)
    {
        _postgres = postgres;
        _api = new((request, _) =>
        {
            _sends.Enqueue((request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString()));
            return Task.FromResult(request.RequestUri!.AbsolutePath == "/me"
                ? SharedWire.Json(HttpStatusCode.OK, """{"email":"agent@acme.example"}""")
                : SharedWire.Json(HttpStatusCode.OK, """{"count":3}"""));
        });
        _tokens = new((_, _) =>
        {
            var n = Interlocked.Increment(ref _issued);
            return Task.FromResult(SharedWire.Token($"a-{n}", $"r-{n}"));
        });
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
        _api.Dispose();
        _tokens.Dispose();
        _ring.Delete(recursive: true);
    }

    private string Agent => $"agent:{_tenant}";

    private string Sibling => $"agent2:{_tenant}";

    private SignedInMember Admin(string session = "sid-1") => new($"admin-ada@{_tenant}", _tenant, session);

    private TenantAgent AsAgent(string? holder = null) => new($"agent@{_tenant}", _tenant, holder ?? Agent);

    private async Task<WebApplication> HostAsync()
    {
        if (await _postgres.CountAsync($"select count(*) from pg_class where relname = '{AgentLinksDb.Table}'") == 0)
        {
            await _postgres.ExecuteAsync(AgentLinksDb.Sql);
        }
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(_postgres.App));
        builder.Services.AddDbContext<AgentLinksDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddScoped<IAgentLinks, EfAgentLinks>();
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<AgentLinksDb>();
        builder.Services.RemoveAll<Microsoft.Extensions.Options.IValidateOptions<VersionedOperations>>();
        builder.Services.AddLeveeOxbow(_postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, AgentConsentAccess>();
        builder.Services.AddDataProtection().SetApplicationName("levee-holder-consent-tests").PersistKeysToFileSystem(_ring);
        builder.Services.AddAntiforgery();
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
        builder.Services.AddAuthorization();
        builder.Services.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("agent_drive_authorization_code"), _tokens);
        builder.Services.AddSingleton(new AgentDriveSettings(new Uri("https://auth.drive.test/oauth/authorize"), new Uri("https://auth.drive.test/oauth/token")));
        builder.Services.AddLeveeProvider<AgentDriveApi>(http => http.BaseAddress = new Uri("https://drive.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _api)
            .AddLeveeAuthorizationCode<AgentDriveSettings>(s => new AuthorizationCodeClient(s.AuthorizeUrl, s.TokenUrl, "app", "s3cret", new Uri(Site, Callback)));
        var app = _app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/sign-in/{subject}/{session}", async (string subject, string session, HttpContext http) =>
        {
            await http.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", subject), new Claim("tenant", _tenant), new Claim("sid", session)], "session")));
            return Results.Ok();
        });
        app.MapLeveeConsent("/{tenant}/agents/{agent}/links/{id:guid}", (string tenant, string agent, Guid id) => new ConnectAgentLink(id, tenant, agent), Callback,
            callback => new FinishAgentLink(callback), CookieAuthenticationDefaults.AuthenticationScheme,
            signedIn => new SignedInMember(signedIn.FindFirst("sub")!.Value, signedIn.FindFirst("tenant")!.Value, signedIn.FindFirst("sid")!.Value));
        await app.StartAsync(Ct);
        return app;
    }

    private Task<Result<T>> SendAsync<T>(IOperation<T> operation, Principal caller) =>
        _app!.Services.GetRequiredService<Dispatcher>().SendAsync(operation, caller, Ct);

    private static string Code() => $"code-{Guid.CreateVersion7():N}";

    private int Exchanges => _tokens.Sent.Count(s => s.Body.StartsWith("grant_type=authorization_code", StringComparison.Ordinal));

    private OAuthConsentCallback CallbackOf(OAuthConsentRequest begun, string? code = null) =>
        new(begun.Scope, begun.State, code ?? Code()) { Holder = begun.Holder };

    /// <summary>The agent's link begun for it by the admin, and finished, confirmed: what it's sent with after.</summary>
    private async Task<Guid> ConnectedAsync()
    {
        var link = Guid.CreateVersion7();
        var begun = await SendAsync(new ConnectAgentLink(link, _tenant, Agent), Admin());
        Assert.True(begun.IsSuccess, begun.Error?.Message);
        var finished = await SendAsync(new FinishAgentLink(CallbackOf(begun.Value)), Admin());
        Assert.True(finished.IsSuccess, finished.Error?.Message);
        return link;
    }

    private string[] FilesSentWith => [.. _sends.Where(s => s.Path == "/files").Select(s => s.Authorization!)];

    private string[] ReadsWith => [.. _sends.Where(s => s.Path == "/me").Select(s => s.Authorization!)];

    private async Task<(string? Account, string? Generation)> RowAsync(Guid link)
    {
        await using var owner = new NpgsqlConnection(_postgres.Owner);
        await owner.OpenAsync(Ct);
        await using var read = new NpgsqlCommand($"select account, generation from {AgentLinksDb.Table} where id = $1", owner) { Parameters = { new() { Value = link } } };
        await using var row = await read.ExecuteReaderAsync(Ct);
        Assert.True(await row.ReadAsync(Ct));
        return (row.IsDBNull(0) ? null : row.GetString(0), row.IsDBNull(1) ? null : row.GetString(1));
    }

    [Fact]
    public async Task An_admin_holding_none_connects_an_agents_account_from_the_browser_and_only_the_agent_sends_with_it()
    {
        var app = await HostAsync();
        var browser = new HttpClient(new Jar(app.GetTestServer().CreateHandler())) { BaseAddress = Site };
        (await browser.GetAsync($"sign-in/{Uri.EscapeDataString(Admin().Subject)}/sid-1", Ct)).EnsureSuccessStatusCode();
        var link = Guid.CreateVersion7();

        var page = await browser.GetStringAsync($"{_tenant}/agents/{Uri.EscapeDataString(Agent)}/links/{link}", Ct);
        if (System.Text.RegularExpressions.Regex.Match(page, "url=([^\"]*)\"") is { Success: true } step)
        {
            page = await browser.GetStringAsync(WebUtility.HtmlDecode(step.Groups[1].Value).TrimStart('/'), Ct);
        }
        var form = System.Text.RegularExpressions.Regex.Match(page, "<form[^>]* action=\"([^\"]+)\"><input type=\"hidden\" name=\"__RequestVerificationToken\" value=\"([^\"]+)\"");
        using var begun = await browser.PostAsync(WebUtility.HtmlDecode(form.Groups[1].Value).TrimStart('/'),
            new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", WebUtility.HtmlDecode(form.Groups[2].Value))]), Ct);
        var state = Uri.UnescapeDataString(begun.Headers.Location!.Query.Split("state=")[1].Split('&')[0]);
        using var finished = await browser.GetAsync($"{Callback.TrimStart('/')}?code={Code()}&state={Uri.EscapeDataString(state)}", Ct);
        var byAgent = await SendAsync(new AgentLinkFiles(link, _tenant), AsAgent());
        var bySibling = await SendAsync(new AgentLinkFiles(link, _tenant), AsAgent(Sibling));
        var byAdmin = await SendAsync(new AdminAgentLinkFiles(link, _tenant, Agent), Admin());

        Assert.Equal(HttpStatusCode.Redirect, begun.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, finished.StatusCode);
        Assert.Equal(3, byAgent.Value);
        Assert.Equal("probe.unknown_link", bySibling.Error?.Code);
        Assert.False(byAdmin.IsSuccess);
        Assert.Equal(["Bearer a-1"], ReadsWith);
        Assert.Equal(["Bearer a-1"], FilesSentWith);
        var row = await RowAsync(link);
        Assert.Equal(("agent@acme.example", 1L), (row.Account, ConsentGeneration.Parse(row.Generation!).Value));
    }

    [Fact]
    public async Task A_consent_for_an_agent_is_begun_for_its_own_row_alone()
    {
        await HostAsync();
        var ofSibling = Guid.CreateVersion7();
        Assert.True((await SendAsync(new ConnectAgentLink(ofSibling, _tenant, Sibling), Admin())).IsSuccess);
        var unheld = Guid.CreateVersion7();
        await _postgres.ExecuteAsync($"insert into {AgentLinksDb.Table} (id, tenant, holder, grant_id) values ('{unheld}', '{_tenant}', null, '{Guid.CreateVersion7()}')");

        var anothers = await SendAsync(new ConnectAgentLink(ofSibling, _tenant, Agent), Admin());
        var noOnes = await SendAsync(new ConnectAgentLink(unheld, _tenant, Agent), Admin());

        Assert.False(anothers.IsSuccess);
        Assert.False(noOnes.IsSuccess);
        Assert.Equal(1, await _postgres.CountAsync($"select count(*) from levee_oauth_attempt where scope = '{_tenant}'"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task A_consent_naming_no_holder_is_refused_before_anything_is_begun(string holder)
    {
        await HostAsync();

        var refused = await SendAsync(new ConnectAgentLink(Guid.CreateVersion7(), _tenant, holder), Admin());

        Assert.Equal(LeveeErrors.InvalidInput, refused.Error?.Code);
        Assert.Contains("Fix: name the holder it consents for, string? IHeldOperation.HolderKey => <YourHolder>", refused.Error?.Message, StringComparison.Ordinal);
        Assert.Equal(0, await _postgres.CountAsync($"select count(*) from levee_oauth_attempt where scope = '{_tenant}'"));
    }

    [Fact]
    public async Task A_finish_by_another_subject_another_sign_in_another_word_or_a_call_holding_the_agent_spends_nothing()
    {
        await HostAsync();
        var link = Guid.CreateVersion7();
        var begun = (await SendAsync(new ConnectAgentLink(link, _tenant, Agent), Admin())).Value;

        var otherSubject = await SendAsync(new FinishAgentLink(CallbackOf(begun)), new SignedInMember($"admin-grace@{_tenant}", _tenant, "sid-1"));
        var otherSignIn = await SendAsync(new FinishAgentLink(CallbackOf(begun)), Admin("sid-2"));
        var otherWord = await SendAsync(new FinishAgentLinkAsMember(CallbackOf(begun)), Admin());
        var asAgent = await SendAsync(new FinishAgentLink(CallbackOf(begun)), AsAgent());
        var noSignIn = await SendAsync(new FinishAgentLink(CallbackOf(begun)), new Member(Admin().Subject, _tenant));
        var forNoHolder = await SendAsync(new FinishAgentLink(new OAuthConsentCallback(begun.Scope, begun.State, Code())), Admin());
        var right = await SendAsync(new FinishAgentLink(CallbackOf(begun)), Admin());

        Assert.Equal(Agent, begun.Holder);
        Assert.Equal(LeveeErrors.ProviderConsentUnknown, otherSubject.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentUnknown, otherSignIn.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentUnknown, otherWord.Error?.Code);
        // Refused as its caller holds the agent, before anything of the consent runs.
        Assert.Equal(LeveeErrors.HolderElsewhere, asAgent.Error?.Code);
        Assert.Equal(LeveeErrors.HolderElsewhere, noSignIn.Error?.Code);
        Assert.False(forNoHolder.IsSuccess);
        Assert.True(right.IsSuccess, right.Error?.Message);
        Assert.Equal(1, Exchanges);
    }

    [Fact]
    public async Task An_admin_demoted_between_begin_and_finish_is_refused_and_spends_nothing()
    {
        await HostAsync();
        var begun = (await SendAsync(new ConnectAgentLink(Guid.CreateVersion7(), _tenant, Agent), Admin())).Value;

        AgentConsentAccess.Demoted[Admin().Subject] = true;
        Result<Unit> demoted;
        try
        {
            demoted = await SendAsync(new FinishAgentLink(CallbackOf(begun)), Admin());
        }
        finally
        {
            AgentConsentAccess.Demoted.TryRemove(Admin().Subject, out _);
        }
        var again = await SendAsync(new FinishAgentLink(CallbackOf(begun)), Admin());

        Assert.Equal("access.tenant", demoted.Error?.Code);
        Assert.True(again.IsSuccess, again.Error?.Message);
        Assert.Equal(1, Exchanges);
    }

    [Fact]
    public async Task An_agents_tokens_open_under_its_own_holder_alone()
    {
        await HostAsync();
        var link = await ConnectedAsync();
        // The ciphertext copied to a sibling's row, its grant the same: sealed under the agent, it opens for no one else.
        var sibling = Guid.CreateVersion7();
        await _postgres.ExecuteAsync($"""
            insert into {AgentLinksDb.Table} (id, tenant, holder, grant_id) select '{sibling}', tenant, '{Sibling}', grant_id from {AgentLinksDb.Table} where id = '{link}';
            """);

        var byAgent = await SendAsync(new AgentLinkFiles(link, _tenant), AsAgent());
        var copied = await SendAsync(new AgentLinkFiles(sibling, _tenant), AsAgent(Sibling));

        Assert.Equal(3, byAgent.Value);
        Assert.False(copied.IsSuccess);
        Assert.Equal(["Bearer a-1"], FilesSentWith);
    }

    [Fact]
    public async Task An_admin_consenting_for_an_agent_uses_nothing_of_the_agents()
    {
        await HostAsync();
        var link = await ConnectedAsync();

        var send = await SendAsync(new AdminAgentLinkFiles(link, _tenant, Agent), Admin());
        var enqueue = await SendAsync(new AdminAgentEnqueue(_tenant, Agent), Admin());

        Assert.False(send.IsSuccess);
        Assert.False(enqueue.IsSuccess);
        Assert.Empty(FilesSentWith);
        Assert.Equal(0, await _postgres.CountAsync($"select count(*) from oxbow_job where args::text like '%{_tenant}%'"));
    }

    [Fact]
    public async Task A_consent_for_an_agent_opens_and_reads_no_stream_and_is_never_a_jobs()
    {
        await HostAsync();
        var opened = await _app!.Services.GetRequiredService<Dispatcher>().SubscribeAsync(new AgentWatch(_tenant), AsAgent(), Ct);
        OpenStreams.ByTenant[_tenant] = opened.Value;

        var opening = await SendAsync(new AdminAgentWatch(_tenant, Agent, Opened: false), Admin());
        var reading = await SendAsync(new AdminAgentWatch(_tenant, Agent, Opened: true), Admin());
        var enqueued = await SendAsync(new AgentEnqueuesConsent(_tenant, Agent), AsAgent());
        OpenStreams.ByTenant.TryRemove(_tenant, out _);

        Assert.Equal(-1, opening.Value);
        Assert.Equal(-1, reading.Value);
        Assert.False(enqueued.IsSuccess);
        Assert.Equal(0, await _postgres.CountAsync($"select count(*) from oxbow_job where args::text like '%{_tenant}%'"));
    }

    [Fact]
    public async Task An_agents_connection_is_disconnected_by_an_admin_consenting_for_it_or_by_what_manages_every_agents()
    {
        await HostAsync();
        var (one, two) = (await ConnectedAsync(), await ConnectedAsync());

        var forAgent = await SendAsync(new DisconnectAgentLink(one, _tenant, Agent), Admin());
        var managed = await SendAsync(new ManageAgentLink(two, _tenant), Admin());

        Assert.True(forAgent.IsSuccess, forAgent.Error?.Message);
        Assert.True(managed.IsSuccess, managed.Error?.Message);
        Assert.Equal(LeveeErrors.ProviderConsentRequired, (await SendAsync(new AgentLinkFiles(one, _tenant), AsAgent())).Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentRequired, (await SendAsync(new AgentLinkFiles(two, _tenant), AsAgent())).Error?.Code);
    }

    [Fact]
    public async Task A_reconnect_of_the_same_account_confirmed_as_continuing_keeps_the_line_of_the_consent_it_replaced()
    {
        await HostAsync();
        var link = await ConnectedAsync();
        var first = ConsentGeneration.Parse((await RowAsync(link)).Generation!).Value;
        FinishPlans.ByLink[link] = new FinishPlan(FinishStep.Continue);

        var begun = (await SendAsync(new ConnectAgentLink(link, _tenant, Agent), Admin())).Value;
        var finished = await SendAsync(new FinishAgentLink(CallbackOf(begun)), Admin());
        FinishPlans.ByLink.TryRemove(link, out _);

        Assert.True(finished.IsSuccess, finished.Error?.Message);
        Assert.Equal("confirmed", FinishPlans.Continued[link]);
        var second = ConsentGeneration.Parse((await RowAsync(link)).Generation!).Value;
        Assert.Equal($"{first}:{second}", await LineAsync(link));
        Assert.True((await SendAsync(new AgentLinkFiles(link, _tenant), AsAgent())).IsSuccess);
    }

    [Fact]
    public async Task A_confirm_continuing_across_a_disconnect_is_refused_and_the_pending_consent_is_confirmed_without_it()
    {
        await HostAsync();
        var link = await ConnectedAsync();
        Assert.True((await SendAsync(new DisconnectAgentLink(link, _tenant, Agent), Admin())).IsSuccess);
        FinishPlans.ByLink[link] = new FinishPlan(FinishStep.Continue);

        var begun = (await SendAsync(new ConnectAgentLink(link, _tenant, Agent), Admin())).Value;
        var finished = await SendAsync(new FinishAgentLink(CallbackOf(begun)), Admin());
        FinishPlans.ByLink.TryRemove(link, out _);

        Assert.True(finished.IsSuccess, finished.Error?.Message);
        Assert.Equal(LeveeErrors.ProviderConsentDiscontinued, FinishPlans.Continued[link]);
        Assert.Equal("-", await LineAsync(link));
        Assert.True((await SendAsync(new AgentLinkFiles(link, _tenant), AsAgent())).IsSuccess);
    }

    [Fact]
    public async Task A_confirm_continuing_a_consent_on_a_schema_its_release_migration_hasnt_reached_is_refused_with_its_fix_and_changes_nothing()
    {
        await HostAsync();
        var link = await ConnectedAsync();
        var before = (await RowAsync(link)).Generation;
        FinishPlans.ByLink[link] = new FinishPlan(FinishStep.Continue);
        var begun = (await SendAsync(new ConnectAgentLink(link, _tenant, Agent), Admin())).Value;
        // As a schema whose 0.22 migration hasn't run: no continuing confirm.
        await _postgres.ExecuteAsync("alter function levee_oauth_consent_confirm(text, text, text, text, uuid, uuid, bigint, bigint) rename to levee_oauth_consent_confirm_unmigrated");
        Result<Unit> refused;
        try
        {
            refused = await SendAsync(new FinishAgentLink(CallbackOf(begun)), Admin());
        }
        finally
        {
            await _postgres.ExecuteAsync("alter function levee_oauth_consent_confirm_unmigrated(text, text, text, text, uuid, uuid, bigint, bigint) rename to levee_oauth_consent_confirm");
            FinishPlans.ByLink.TryRemove(link, out _);
        }

        Assert.Equal(ErrorKind.Internal, refused.Error?.Kind);
        Assert.Equal(OAuthGrantChecks.ContinueUninstalled.Format("probe.agent_consent", "agent_drive", "public", ""), FinishPlans.Continued[link]);
        Assert.Equal(before, (await RowAsync(link)).Generation);
        Assert.Equal("-", await LineAsync(link));
        // The consent before still stands, sent as it was.
        Assert.True((await SendAsync(new AgentLinkFiles(link, _tenant), AsAgent())).IsSuccess);
        Assert.Equal(["Bearer a-1"], FilesSentWith);
    }

    /// <summary>The line the grant's consent keeps (where it began, and the generation it's valid for), or <c>-</c> where none was continued.</summary>
    private async Task<string> LineAsync(Guid link)
    {
        await using var owner = new NpgsqlConnection(_postgres.Owner);
        await owner.OpenAsync(Ct);
        await using var read = new NpgsqlCommand("select coalesce(line || ':' || line_of, '-') from levee_oauth_grant where connection like '%/' || $1 || '/%'", owner)
        {
            Parameters = { new() { Value = link.ToString() } },
        };
        return (string)(await read.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task A_confirm_commits_with_the_apps_write_or_not_at_all_and_a_send_waits_for_it()
    {
        await HostAsync();
        var link = await ConnectedAsync();
        var after = Gate.New();
        FinishPlans.ByLink[link] = new FinishPlan(FinishStep.ConfirmThenFail, AfterDecision: after);
        var begun = (await SendAsync(new ConnectAgentLink(link, _tenant, Agent), Admin())).Value;

        var rolledBack = SendAsync(new FinishAgentLink(CallbackOf(begun)), Admin());
        await after.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // On a connection of its own: the confirm's transaction holds the grant, so the agent's send waits for it to end.
        var during = SendAsync(new AgentLinkFiles(link, _tenant), AsAgent());
        await Task.Delay(200, Ct);
        Assert.False(during.IsCompleted);
        after.Go.SetResult();
        var refused = await rolledBack.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var sent = await during.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var row = await RowAsync(link);

        FinishPlans.ByLink[link] = new FinishPlan(FinishStep.Confirm);
        var begunAgain = (await SendAsync(new ConnectAgentLink(link, _tenant, Agent), Admin())).Value;
        Assert.True((await SendAsync(new FinishAgentLink(CallbackOf(begunAgain)), Admin())).IsSuccess);
        var confirmed = await SendAsync(new AgentLinkFiles(link, _tenant), AsAgent());
        FinishPlans.ByLink.TryRemove(link, out _);

        Assert.Equal("probe.refused", refused.Error?.Code);
        Assert.Equal(3, sent.Value);
        Assert.Equal(3, confirmed.Value);
        // The first consent served until the one confirmed after; the one rolled back never did, nor did its write stand.
        Assert.Equal(["Bearer a-1", "Bearer a-3"], FilesSentWith);
        Assert.Equal(1L, ConsentGeneration.Parse(row.Generation!).Value);
        Assert.Equal(3L, ConsentGeneration.Parse((await RowAsync(link)).Generation!).Value);
    }

    [Fact]
    public async Task A_rejection_commits_whatever_the_operation_answers_and_the_consent_before_stands()
    {
        await HostAsync();
        var link = await ConnectedAsync();
        FinishPlans.ByLink[link] = new FinishPlan(FinishStep.RejectThenFail);
        var begun = (await SendAsync(new ConnectAgentLink(link, _tenant, Agent), Admin())).Value;

        var refused = await SendAsync(new FinishAgentLink(CallbackOf(begun)), Admin());
        FinishPlans.ByLink.TryRemove(link, out _);
        var sent = await SendAsync(new AgentLinkFiles(link, _tenant), AsAgent());

        Assert.Equal("probe.refused", refused.Error?.Code);
        Assert.Equal(3, sent.Value);
        Assert.Equal(["Bearer a-1"], FilesSentWith);
        Assert.Equal(["Bearer a-1", "Bearer a-2"], ReadsWith);
        Assert.Equal(0, await _postgres.CountAsync($"select count(*) from levee_oauth_grant where scope = '{_tenant}' and staged is not null"));
    }

    [Fact]
    public async Task A_newer_consent_supersedes_one_waiting_and_a_late_decision_on_it_touches_nothing()
    {
        await HostAsync();
        var link = await ConnectedAsync();
        var before = Gate.New();
        FinishPlans.ByLink[link] = new FinishPlan(FinishStep.ConfirmAlone, BeforeDecision: before);
        var older = (await SendAsync(new ConnectAgentLink(link, _tenant, Agent), Admin())).Value;
        var late = SendAsync(new FinishAgentLink(CallbackOf(older)), Admin());
        await before.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        FinishPlans.ByLink[link] = new FinishPlan(FinishStep.Confirm);
        var newer = (await SendAsync(new ConnectAgentLink(link, _tenant, Agent), Admin())).Value;
        Assert.True((await SendAsync(new FinishAgentLink(CallbackOf(newer)), Admin())).IsSuccess);
        before.Go.SetResult();
        var superseded = await late.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        FinishPlans.ByLink.TryRemove(link, out _);
        var sent = await SendAsync(new AgentLinkFiles(link, _tenant), AsAgent());

        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, superseded.Error?.Code);
        Assert.Equal(3, sent.Value);
        Assert.Equal(["Bearer a-3"], FilesSentWith);
    }

    [Fact]
    public async Task A_row_given_another_holder_after_its_consent_was_read_is_never_confirmed()
    {
        await HostAsync();
        var link = await ConnectedAsync();
        var before = Gate.New();
        FinishPlans.ByLink[link] = new FinishPlan(FinishStep.ConfirmAlone, BeforeDecision: before);
        var begun = (await SendAsync(new ConnectAgentLink(link, _tenant, Agent), Admin())).Value;

        var finishing = SendAsync(new FinishAgentLink(CallbackOf(begun)), Admin());
        await before.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await _postgres.ExecuteAsync($"update {AgentLinksDb.Table} set holder = '{Sibling}' where id = '{link}'");
        before.Go.SetResult();
        var finished = await finishing.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        FinishPlans.ByLink.TryRemove(link, out _);

        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, finished.Error?.Code);
        Assert.Equal(0, await _postgres.CountAsync($"select count(*) from levee_oauth_grant where scope = '{_tenant}' and generation = 2"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Consents_no_one_decided_on_and_attempts_past_their_lifetime_are_swept_with_workers_or_without(bool workers)
    {
        await HostAsync();
        var link = await ConnectedAsync();
        var before = Gate.New();
        FinishPlans.ByLink[link] = new FinishPlan(FinishStep.Confirm, BeforeDecision: before);
        var begun = (await SendAsync(new ConnectAgentLink(link, _tenant, Agent), Admin())).Value;
        var finishing = SendAsync(new FinishAgentLink(CallbackOf(begun)), Admin());
        await before.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var waiting = (await SendAsync(new ConnectAgentLink(Guid.CreateVersion7(), _tenant, Agent), Admin())).Value;
        await _postgres.ExecuteAsync($"""
            update levee_oauth_grant set staged_until = now() - interval '1 second' where scope = '{_tenant}' and staged is not null;
            update levee_oauth_attempt set until = now() - interval '1 second' where scope = '{_tenant}';
            """);

        if (workers)
        {
            await _postgres.ExecuteAsync("""
                do $$ begin perform set_config('levee.platform', 'on', true); perform public.levee_idempotency_sweep_processes('public.oxbow_job'::regclass); end $$;
                """);
        }
        else
        {
            await _postgres.ExecuteAsync(LeveeSchema.SweepExpiredKeys());
        }
        before.Go.SetResult();
        var finished = await finishing.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        FinishPlans.ByLink.TryRemove(link, out _);

        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, finished.Error?.Code);
        Assert.Equal(0, await _postgres.CountAsync($"select count(*) from levee_oauth_grant where scope = '{_tenant}' and staged is not null"));
        Assert.Equal(0, await _postgres.CountAsync($"select count(*) from levee_oauth_attempt where scope = '{_tenant}'"));
        Assert.Equal(LeveeErrors.ProviderConsentUnknown, (await SendAsync(new FinishAgentLink(CallbackOf(waiting)), Admin())).Error?.Code);
    }

    [Fact]
    public async Task A_confirm_and_a_removal_of_its_row_take_the_grant_then_the_row_and_neither_waits_on_the_other_forever()
    {
        await HostAsync();
        var link = await ConnectedAsync();
        var after = Gate.New();
        FinishPlans.ByLink[link] = new FinishPlan(FinishStep.ConfirmAlone, AfterDecision: after);
        var begun = (await SendAsync(new ConnectAgentLink(link, _tenant, Agent), Admin())).Value;

        var confirming = SendAsync(new FinishAgentLink(CallbackOf(begun)), Admin());
        await after.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // On a connection of its own: its disconnect waits on the grant the confirm holds, then removes the row the confirm read.
        var removing = SendAsync(new RemoveAgentLink(link, _tenant), Admin());
        await Task.Delay(200, Ct);
        Assert.False(removing.IsCompleted);
        after.Go.SetResult();
        var confirmed = await confirming.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var removed = await removing.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        FinishPlans.ByLink.TryRemove(link, out _);

        Assert.True(confirmed.IsSuccess, confirmed.Error?.Message);
        Assert.True(removed.IsSuccess, removed.Error?.Message);
        Assert.Equal(0, await _postgres.CountAsync($"select count(*) from {AgentLinksDb.Table} where id = '{link}'"));
        Assert.Equal(0, await _postgres.CountAsync($"select count(*) from levee_oauth_grant where scope = '{_tenant}' and state <> 'none'"));
    }

    [Fact]
    public async Task A_Host_of_0_20_still_rolling_finishes_an_ordinary_consent_through_its_own_writers_and_never_a_turn_taken_to_wait()
    {
        await HostAsync();
        var (row, grant) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var digest = OAuthGrants.StateDigest("state-0-20");
        var key = $"'{_tenant}', 'agent_drive', 'public', '{AgentLinksDb.Table}', '{row}', '{grant}'";
        await _postgres.ExecuteAsync($"insert into {AgentLinksDb.Table} (id, tenant, holder, grant_id) values ('{row}', '{_tenant}', null, '{grant}')");

        // 0.20's writers, as a Host of it calls them, as the app's role: begun, read, finished, kept.
        Assert.Equal(true, await AsAppAsync($"select levee_oauth_attempt_begin({key}, null, gen_random_uuid(), $1, 'ada', 'app', 'https://app.test/cb', '\\x00'::bytea, now() + interval '10 minutes')", digest));
        var id = await AsAppAsync("select id from levee_oauth_attempt_read($1, 'agent_drive', $2, 'ada')", _tenant, digest);
        var until = await AsAppAsync("select until from levee_oauth_attempt_read($1, 'agent_drive', $2, 'ada')", _tenant, digest);
        var turn = (long)(await AsAppAsync($"select turn from levee_oauth_attempt_finish({key}, $1, $2, 'ada', $3)", id, until, OAuthGrants.StateDigest("code-0-20")))!;
        Assert.Equal(true, await AsAppAsync($"select levee_oauth_consent_end({key}, $1, null, null, '\\x01'::bytea)", turn));
        Assert.Equal(1L, await _postgres.CountAsync($"select count(*) from levee_oauth_grant where scope = '{_tenant}' and generation = $1 and state = 'connected'", turn));

        // A turn taken to wait for the app's decision: 0.20's end keeps nothing of it, and the consent that stood stands.
        await _postgres.ExecuteAsync($"update levee_oauth_grant set consent = consent + 1, pending = consent + 1, pending_staged = true where scope = '{_tenant}'");
        Assert.Equal(false, await AsAppAsync($"select levee_oauth_consent_end({key}, $1, '\\x02'::bytea, null, null)", turn + 1));
        Assert.Equal(1L, await _postgres.CountAsync($"select count(*) from levee_oauth_grant where scope = '{_tenant}' and generation = $1 and refresh_token = '\\x01'::bytea", turn));
    }

    /// <summary>A statement as the app's role in the test's scope, its values $1 on: its one value.</summary>
    private async Task<object?> AsAppAsync(string sql, params object?[] values)
    {
        await using var app = new NpgsqlConnection(_postgres.App);
        await app.OpenAsync(Ct);
        await using var tx = await app.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("select set_config('levee.scope', $1, true)", app, tx) { Parameters = { new() { Value = _tenant } } })
        {
            await set.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, app, tx);
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
        }
        var answer = await command.ExecuteScalarAsync(Ct);
        await tx.CommitAsync(Ct);
        return answer is DBNull ? null : answer;
    }

    /// <summary>A browser's cookie jar, which the test server's handler doesn't keep.</summary>
    private sealed class Jar(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private readonly CookieContainer _jar = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_jar.GetCookieHeader(request.RequestUri!) is { Length: > 0 } cookies)
            {
                request.Headers.Add("Cookie", cookies);
            }
            var response = await base.SendAsync(request, cancellationToken);
            foreach (var set in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
            {
                _jar.SetCookies(request.RequestUri!, set);
            }
            return response;
        }
    }
}
