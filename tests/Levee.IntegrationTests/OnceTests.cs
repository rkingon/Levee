using System.Net;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Http;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// An effect done once, as the app's own role: an <c>Acts.Once</c> action's marker, and <see cref="IExternalEffects"/>', each
/// committed beside the operation before anything leaves, claimed by one run at a time, ended by what the wire said, and
/// sent again only once a read says the earlier send is absent.
/// </summary>
public sealed class OnceTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PostWire _wire = new();

    public void Dispose() => _wire.Dispose();

    /// <param name="total">The post's calls' whole time: its claims' leases are twice it.</param>
    /// <param name="attempt">Each attempt's, where it's shorter than the whole.</param>
    private IHost Build(TimeSpan? total = null, TimeSpan? attempt = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddLeveeProvider<PostApi>(http => http.BaseAddress = new Uri("https://post.test/"), o =>
            {
                o.RetryDelay = TimeSpan.Zero;
                if (total is { } t)
                {
                    (o.TotalTimeout, o.AttemptTimeout) = (t, attempt ?? t);
                }
            })
            .AddHttpMessageHandler(() => new PostHandler())
            .ConfigurePrimaryHttpMessageHandler(() => _wire);
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private static string NewKey() => $"send-{Guid.CreateVersion7():N}";

    private Task<string> MarkerAsync(string key) =>
        postgres.TextAsync("select coalesce(string_agg(concat_ws('|', effect, state, coalesce(connection, '-'), (handed_at is not null)::text), ','), '') from levee_once where key = $1", key);

    [Fact]
    public async Task A_send_done_once_lands_and_its_rerun_answers_what_its_read_finds_sending_nothing()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var key = NewKey();
        _wire.Answers("letter-1");
        _wire.Reads = path => path == $"/letters/{key}" ? HttpStatusCode.OK : HttpStatusCode.NotFound;
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var first = await dispatcher.SendAsync(new PostLetterOnce(tenant, "ada", key), ada, Ct);
        var again = await dispatcher.SendAsync(new PostLetterOnce(tenant, "ada", key), ada, Ct);

        Assert.Equal("letter-1", first.Value);
        Assert.Equal($"letter-of-{key}", again.Value);
        Assert.Equal(1, _wire.Posts);
        Assert.Equal("post letters.send|landed|-|true", await MarkerAsync(key));
        Assert.Equal(tenant, await postgres.TextAsync("select scope from levee_once where key = $1", key));
    }

    /// <summary>What the read finds is the call's answer, whether the SDK's own exception for its unsent request is thrown or made a failure of.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_sdks_call_done_once_lands_and_its_rerun_answers_what_its_read_finds_sending_nothing(bool swallows)
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var key = NewKey();
        _wire.Answers("letter-1");
        _wire.Reads = _ => HttpStatusCode.OK;
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var first = await dispatcher.SendAsync(new PostLetterBySdk(tenant, key, swallows), ada, Ct);
        var again = await dispatcher.SendAsync(new PostLetterBySdk(tenant, key, swallows), ada, Ct);

        Assert.Equal("letter-1", first.Value);
        Assert.Equal($"letter-of-{key}", again.Value);
        Assert.Equal(["POST", "GET"], _wire.Sent.Select(s => s.Method));
        Assert.Equal("post letters.send_sdk|landed|-|true", await MarkerAsync(key));
    }

    [Fact]
    public async Task Two_runs_of_an_sdks_call_send_once_and_a_lost_one_is_sent_again_only_once_its_read_finds_it_absent()
    {
        using var host = Build(total: TimeSpan.FromMilliseconds(500));
        var (tenant, ada) = NewTenant();
        var key = NewKey();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _wire.Then(async ct =>
        {
            reached.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return PostWire.Letter("never");
        }).Answers("letter-2");
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var first = dispatcher.SendAsync(new PostLetterBySdk(tenant, key), ada, Ct);
        await reached.Task.WaitAsync(Ct);
        var beside = await dispatcher.SendAsync(new PostLetterBySdk(tenant, key), ada, Ct);
        var lost = await first;
        var pending = await MarkerAsync(key);
        await Task.Delay(TimeSpan.FromMilliseconds(700), Ct);
        var again = await dispatcher.SendAsync(new PostLetterBySdk(tenant, key), ada, Ct);

        Assert.Equal(LeveeErrors.EffectInFlight, beside.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderUnavailable, lost.Error?.Code);
        Assert.Equal("post letters.send_sdk|pending|-|true", pending);
        Assert.Equal("letter-2", again.Value);
        Assert.Equal(2, _wire.Posts);
        Assert.Equal("post letters.send_sdk|landed|-|true", await MarkerAsync(key));
    }

    /// <summary>
    /// An action that answers nothing, its read unable to tell: done where its 2xx was taken, never where its own read made a
    /// failure of it, nor where a 429 answered a request with no body, which the transport may have sent twice.
    /// </summary>
    [Theory]
    [InlineData(false, HttpStatusCode.OK, "landed", null)]
    [InlineData(true, HttpStatusCode.OK, "pending", LeveeErrors.EffectMayHaveActed)]
    [InlineData(false, HttpStatusCode.TooManyRequests, "pending", LeveeErrors.EffectMayHaveActed)]
    public async Task An_action_that_answers_nothing_is_answered_done_only_where_its_2xx_was_taken(bool failing, HttpStatusCode answered, string state, string? again)
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var key = NewKey();
        _wire.Then(_ => Task.FromResult(new HttpResponseMessage(answered)));
        _wire.Reads = _ => HttpStatusCode.Accepted;
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        await dispatcher.SendAsync(new PostPing(tenant, key, failing), ada, Ct);
        var marker = await MarkerAsync(key);
        var rerun = await dispatcher.SendAsync(new PostPing(tenant, key, failing), ada, Ct);

        Assert.Contains($"|{state}|", marker, StringComparison.Ordinal);
        Assert.Equal(again, rerun.Error?.Code);
        Assert.Equal(1, _wire.Posts);
    }

    /// <summary>A 429 is sent again by the next run only where the transport can't have sent the request twice before it, judged of the request as it left.</summary>
    [Theory]
    [InlineData("none", "unsent", null, 2)]
    [InlineData("expect", "pending", LeveeErrors.EffectMayHaveActed, 1)]
    [InlineData("bodiless", "pending", LeveeErrors.EffectMayHaveActed, 1)]
    public async Task A_throttled_send_is_sent_again_only_where_its_refusal_is_of_the_one_request_it_sent(string edit, string state, string? again, int posts)
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var key = NewKey();
        _wire.Then(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests))).Then(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        _wire.Reads = _ => HttpStatusCode.Accepted;
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        await dispatcher.SendAsync(new PostPing(tenant, key, Edit: edit), ada, Ct);
        var marker = await MarkerAsync(key);
        var rerun = await dispatcher.SendAsync(new PostPing(tenant, key, Edit: edit), ada, Ct);

        Assert.Contains($"|{state}|", marker, StringComparison.Ordinal);
        Assert.Equal(again, rerun.Error?.Code);
        Assert.Equal(posts, _wire.Posts);
    }

    /// <summary>An SDK's call that returns with its request still on its way: the request, cancelled, ends the marker pending, and its claim goes well before its lease.</summary>
    [Fact]
    public async Task An_sdks_call_that_returns_before_its_request_ends_leaves_its_marker_pending_and_let_go()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var key = NewKey();
        _wire.Then(async ct =>
        {
            PostHandler.Reached(key).SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return PostWire.Letter("never");
        });
        _wire.Reads = _ => HttpStatusCode.Accepted;
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        await dispatcher.SendAsync(new PostPing(tenant, key, Edit: "early"), ada, Ct);
        Result<Unit> rerun;
        var tries = 0;
        do
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), Ct);
            rerun = await dispatcher.SendAsync(new PostPing(tenant, key, Edit: "waits"), ada, Ct);
        }
        while (rerun.Error?.Code == LeveeErrors.EffectInFlight && ++tries < 50);

        Assert.Contains("|pending|", await MarkerAsync(key), StringComparison.Ordinal);
        Assert.Equal(1, _wire.Posts);
        Assert.Equal(LeveeErrors.EffectMayHaveActed, rerun.Error?.Code);
    }

    /// <summary>D1: the marker commits beside the operation, before anything leaves, so the operation's rollback never takes it.</summary>
    [Fact]
    public async Task A_marker_stays_when_its_operation_rolls_back_after_the_send()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var (key, note) = (NewKey(), Guid.CreateVersion7());
        _wire.Answers("letter-1");

        var refused = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new PostLetterThenRefuse(tenant, key, note), ada, Ct);

        Assert.Equal("probe.refused", refused.Error?.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where id = $1", note));
        Assert.Equal("post letters.send|landed|-|true", await MarkerAsync(key));
    }

    /// <summary>The first run's wire call held open: the second finds its claim live and sends nothing; one letter in all.</summary>
    [Fact]
    public async Task Two_runs_of_one_key_send_once_while_the_first_holds_its_claim()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var key = NewKey();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _wire.Then(async _ =>
        {
            reached.TrySetResult();
            await held.Task;
            return PostWire.Letter("letter-1");
        });
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var first = dispatcher.SendAsync(new PostLetterOnce(tenant, "ada", key), ada, Ct);
        await reached.Task.WaitAsync(Ct);
        var second = await dispatcher.SendAsync(new PostLetterOnce(tenant, "ada", key), ada, Ct);
        held.SetResult();

        Assert.Equal(LeveeErrors.EffectInFlight, second.Error?.Code);
        Assert.True(second.Error!.Transient);
        Assert.Equal("letter-1", (await first).Value);
        Assert.Equal(1, _wire.Posts);
        Assert.Equal("post letters.send|landed|-|true", await MarkerAsync(key));
    }

    /// <summary>
    /// The first run held before its hand-off past its lease: the second takes the marker over (nothing was handed), sends and
    /// lands it; the first, released, finds its claim gone at the transport's edge and hands nothing over.
    /// </summary>
    [Fact]
    public async Task A_run_held_past_its_lease_loses_its_claim_and_hands_nothing_over()
    {
        using var host = Build(total: TimeSpan.FromMilliseconds(500));
        var (tenant, ada) = NewTenant();
        var (key, gate) = (NewKey(), Guid.CreateVersion7().ToString());
        _wire.Answers("letter-2").Answers("letter-1");
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var first = dispatcher.SendAsync(new PostLetterOnce(tenant, "ada", key, Hold: gate), ada, Ct);
        await PostHandler.Reached(gate).Task.WaitAsync(Ct);
        await Task.Delay(TimeSpan.FromMilliseconds(1500), Ct);
        var second = await dispatcher.SendAsync(new PostLetterOnce(tenant, "ada", key), ada, Ct);
        PostHandler.Gate(gate).SetResult();
        var firstAnswer = await first;

        Assert.Equal("letter-2", second.Value);
        Assert.False(firstAnswer.IsSuccess);
        Assert.Equal(1, _wire.Posts);
        Assert.Equal("post letters.send|landed|-|true", await MarkerAsync(key));
    }

    /// <summary>
    /// The vendor still at work past the call's timeout: the marker stays pending, and the next run's read can't tell, so it
    /// sends nothing and says so; once the read says absent, it's sent again.
    /// </summary>
    [Fact]
    public async Task A_send_whose_read_cant_tell_is_never_sent_again_and_one_whose_read_finds_it_absent_is()
    {
        using var host = Build(total: TimeSpan.FromMilliseconds(500));
        var (tenant, ada) = NewTenant();
        var key = NewKey();
        _wire.Then(async ct =>
        {
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
            return PostWire.Letter("never");
        }).Answers("letter-2");
        _wire.Reads = _ => HttpStatusCode.Accepted;
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var lost = await dispatcher.SendAsync(new PostLetterOnce(tenant, "ada", key), ada, Ct);
        var pending = await MarkerAsync(key);
        var unknown = await dispatcher.SendAsync(new PostLetterOnce(tenant, "ada", key), ada, Ct);
        var postsWhileUnknown = _wire.Posts;
        _wire.Reads = _ => HttpStatusCode.NotFound;
        // Past the first hand-off's whole timeout, as a send again waits for.
        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);
        var absent = await dispatcher.SendAsync(new PostLetterOnce(tenant, "ada", key), ada, Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, lost.Error?.Code);
        Assert.Equal("post letters.send|pending|-|true", pending);
        Assert.Equal(LeveeErrors.EffectMayHaveActed, unknown.Error?.Code);
        Assert.False(unknown.Error!.Transient);
        Assert.Equal(1, postsWhileUnknown);
        Assert.Equal("letter-2", absent.Value);
        Assert.Equal(2, _wire.Posts);
        Assert.Equal("post letters.send|landed|-|true", await MarkerAsync(key));
    }

    /// <summary>
    /// An attempt timed out well inside its call's whole time: the call ends and the marker stays pending, its claim let go.
    /// The send may still reach the vendor until the call's whole time from its hand-off has passed, so a read saying absent
    /// before then sends nothing; past it, it's sent again.
    /// </summary>
    [Fact]
    public async Task A_send_found_absent_is_sent_again_only_once_its_hand_offs_whole_timeout_has_passed()
    {
        using var host = Build(total: TimeSpan.FromSeconds(3), attempt: TimeSpan.FromMilliseconds(200));
        var (tenant, ada) = NewTenant();
        var key = NewKey();
        _wire.Then(async ct =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return PostWire.Letter("never");
        }).Answers("letter-2");
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var lost = await dispatcher.SendAsync(new PostLetterOnce(tenant, "ada", key), ada, Ct);
        var waits = await postgres.TextAsync("select ceil(extract(epoch from handed_at + interval '3 seconds' - clock_timestamp()) * 1000)::bigint::text from levee_once where key = $1", key);
        var early = await dispatcher.SendAsync(new PostLetterOnce(tenant, "ada", key), ada, Ct);
        var postsWhileEarly = _wire.Posts;
        var pending = await MarkerAsync(key);
        await Task.Delay(TimeSpan.FromMilliseconds(long.Parse(waits, System.Globalization.CultureInfo.InvariantCulture) + 200), Ct);
        var again = await dispatcher.SendAsync(new PostLetterOnce(tenant, "ada", key), ada, Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, lost.Error?.Code);
        Assert.Equal(LeveeErrors.EffectInFlight, early.Error?.Code);
        Assert.True(early.Error!.Transient);
        Assert.Equal(1, postsWhileEarly);
        Assert.Equal("post letters.send|pending|-|true", pending);
        Assert.Equal("letter-2", again.Value);
        Assert.Equal(2, _wire.Posts);
        Assert.Equal("post letters.send|landed|-|true", await MarkerAsync(key));
    }

    /// <summary>A platform's marker is kept under no scope, unique all the same; one key in two tenants is two markers.</summary>
    [Fact]
    public async Task A_platforms_key_is_sent_once_and_one_key_in_two_tenants_is_sent_in_each()
    {
        using var host = Build();
        var (a, ada) = NewTenant();
        var (b, bea) = NewTenant();
        var key = NewKey();
        _wire.Answers("across-1").Answers("a-1").Answers("b-1");
        _wire.Reads = _ => HttpStatusCode.OK;
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var system = new SystemPrincipal("ops");

        var across = await dispatcher.SendAsync(new PostLetterAcross(key), system, Ct);
        var acrossAgain = await dispatcher.SendAsync(new PostLetterAcross(key), system, Ct);
        var inA = await dispatcher.SendAsync(new PostLetterOnce(a, "ada", key), ada, Ct);
        var inB = await dispatcher.SendAsync(new PostLetterOnce(b, "bea", key), bea, Ct);

        Assert.Equal(("across-1", $"letter-of-{key}", "a-1", "b-1"), (across.Value, acrossAgain.Value, inA.Value, inB.Value));
        Assert.Equal(3, _wire.Posts);
        Assert.Equal(["NULL", a, b], (await postgres.TextAsync(
            "select string_agg(coalesce(scope, 'NULL'), ',' order by at) from levee_once where key = $1", key)).Split(','));
    }

    /// <summary>A 2xx at the wire is landed, whatever a handler made of it: the credential refused after it is had again, and nothing sent again.</summary>
    [Fact]
    public async Task A_wire_2xx_a_handler_made_a_401_of_is_landed_and_never_sent_again()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var key = NewKey();
        _wire.Answers("letter-1").Answers("letter-2");

        var sent = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new PostLetterExchanged(tenant, key), ada, Ct);

        Assert.Equal(LeveeErrors.ProviderCredentialRefused, sent.Error?.Code);
        Assert.Equal(1, _wire.Posts);
        Assert.Equal("post letters.send_exchanged|landed|conn-post|true", await MarkerAsync(key));
    }

    /// <summary>An action that answers nothing: its read says whether it landed, and a rerun answers that with nothing sent.</summary>
    [Fact]
    public async Task A_bodyless_action_done_once_lands_and_its_rerun_sends_nothing()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var key = NewKey();
        _wire.Then(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        _wire.Reads = _ => HttpStatusCode.OK;
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var first = await dispatcher.SendAsync(new PostPing(tenant, key), ada, Ct);
        var again = await dispatcher.SendAsync(new PostPing(tenant, key), ada, Ct);

        Assert.True(first.IsSuccess, first.Error?.Message);
        Assert.True(again.IsSuccess, again.Error?.Message);
        Assert.Equal(["POST", "GET"], _wire.Sent.Select(s => s.Method));
        Assert.Equal("post pings.send|landed|-|true", await MarkerAsync(key));
    }

    [Fact]
    public async Task An_effect_outside_levee_http_acts_once_and_its_rerun_does_nothing()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var key = NewKey();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var first = await dispatcher.SendAsync(new RemindOnce(tenant, key, RemindAct.Acts, RemindRead.None), ada, Ct);
        var again = await dispatcher.SendAsync(new RemindOnce(tenant, key, RemindAct.Acts, RemindRead.None), ada, Ct);

        Assert.True(first.IsSuccess && again.IsSuccess);
        Assert.Equal(1, Reminders.Acted[key]);
        Assert.Equal("probe.remind|landed|-|true", await MarkerAsync(key));
    }

    /// <summary>
    /// An act that failed may have acted: with no read, its rerun says so and acts nothing; the platform's operator lists it,
    /// and settles it unsent, so the next run acts.
    /// </summary>
    [Fact]
    public async Task An_effect_that_may_have_acted_waits_for_its_read_or_the_platforms_operator()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var key = NewKey();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var system = new SystemPrincipal("ops");

        var failed = await dispatcher.SendAsync(new RemindOnce(tenant, key, RemindAct.Fails, RemindRead.None), ada, Ct);
        var unread = await dispatcher.SendAsync(new RemindOnce(tenant, key, RemindAct.Acts, RemindRead.None), ada, Ct);
        var unknown = await dispatcher.SendAsync(new RemindOnce(tenant, key, RemindAct.Acts, RemindRead.Unknown), ada, Ct);
        var pending = (await dispatcher.SendAsync(new ListPendingEffects(), system, Ct)).Value.Single(p => p.Key == key);
        var settled = await dispatcher.SendAsync(new SettleEffect(pending.Marker, Landed: false), system, Ct);
        var acted = await dispatcher.SendAsync(new RemindOnce(tenant, key, RemindAct.Acts, RemindRead.None), ada, Ct);

        Assert.Equal(LeveeErrors.StoreUnavailable, failed.Error?.Code);
        Assert.Equal(LeveeErrors.EffectMayHaveActed, unread.Error?.Code);
        Assert.Equal(LeveeErrors.EffectMayHaveActed, unknown.Error?.Code);
        Assert.Equal((tenant, "probe.remind"), (pending.Scope, pending.Effect));
        Assert.True(settled.Value);
        Assert.True(acted.IsSuccess);
        Assert.Equal(2, Reminders.Acted[key]);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_audit where operation = 'probe.settle_effect' and input ->> 'marker' = $1", pending.Marker.ToString()));
    }

    [Theory]
    [InlineData(RemindRead.Absent, true, 2)]
    [InlineData(RemindRead.Landed, true, 1)]
    public async Task An_effect_its_read_finds_absent_acts_again_and_one_it_finds_landed_doesnt(RemindRead read, bool succeeds, int acts)
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var key = NewKey();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        await dispatcher.SendAsync(new RemindOnce(tenant, key, RemindAct.Fails, RemindRead.None), ada, Ct);
        var rerun = await dispatcher.SendAsync(new RemindOnce(tenant, key, RemindAct.Acts, read), ada, Ct);

        Assert.Equal(succeeds, rerun.IsSuccess);
        Assert.Equal(acts, Reminders.Acted[key]);
        Assert.Equal("probe.remind|landed|-|true", await MarkerAsync(key));
    }

    /// <summary>A read that does something itself (another effect done once, a vendor's action that acts) is refused, and nothing is.</summary>
    [Theory]
    [InlineData(RemindRead.SendsAgain)]
    [InlineData(RemindRead.PostsALetter)]
    public async Task A_read_of_a_marker_that_acts_is_refused(RemindRead read)
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var key = NewKey();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        await dispatcher.SendAsync(new RemindOnce(tenant, key, RemindAct.Fails, RemindRead.None), ada, Ct);
        var refused = await dispatcher.SendAsync(new RemindOnce(tenant, key, RemindAct.Acts, read), ada, Ct);

        Assert.Equal(LeveeErrors.Internal, refused.Error?.Code);
        Assert.Equal(1, Reminders.Acted[key]);
        Assert.Equal(0, _wire.Posts);
        Assert.Equal("probe.remind|pending|-|true", await MarkerAsync(key));
    }

    /// <summary>
    /// Settling is the platform's operator's, in a write: an External operation in the marker's own scope can't, nor the
    /// platform's read, nor the app's role's SQL in a tenant's transaction.
    /// </summary>
    [Fact]
    public async Task A_marker_is_settled_by_a_platform_write_alone()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var key = NewKey();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var system = new SystemPrincipal("ops");
        await dispatcher.SendAsync(new RemindOnce(tenant, key, RemindAct.Fails, RemindRead.None), ada, Ct);
        var marker = Guid.Parse(await postgres.TextAsync("select id::text from levee_once where key = $1", key));
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var tx = await app.BeginTransactionAsync(Ct);
        await using var scoped = new NpgsqlCommand($"select set_config('levee.scope', '{tenant}', true), set_config('levee.platform', 'off', true)", app, tx);
        await scoped.ExecuteNonQueryAsync(Ct);
        await using var settle = new NpgsqlCommand($"select levee_once_settle('{marker}', true)", app, tx);

        var asTenant = await dispatcher.SendAsync(new SettleEffectAsTenant(tenant, marker), ada, Ct);
        var reading = await dispatcher.SendAsync(new SettleEffectReading(marker), system, Ct);
        var outside = await dispatcher.SendAsync(new SettleEffectOutside(marker), system, Ct);
        var bySql = await Assert.ThrowsAsync<PostgresException>(() => settle.ExecuteScalarAsync(Ct));

        Assert.Equal(LeveeErrors.Internal, asTenant.Error?.Code);
        Assert.Equal(LeveeErrors.Internal, reading.Error?.Code);
        Assert.Equal(LeveeErrors.Internal, outside.Error?.Code);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, bySql.SqlState);
        Assert.Equal("probe.remind|pending|-|true", await MarkerAsync(key));
    }

    /// <summary>A tenant reads its own markers alone, and the app's role reaches none past its writers.</summary>
    [Fact]
    public async Task The_apps_role_reads_its_scopes_markers_and_writes_none_past_the_writers()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var key = NewKey();
        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new RemindOnce(tenant, key, RemindAct.Acts, RemindRead.None), ada, Ct);
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        async Task<object?> AsAppAsync(string scope, string sql)
        {
            await using var tx = await app.BeginTransactionAsync(Ct);
            await using var set = new NpgsqlCommand($"select set_config('levee.scope', '{scope}', true), set_config('levee.platform', 'off', true)", app, tx);
            await set.ExecuteNonQueryAsync(Ct);
            await using var run = new NpgsqlCommand(sql, app, tx);
            return await run.ExecuteScalarAsync(Ct);
        }

        var own = await AsAppAsync(tenant, $"select count(*) from levee_once where key = '{key}'");
        var another = await AsAppAsync("someone-else", $"select count(*) from levee_once where key = '{key}'");
        var written = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(tenant, $"update levee_once set state = 'unsent' where key = '{key}'"));

        Assert.Equal((1L, 0L), ((long)own!, (long)another!));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, written.SqlState);
    }

    /// <summary>The runtime role granted a write of the markers past their writers: no Host starts on it.</summary>
    [Fact]
    public async Task A_host_doesnt_start_while_the_apps_role_may_write_the_markers_past_their_writers()
    {
        await postgres.ExecuteAsync("grant insert, update on public.levee_once to app");
        Exception? excess;
        try
        {
            using var host = Build();
            excess = await Record.ExceptionAsync(() => host.StartAsync(Ct));
        }
        finally
        {
            await postgres.ExecuteAsync("revoke insert, update on public.levee_once from app");
        }
        using var granted = Build();
        var start = await Record.ExceptionAsync(() => granted.StartAsync(Ct));
        if (start is null)
        {
            await granted.StopAsync(Ct);
        }

        Assert.Contains("The runtime role may write public.levee_once past its writers", excess?.Message ?? "", StringComparison.Ordinal);
        Assert.Null(start);
    }
}
