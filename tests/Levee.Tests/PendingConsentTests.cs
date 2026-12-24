using System.Net;
using System.Text.Json.Serialization;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Levee.Tests;

[Provider("pdrive", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class PendingDriveApi(ProviderClient<PendingDriveApi> drive)
{
    [ProviderAction("files.list", Acts.Reads)]
    public Task<Result<DriveFiles>> FilesAsync(ProviderCredential credential, CancellationToken ct) =>
        drive.SendAsync<DriveFiles>(ProviderRequest.Get("files").WithCredential(credential), ct);

    [ProviderAction("me", Acts.Reads, ReadsWhoConsented = true)]
    public Task<Result<DriveFiles>> MeAsync(ProviderCredential credential, CancellationToken ct) =>
        drive.SendAsync<DriveFiles>(ProviderRequest.Get("me").WithCredential(credential), ct);
}

[Provider("pmail", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class PendingMailApi(ProviderClient<PendingMailApi> mail)
{
    [ProviderAction("messages.list", Acts.Reads)]
    public Task<Result<DriveFiles>> MessagesAsync(ProviderCredential credential, CancellationToken ct) =>
        mail.SendAsync<DriveFiles>(ProviderRequest.Get("messages").WithCredential(credential), ct);

    [ProviderAction("profile", Acts.Reads, ReadsWhoConsented = true)]
    public Task<Result<DriveFiles>> ProfileAsync(ProviderCredential credential, CancellationToken ct) =>
        mail.SendAsync<DriveFiles>(ProviderRequest.Get("profile").WithCredential(credential), ct);

    [ProviderAction("userinfo", Acts.Reads, ReadsWhoConsented = true)]
    public Task<Result<DriveFiles>> UserInfoAsync(ProviderCredential credential, CancellationToken ct) =>
        mail.SendAsync<DriveFiles>(ProviderRequest.Get("userinfo").WithCredential(credential), ct);
}

[Provider("ppeople", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class PendingPeopleApi(ProviderClient<PendingPeopleApi> people)
{
    [ProviderAction("people.me", Acts.Reads, ReadsWhoConsented = true)]
    public Task<Result<DriveFiles>> MeAsync(ProviderCredential credential, CancellationToken ct) =>
        people.SendAsync<DriveFiles>(ProviderRequest.Get("people/me").WithCredential(credential), ct);

    [ProviderAction("profile", Acts.Reads, ReadsWhoConsented = true)]
    public Task<Result<DriveFiles>> ProfileAsync(ProviderCredential credential, CancellationToken ct) =>
        people.SendAsync<DriveFiles>(ProviderRequest.Get("profile").WithCredential(credential), ct);
}

/// <summary>
/// A consent the app decides on, over the in-memory ledger: exchanged and kept beside the consent that stands, read once to
/// learn who consented, then confirmed (and sent from then on) or rejected (the one before standing).
/// </summary>
public sealed class PendingConsentTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Principal Ada = new Member("ada", null);

    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-07T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    private readonly OAuthGrantsInMemory _ledger;
    private readonly RecordingLedger _recording;
    private readonly TokenWire _tokens = new();
    private readonly ScriptedWire _api = new();
    private readonly ScriptedWire _people = new();
    private readonly ServiceProvider _services;
    private readonly WorkScope _tenant = new($"t{Guid.CreateVersion7():N}", ReadOnly: false);
    private readonly Guid _row = Guid.CreateVersion7();
    private Guid _grant = Guid.CreateVersion7();
    private readonly SilentStore _silent = new();

    /// <summary>The store going silent at one kind of call, as it times out.</summary>
    private sealed class SilentStore : IGrantStoreFaults
    {
        public GrantStoreCall? At { get; set; }

        public void Before(string scope, GrantStoreCall call)
        {
            if (At == call)
            {
                throw new TimeoutException("The grant store didn't answer.");
            }
        }
    }

    public PendingConsentTests()
    {
        _ledger = new OAuthGrantsInMemory(_time);
        _recording = new RecordingLedger(_ledger);
        _services = Compose();
    }

    public void Dispose()
    {
        _services.Dispose();
        _tokens.Dispose();
        _api.Dispose();
        _people.Dispose();
    }

    private ServiceProvider Compose(Action<IServiceCollection>? more = null)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton(new ConsentingSettings(new Uri("https://auth.drive.test/oauth/authorize"), new Uri("https://auth.drive.test/oauth/token"),
            "app", "s3cret", new Uri("https://app.test/drive/callback")));
        services.AddSingleton<IOAuthGrantLedger>(_recording);
        services.AddSingleton<IOAuthGrantSeal, PurposeSeal>();
        services.AddSingleton(s => new OAuthGrants(s.GetRequiredService<IOAuthGrantLedger>(), s.GetRequiredService<IOAuthGrantSeal>(), _time) { Faults = _silent });
        services.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("pdrive_authorization_code"), _tokens);
        services.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("pmail_authorization_code"), _tokens);
        services.AddLeveeProvider<PendingDriveApi>(http => http.BaseAddress = new Uri("https://drive.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _api)
            .AddLeveeAuthorizationCode<ConsentingSettings>(s => new AuthorizationCodeClient(s.AuthorizeUrl, s.TokenUrl, s.ClientId, s.ClientSecret, s.RedirectUrl));
        services.AddLeveeProvider<PendingMailApi>(http => http.BaseAddress = new Uri("https://mail.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _api)
            .AddLeveeAuthorizationCode<ConsentingSettings>(s => new AuthorizationCodeClient(s.AuthorizeUrl, s.TokenUrl, s.ClientId, s.ClientSecret,
                new Uri("https://app.test/mail/callback")));
        services.AddLeveeProvider<PendingPeopleApi>(http => http.BaseAddress = new Uri("https://people.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _people)
            .AddLeveeGrantOf<PendingMailApi>();
        more?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private AuthorizationCode<PendingDriveApi> Drive => _services.GetRequiredService<AuthorizationCode<PendingDriveApi>>();

    private Task<T> InAsync<T>(Func<OAuthGrant, Task<T>> step, Effects effects = Effects.Write | Effects.External) =>
        new LedgerNode(_ledger, new PurposeSeal()).InAsync(_tenant, async unit =>
        {
            var call = OAuthGrantConformance.Call(Ada, _tenant);
            var context = effects == (Effects.Write | Effects.External) ? call : new OperationContext(Ada,
                new OperationDescriptor<IOperation<Unit>, Unit>("drive.finish", "A finish.", "test", effects, Idempotency.None, platform: false, @internal: true, metadata: [],
                    errors: [], callerScoped: false, unscoped: false, resultNullable: false, ScopeLevel.Partition), call.Scope, call.Now);
            context.Unit = unit.Unit;
            var grant = OAuthGrant.Read(_grant).Bind(new SealedSlot("levee", "public", "drive_connections", "grant", _row), unit.Unit, typeof(PendingDriveApi));
            using (AmbientOperation.Enter(context))
            {
                return await step(grant);
            }
        }, Ct);

    private Task<OAuthConsentRequest> BeginAsync<TApi>() where TApi : class =>
        InAsync(async grant => (await _services.GetRequiredService<AuthorizationCode<TApi>>().BeginAsync(grant, Ct)).Value, Effects.Write);

    private async Task ConsentAsync(string access)
    {
        _tokens.Issues(access, $"r-{access}");
        var begun = await BeginAsync<PendingDriveApi>();
        var finished = await InAsync(_ => Drive.FinishAsync(new OAuthConsentCallback(begun.Scope, begun.State, $"code-{Guid.NewGuid():N}"), Ct));
        Assert.True(finished.IsSuccess, finished.Error?.Message);
    }

    /// <summary>A finish pending the app's decision, and what its handler does with the pending consent before the operation ends.</summary>
    private async Task<T> PendingAsync<T>(string access, Func<PendingConsent, OAuthGrant, Task<T>> then, string? scope = null)
    {
        _tokens.Answers(HttpStatusCode.OK,
            $$"""{"access_token":"{{access}}","token_type":"bearer","expires_in":3600,"refresh_token":"r-{{access}}"{{(scope is null ? "" : $",\"scope\":\"{scope}\"")}}}""");
        var begun = await BeginAsync<PendingDriveApi>();
        return await InAsync(async grant =>
        {
            var pending = await Drive.FinishPendingAsync(new OAuthConsentCallback(begun.Scope, begun.State, $"code-{Guid.NewGuid():N}"), Ct);
            Assert.True(pending.IsSuccess, pending.Error?.Message);
            return await then(pending.Value, grant);
        });
    }

    private Task<Result<DriveFiles>> FilesAsync(Func<OAuthGrant, ProviderCredential>? credential = null) =>
        InAsync(grant => _services.GetRequiredService<PendingDriveApi>().FilesAsync((credential ?? ProviderCredential.Granted)(grant), Ct), Effects.Read);

    private Task<Result<DriveFiles>> MeAsync(PendingConsent pending) => _services.GetRequiredService<PendingDriveApi>().MeAsync(ProviderCredential.Pending(pending), Ct);

    private static string Count(int count) => $$"""{"count":{{count}}}""";

    [Fact]
    public async Task A_pending_consent_is_read_once_and_sent_only_once_confirmed_while_the_one_before_serves()
    {
        await ConsentAsync("a-1");
        _api.Json(HttpStatusCode.OK, Count(1));
        _api.Json(HttpStatusCode.OK, Count(2));
        _api.Json(HttpStatusCode.OK, Count(3));
        _api.Json(HttpStatusCode.OK, Count(4));

        var generation = await PendingAsync("b-1", async (pending, _) =>
        {
            var during = await FilesAsync();
            var me = await MeAsync(pending);
            var stillDuring = await FilesAsync();
            Assert.Equal((1, 2, 3), (during.Value.Count, me.Value.Count, stillDuring.Value.Count));
            return (await Drive.ConfirmAsync(pending, Ct)).Value;
        }, scope: "files.read email");
        var after = await FilesAsync();

        Assert.Equal(4, after.Value.Count);
        Assert.Equal([("/files", "Bearer a-1"), ("/me", "Bearer b-1"), ("/files", "Bearer a-1"), ("/files", "Bearer b-1")],
            _api.Sent.Select(s => (s.Path, s.Authorization)));
        Assert.Equal(generation, await InAsync(grant => Drive.GenerationAsync(grant, Ct)));
        Assert.Equal(_row, (await PendingAsync("c-1", (pending, _) => Task.FromResult(pending.Connection))));
    }

    [Fact]
    public async Task A_pending_consents_scopes_are_the_ones_its_token_answer_named()
    {
        var scopes = await PendingAsync("b-1", (pending, _) => Task.FromResult(pending.Scopes), scope: "files.read  email,profile");
        var none = await PendingAsync("c-1", (pending, _) => Task.FromResult(pending.Scopes));

        Assert.Equal(["files.read", "email", "profile"], scopes);
        Assert.Empty(none);
    }

    [Fact]
    public async Task A_rejected_pending_consent_leaves_the_one_before_and_is_decided_once()
    {
        await ConsentAsync("a-1");
        _api.Json(HttpStatusCode.OK, Count(1));

        var refused = await PendingAsync("b-1", async (pending, _) =>
        {
            await Drive.RejectAsync(pending, Ct);
            await Drive.RejectAsync(pending, Ct);
            return await Assert.ThrowsAsync<InvalidOperationException>(() => Drive.ConfirmAsync(pending, Ct));
        });
        var files = await FilesAsync();

        Assert.Contains("confirmed after it was rejected", refused.Message, StringComparison.Ordinal);
        Assert.Equal("Bearer a-1", Assert.Single(_api.Sent).Authorization);
        Assert.Equal(1, files.Value.Count);
    }

    [Fact]
    public async Task A_reject_after_a_confirm_changes_nothing()
    {
        _api.Json(HttpStatusCode.OK, Count(1));

        await PendingAsync("b-1", async (pending, _) =>
        {
            Assert.True((await Drive.ConfirmAsync(pending, Ct)).IsSuccess);
            await Drive.RejectAsync(pending, Ct);
            return Unit.Value;
        });

        Assert.Equal(1, (await FilesAsync()).Value.Count);
        Assert.Equal("Bearer b-1", Assert.Single(_api.Sent).Authorization);
    }

    [Fact]
    public async Task A_newer_consent_supersedes_one_still_pending_and_a_late_decision_on_it_touches_nothing()
    {
        await ConsentAsync("a-1");
        _api.Json(HttpStatusCode.OK, Count(1));

        var late = await PendingAsync("b-1", async (pending, _) =>
        {
            await PendingAsync("c-1", async (newer, _) => (await Drive.ConfirmAsync(newer, Ct)).Value);
            return await Drive.ConfirmAsync(pending, Ct);
        });
        await PendingAsync("d-1", async (pending, _) =>
        {
            await PendingAsync("e-1", (_, _) => Task.FromResult(Unit.Value));
            await Drive.RejectAsync(pending, Ct);
            return Unit.Value;
        });
        var files = await FilesAsync();

        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, late.Error?.Code);
        Assert.Equal("Bearer c-1", Assert.Single(_api.Sent).Authorization);
        Assert.Equal(1, files.Value.Count);
    }

    [Fact]
    public async Task A_disconnect_ends_a_pending_consent_and_the_one_that_stood()
    {
        await ConsentAsync("a-1");

        var confirmed = await PendingAsync("b-1", async (pending, _) =>
        {
            await InAsync(async grant =>
            {
                await Drive.DisconnectAsync(grant, Ct);
                return Unit.Value;
            });
            return await Drive.ConfirmAsync(pending, Ct);
        });

        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, confirmed.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentRequired, (await FilesAsync()).Error?.Code);
        Assert.Empty(_api.Sent);
    }

    [Fact]
    public async Task A_pending_consent_past_its_attempts_lifetime_is_never_confirmed()
    {
        var confirmed = await PendingAsync("b-1", async (pending, _) =>
        {
            _time.Advance(TimeSpan.FromMinutes(10));
            return await Drive.ConfirmAsync(pending, Ct);
        });

        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, confirmed.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentRequired, (await FilesAsync()).Error?.Code);
    }

    [Fact]
    public async Task A_pending_consents_token_goes_to_the_read_of_who_consented_alone_once_and_in_its_own_operation()
    {
        _api.Json(HttpStatusCode.OK, Count(1));
        PendingConsent? escaped = null;

        var (other, again) = await PendingAsync("b-1", async (pending, _) =>
        {
            escaped = pending;
            var other = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _services.GetRequiredService<PendingDriveApi>().FilesAsync(ProviderCredential.Pending(pending), Ct));
            Assert.True((await MeAsync(pending)).IsSuccess);
            var again = await Assert.ThrowsAsync<InvalidOperationException>(() => MeAsync(pending));
            return (other, again);
        });
        var elsewhere = await Assert.ThrowsAsync<InvalidOperationException>(() => InAsync(_ => MeAsync(escaped!)));
        var confirmedElsewhere = await Assert.ThrowsAsync<InvalidOperationException>(() => InAsync(_ => Drive.ConfirmAsync(escaped!, Ct)));

        Assert.Contains("pdrive files.list was sent with the token of", other.Message, StringComparison.Ordinal);
        Assert.Contains("that read was sent already", again.Message, StringComparison.Ordinal);
        Assert.Contains("outside the operation that finished it", elsewhere.Message, StringComparison.Ordinal);
        Assert.Contains("outside the operation that finished it", confirmedElsewhere.Message, StringComparison.Ordinal);
        Assert.Equal(["/me"], _api.Sent.Select(s => s.Path));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, LeveeErrors.ProviderCredentialRefused)]
    [InlineData(HttpStatusCode.ServiceUnavailable, LeveeErrors.ProviderUnavailable)]
    public async Task A_read_of_who_consented_is_handed_to_the_wire_once_whatever_it_answers(HttpStatusCode status, string code)
    {
        _api.Json(status, "{}");
        _api.Json(HttpStatusCode.OK, Count(1));

        var me = await PendingAsync("b-1", (pending, _) => MeAsync(pending));

        Assert.Equal(code, me.Error?.Code);
        Assert.Equal("Bearer b-1", Assert.Single(_api.Sent).Authorization);
        Assert.DoesNotContain(_tokens.Sent, s => s.Body.Contains("grant_type=refresh_token", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_decision_waits_for_a_read_already_on_its_way_to_the_wire()
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var steps = new List<string>();
        _api.Then(async _ =>
        {
            reached.SetResult();
            await answer.Task;
            lock (steps)
            {
                steps.Add("read");
            }
            return ScriptedWire.Answer(HttpStatusCode.OK, Count(7));
        });

        var order = await PendingAsync("b-1", async (pending, _) =>
        {
            var read = MeAsync(pending);
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            var confirm = Drive.ConfirmAsync(pending, Ct).ContinueWith(t => { lock (steps) { steps.Add("confirm"); } return t.Result; }, TaskScheduler.Default);
            await Task.Delay(50, Ct);
            Assert.False(confirm.IsCompleted);
            answer.SetResult();
            await Task.WhenAll(read, confirm).WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.True((await confirm).IsSuccess);
            return steps;
        });

        Assert.Equal(["read", "confirm"], order);
    }

    [Fact]
    public async Task A_send_after_a_confirm_in_the_same_operation_is_refused_rather_than_waiting_on_it()
    {
        var refused = await PendingAsync("b-1", async (pending, grant) =>
        {
            await Drive.ConfirmAsync(pending, Ct);
            return await Assert.ThrowsAsync<InvalidOperationException>(() => _services.GetRequiredService<PendingDriveApi>().FilesAsync(ProviderCredential.Granted(grant), Ct));
        });

        Assert.Contains("after confirming a consent of it in the same operation", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_api.Sent);
    }

    [Fact]
    public async Task A_send_naming_its_consent_is_sent_under_that_one_alone()
    {
        await ConsentAsync("a-1");
        var former = await InAsync(grant => Drive.GenerationAsync(grant, Ct));
        var confirmed = await PendingAsync("b-1", async (pending, _) => (await Drive.ConfirmAsync(pending, Ct)).Value);
        _api.Json(HttpStatusCode.OK, Count(5));

        var stale = await FilesAsync(grant => ProviderCredential.Granted(grant, former));
        var current = await FilesAsync(grant => ProviderCredential.Granted(grant, ConsentGeneration.Parse(confirmed.ToString())));

        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, stale.Error?.Code);
        Assert.Equal(5, current.Value.Count);
        Assert.Equal("Bearer b-1", Assert.Single(_api.Sent).Authorization);
    }

    [Fact]
    public async Task A_confirm_continues_only_the_consent_standing_and_a_refused_continuation_leaves_it_waiting()
    {
        await ConsentAsync("a-1");
        var standing = await InAsync(grant => Drive.GenerationAsync(grant, Ct));
        await PendingAsync("a-2", async (pending, _) => (await Drive.ConfirmAsync(pending, Ct)).Value);
        var older = standing;
        standing = await InAsync(grant => Drive.GenerationAsync(grant, Ct));

        var (refused, confirmed) = await PendingAsync("b-1", async (pending, _) =>
            (await Drive.ConfirmContinuingAsync(pending, older, Ct), await Drive.ConfirmContinuingAsync(pending, standing, Ct)));

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.ProviderConsentDiscontinued), (refused.Error?.Kind, refused.Error?.Code));
        Assert.Contains("Fix: confirm it with ConfirmAsync(pending, ct)", refused.Error!.Message, StringComparison.Ordinal);
        Assert.True(confirmed.IsSuccess, confirmed.Error?.Message);
        Assert.Equal(confirmed.Value, await InAsync(grant => Drive.GenerationAsync(grant, Ct)));
    }

    [Fact]
    public async Task A_confirm_continuing_another_grants_generation_is_refused_as_a_bug()
    {
        await ConsentAsync("a-1");
        var former = await InAsync(grant => Drive.GenerationAsync(grant, Ct));
        _grant = Guid.CreateVersion7();
        await ConsentAsync("n-1");

        var thrown = await PendingAsync("n-2", (pending, _) => Assert.ThrowsAsync<InvalidOperationException>(() => Drive.ConfirmContinuingAsync(pending, former, Ct)));

        Assert.StartsWith("pdrive's pending consent for ", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("as continuing a generation of another grant", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_store_that_doesnt_answer_a_read_of_who_consented_or_of_the_consent_standing_is_the_stores()
    {
        await ConsentAsync("a-1");

        var (read, generation) = await PendingAsync("b-1", async (pending, grant) =>
        {
            _silent.At = GrantStoreCall.Decision;
            try
            {
                return (await MeAsync(pending), await Assert.ThrowsAsync<OperationFailedException>(() => Drive.GenerationAsync(grant, Ct)));
            }
            finally
            {
                _silent.At = null;
            }
        });

        Assert.Equal(LeveeErrors.StoreUnavailable, read.Error?.Code);
        Assert.Equal((ErrorKind.Unavailable, LeveeErrors.StoreUnavailable), (generation.Error.Kind, generation.Error.Code));
        Assert.Empty(_api.Sent);
    }

    [Fact]
    public async Task A_generation_of_a_grant_made_again_on_the_row_is_never_the_new_ones()
    {
        await ConsentAsync("a-1");
        var former = await InAsync(grant => Drive.GenerationAsync(grant, Ct));
        _grant = Guid.CreateVersion7();
        await ConsentAsync("n-1");

        var stale = await FilesAsync(grant => ProviderCredential.Granted(grant, former));

        Assert.Equal(former.Value, (await InAsync(grant => Drive.GenerationAsync(grant, Ct))).Value);
        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, stale.Error?.Code);
        Assert.Empty(_api.Sent);
    }

    [Fact]
    public async Task A_pending_consent_is_finished_by_a_write_alone()
    {
        var begun = await BeginAsync<PendingDriveApi>();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InAsync(_ => Drive.FinishPendingAsync(new OAuthConsentCallback(begun.Scope, begun.State, "code-1"), Ct), Effects.External));

        Assert.Contains("doesn't declare Effects.Write", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_tokens.Sent);
    }

    [Fact]
    public async Task A_pending_consent_of_one_provider_is_read_by_a_provider_sharing_its_grant_and_no_other()
    {
        _tokens.Issues("m-1", "rm-1");
        var begun = await BeginAsync<PendingMailApi>();
        _people.Json(HttpStatusCode.OK, Count(9));

        var (read, byDrive) = await InAsync(async _ =>
        {
            var pending = (await _services.GetRequiredService<AuthorizationCode<PendingMailApi>>().FinishPendingAsync(
                new OAuthConsentCallback(begun.Scope, begun.State, $"code-{Guid.NewGuid():N}"), Ct)).Value;
            var byDrive = await Assert.ThrowsAsync<InvalidOperationException>(() => MeAsync(pending));
            return (await _services.GetRequiredService<PendingPeopleApi>().MeAsync(ProviderCredential.Pending(pending), Ct), byDrive);
        });

        Assert.Equal(9, read.Value.Count);
        Assert.Equal(("/people/me", "Bearer m-1"), (Assert.Single(_people.Sent).Path, _people.Sent.Single().Authorization));
        Assert.Contains("which is another provider's grant", byDrive.Message, StringComparison.Ordinal);
        Assert.Empty(_api.Sent);
    }

    /// <summary>A pending consent of <see cref="PendingMailApi"/>'s, and what its handler does with it before the operation ends.</summary>
    private async Task<T> MailPendingAsync<T>(Func<PendingConsent, PendingMailApi, PendingPeopleApi, Task<T>> then)
    {
        _tokens.Issues("m-1", "rm-1");
        var begun = await BeginAsync<PendingMailApi>();
        return await InAsync(async _ =>
        {
            var pending = (await _services.GetRequiredService<AuthorizationCode<PendingMailApi>>().FinishPendingAsync(
                new OAuthConsentCallback(begun.Scope, begun.State, $"code-{Guid.NewGuid():N}"), Ct)).Value;
            return await then(pending, _services.GetRequiredService<PendingMailApi>(), _services.GetRequiredService<PendingPeopleApi>());
        });
    }

    [Fact]
    public async Task Each_read_of_who_consented_among_a_grants_providers_is_sent_once()
    {
        _api.Json(HttpStatusCode.OK, Count(1));
        _api.Json(HttpStatusCode.OK, Count(2));
        _people.Json(HttpStatusCode.OK, Count(3));

        var (reads, again, unmarked) = await MailPendingAsync(async (pending, mail, people) =>
        {
            var credential = ProviderCredential.Pending(pending);
            // Two of the owner's, and a sharer's named as one of them.
            var reads = new[] { await mail.ProfileAsync(credential, Ct), await mail.UserInfoAsync(credential, Ct), await people.ProfileAsync(credential, Ct) };
            var again = new[]
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => mail.ProfileAsync(credential, Ct)),
                await Assert.ThrowsAsync<InvalidOperationException>(() => mail.UserInfoAsync(credential, Ct)),
                await Assert.ThrowsAsync<InvalidOperationException>(() => people.ProfileAsync(credential, Ct)),
            };
            var unmarked = await Assert.ThrowsAsync<InvalidOperationException>(() => mail.MessagesAsync(credential, Ct));
            return (reads, again, unmarked);
        });

        Assert.Equal([1, 2, 3], reads.Select(r => r.Value.Count));
        Assert.Equal([("/profile", "Bearer m-1"), ("/userinfo", "Bearer m-1")], _api.Sent.Select(s => (s.Path, s.Authorization)));
        Assert.Equal(("/profile", "Bearer m-1"), (Assert.Single(_people.Sent).Path, _people.Sent.Single().Authorization));
        Assert.Equal(["pmail profile", "pmail userinfo", "ppeople profile"], again.Select(e => e.Message[..e.Message.IndexOf(" was sent", StringComparison.Ordinal)]));
        Assert.All(again, e => Assert.Contains("that read was sent already", e.Message, StringComparison.Ordinal));
        Assert.Contains("pmail messages.list was sent with the token of", unmarked.Message, StringComparison.Ordinal);
        Assert.Contains("which goes only to the reads of who consented", unmarked.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task No_read_of_who_consented_is_sent_after_the_app_decides(bool confirm)
    {
        _api.Json(HttpStatusCode.OK, Count(1));
        var consents = _services.GetRequiredService<AuthorizationCode<PendingMailApi>>();

        var late = await MailPendingAsync(async (pending, mail, people) =>
        {
            Assert.True((await mail.ProfileAsync(ProviderCredential.Pending(pending), Ct)).IsSuccess);
            if (confirm)
            {
                Assert.True((await consents.ConfirmAsync(pending, Ct)).IsSuccess);
            }
            else
            {
                await consents.RejectAsync(pending, Ct);
            }
            return await Assert.ThrowsAsync<InvalidOperationException>(() => people.MeAsync(ProviderCredential.Pending(pending), Ct));
        });

        Assert.Contains("the app decided on it", late.Message, StringComparison.Ordinal);
        Assert.Single(_api.Sent);
        Assert.Empty(_people.Sent);
    }

    [Fact]
    public async Task Several_reads_of_who_consented_among_a_grants_providers_start()
    {
        await using var built = Compose();

        Assert.Empty(await AuthorizationCodeAtStart.Instance.ProblemsAsync(built, Ct));
    }
}
