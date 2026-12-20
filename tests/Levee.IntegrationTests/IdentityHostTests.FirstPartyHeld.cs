using System.Net;
using System.Net.Http.Json;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A first-party sign-in's steps held to what they answer under strain: a send whose delivery throws, a code that can't be one,
/// a challenge's hour's cap, a verification's ten minutes, a client registered again under its id, and
/// the digest a native app's evidence signs.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>The app's first-party web deleted and registered again under its id, as an owner remaking it would.</summary>
    private static async Task ReRegisterFirstAsync(Database db)
    {
        await using var source = NpgsqlDataSource.Create(db.Owner);
        await using (var removed = source.CreateCommand("""delete from identity."OpenIddictApplications" where "ClientId" = 'first'"""))
        {
            await removed.ExecuteNonQueryAsync(Ct);
        }
        await LeveeIdentitySetup.WebClientAsync(source, "first", "first-secret", new Uri(Web), new Uri("https://web.test/signout-callback-oidc"), guests: true,
            firstParty: true, Ct);
    }

    [Fact]
    public async Task A_send_whose_delivery_throws_answers_as_one_that_went()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => m.EmailCodes(code => code.Address.StartsWith("throws-", StringComparison.Ordinal)
            ? throw new InvalidOperationException("The vendor's client threw.")
            : new SendEmailCode(code.Address, code.Code)));
        using var api = Client(app);

        var (went, wentBody) = await FirstSendAsync(api, Address());
        var (threw, threwBody) = await FirstSendAsync(api, "throws-" + Address());

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (went, threw));
        Assert.Equal(wentBody.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal),
            threwBody.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(Field(wentBody, "expires_in"), Field(threwBody, "expires_in"));
    }

    [Fact]
    public async Task A_code_that_cant_be_one_is_a_try_held_to_its_challenge_as_any_wrong_one()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        using var api = Client(app);

        var (session, _) = await FirstVerifiedAsync(api, Address());
        var onVerified = Error((await FirstVerifyAsync(api, session, "")).Body);
        // An account holds the address: a try that can't be a code counts towards no lockout, a wrong guess at its code does.
        var address = Address();
        await CodeSignInAsync(Client(app), address);
        var (_, challenge) = await FirstSendAsync(api, address);
        var live = challenge.GetProperty("auth_session").GetString()!;
        var tries = new List<string>();
        foreach (var code in new[] { "", new string('1', 33), "abcdef", "12-34-5", "1234567" })
        {
            tries.Add(Error((await FirstVerifyAsync(api, live, code)).Body));
        }
        var afterMalformed = (await FirstPartyHolderAsync(app, address))!.AccessFailedCount;
        var (right, rightBody) = await FirstVerifyAsync(api, live, Outbox.Last(address));
        var (_, guessed) = await FirstSendAsync(api, address);
        await FirstVerifyAsync(api, guessed.GetProperty("auth_session").GetString()!, Outbox.Last(address) == "000000" ? "111111" : "000000");
        var afterGuess = (await FirstPartyHolderAsync(app, address))!.AccessFailedCount;

        Assert.Equal((0, 1), (afterMalformed, afterGuess));
        Assert.Equal("expired_code", onVerified);
        Assert.All(tries, t => Assert.Equal("invalid_code", t));
        Assert.Equal((HttpStatusCode.TooManyRequests, "too_many_attempts"), (right, Error(rightBody)));
    }

    [Fact]
    public async Task A_visitors_challenges_at_a_client_are_capped_an_hour_and_at_another_client_counted_apart()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await HostAsync(db, m => { Codes(m); m.CodesPerClientPerHour = 2; }, services: s => s.AddSingleton<TimeProvider>(clock));
        using var api = Client(app);

        var first = await FirstSendAsync(api, Address());
        var second = await FirstSendAsync(api, Address());
        using var third = await api.PostAsync("connect/challenge", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = "first", ["client_secret"] = "first-secret", ["login_hint"] = Address(), ["levee_address"] = "203.0.113.40",
        }), Ct);
        var thirdBody = await third.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Ct);
        // Another client's challenge from the same visitor is its own count, but the visitor's codes are the provider's: held back.
        var siblings = Address();
        var (sibling, _) = await FirstSendAsync(api, siblings, client: "first-two");
        var elsewhereAddress = Address();
        var (elsewhere, _) = await ChallengeAsync(api, ("client_id", "first"), ("client_secret", "first-secret"), ("login_hint", elsewhereAddress),
            ("levee_address", "203.0.113.41"));
        clock.Advance(TimeSpan.FromHours(1));
        var (anHourOn, _) = await FirstSendAsync(api, Address());

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.Status, second.Status));
        Assert.Equal((HttpStatusCode.TooManyRequests, "slow_down"), (third.StatusCode, Error(thirdBody)));
        Assert.NotNull(third.Headers.RetryAfter?.Delta);
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK), (sibling, elsewhere, anHourOn));
        Assert.Equal(("", 1), (Outbox.Last(siblings), Outbox.Codes[elsewhereAddress].Count));
    }

    [Fact]
    public async Task A_verification_is_redeemed_within_its_ten_minutes_and_never_after()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await HostAsync(db, Codes, services: s => s.AddSingleton<TimeProvider>(clock));
        using var api = Client(app);

        var (inTime, inTimeVerification) = await FirstVerifiedAsync(api, Address());
        clock.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(1));
        var (redeemed, _) = await FirstGrantAsync(api, inTimeVerification, inTime);
        var (late, lateVerification) = await FirstVerifiedAsync(api, Address());
        clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));
        var (refused, refusal) = await FirstGrantAsync(api, lateVerification, late);

        Assert.Equal(HttpStatusCode.OK, redeemed);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), (refused, Error(refusal)));
    }

    [Fact]
    public async Task A_client_registered_again_under_its_id_holds_none_of_the_challenges_its_last_registration_began()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        using var api = Client(app);
        var (verifiedSession, verification) = await FirstVerifiedAsync(api, Address());
        var address = Address();
        var (_, challenge) = await FirstSendAsync(api, address);
        var session = challenge.GetProperty("auth_session").GetString()!;

        await ReRegisterFirstAsync(db);
        var (check, checkBody) = await FirstVerifyAsync(api, session, Outbox.Last(address));
        var (grant, grantBody) = await FirstGrantAsync(api, verification, verifiedSession);
        // The registration made again works: what refused the old challenges is whose they were, not a client broken by the change.
        await FirstVerifiedAsync(api, Address());

        Assert.Equal((HttpStatusCode.BadRequest, "invalid_session"), (check, Error(checkBody)));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), (grant, Error(grantBody)));
    }

    [Fact]
    public async Task A_wrong_guess_counts_towards_the_accounts_lockout_whether_or_not_the_client_waits_for_the_answer()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        var address = Address();
        await CodeSignInAsync(Client(app), address);
        var id = (await FirstPartyHolderAsync(app, address))!.Id;
        var session = (await FirstSendAsync(Client(app), address)).Body.GetProperty("auth_session").GetString()!;
        var wrong = Outbox.Last(address) == "000000" ? "111111" : "000000";

        using var gone = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using (var held = await Held.TakeAsync(db, AccountRow(id)))
        {
            var abandoned = Task.Run(async () =>
            {
                using var response = await Client(app).PostAsync("connect/challenge", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = "first", ["client_secret"] = "first-secret", ["auth_session"] = session, ["code"] = wrong,
                }), gone.Token);
            }, Ct);
            await held.WaitedOnByAsync(1);
            await gone.CancelAsync();
            await held.ReleaseAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
        }
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while ((await FirstPartyHolderAsync(app, address))!.AccessFailedCount == 0 && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(50, Ct);
        }

        Assert.Equal(1, (await FirstPartyHolderAsync(app, address))!.AccessFailedCount);
    }

    [Fact]
    public async Task Wrong_guesses_at_once_each_count_towards_the_accounts_lockout()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        using var api = Client(app);
        var address = Address();
        await CodeSignInAsync(Client(app), address);
        // One live code, guessed at four times at once: each guess its own try, each counted.
        var session = (await FirstSendAsync(api, address)).Body.GetProperty("auth_session").GetString()!;
        var wrong = Outbox.Last(address) == "000000" ? "111111" : "000000";

        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => FirstVerifyAsync(Client(app), session, wrong)));

        Assert.All(answers, a => Assert.Equal("invalid_code", Error(a.Body)));
        Assert.Equal(4, (await FirstPartyHolderAsync(app, address))!.AccessFailedCount);
    }

    [Fact]
    public async Task A_verification_is_redeemed_only_under_the_issuer_it_was_signed_by_exactly()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        using var api = Client(app);
        var (session, verification) = await FirstVerifiedAsync(api, Address());
        var signed = new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(verification);
        var server = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<OpenIddict.Server.OpenIddictServerOptions>>().CurrentValue;
        // The same challenge's verification, signed by this provider's key under its issuer spelled without its trailing slash.
        var respelled = Verifications.Issue(server, signed.Issuer.TrimEnd('/'), "first", Guid.Parse(signed.Id), CodeChannel.Email,
            signed.GetClaim(Verifications.Address).Value, signed.IssuedAt, signed.ValidTo);

        var (refused, refusal) = await FirstGrantAsync(api, respelled, session);
        var (redeemed, _) = await FirstGrantAsync(api, verification, session);

        Assert.EndsWith("/", signed.Issuer, StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), (refused, Error(refusal)));
        Assert.Equal(HttpStatusCode.OK, redeemed);
    }

    [Fact]
    public async Task A_code_typed_with_spaces_or_dashes_is_the_code()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        using var api = Client(app);
        var address = Address();
        var (_, challenge) = await FirstSendAsync(api, address);
        var code = Outbox.Last(address);

        var (typed, _) = await FirstVerifyAsync(api, challenge.GetProperty("auth_session").GetString()!, $"{code[..3]} - {code[3..]}");

        Assert.Equal(HttpStatusCode.OK, typed);
    }

    [Fact]
    public async Task A_wrong_guess_whose_account_cant_be_counted_spends_none_of_its_challenges_tries()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        using var api = Client(app);
        var address = Address();
        await CodeSignInAsync(Client(app), address);
        var (_, challenge) = await FirstSendAsync(api, address);
        var session = challenge.GetProperty("auth_session").GetString()!;
        var wrong = Outbox.Last(address) == "000000" ? "111111" : "000000";

        // The account's count can't be written: the guess and its try land together, or neither does.
        await PostgresFixture.ExecuteOnAsync(db.Owner, "revoke update on identity.\"AspNetUsers\" from identity");
        HttpStatusCode? failed;
        try
        {
            failed = (await FirstVerifyAsync(api, session, wrong)).Status;
        }
        catch (Npgsql.PostgresException e) when (e.SqlState == "42501" && e.MessageText.Contains("AspNetUsers", StringComparison.Ordinal))
        {
            // The test server hands the Host's failure to its caller.
            failed = null;
        }
        await PostgresFixture.ExecuteOnAsync(db.Owner, "grant update on identity.\"AspNetUsers\" to identity");
        var tries = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            tries.Add(Error((await FirstVerifyAsync(api, session, wrong)).Body));
        }

        Assert.NotEqual(HttpStatusCode.BadRequest, failed);
        Assert.All(tries, t => Assert.Equal("invalid_code", t));
        // The five that landed each counted: the account's lockout reached.
        Assert.NotNull((await FirstPartyHolderAsync(app, address))!.LockoutEnd);
    }

    [Fact]
    public async Task Wrong_guesses_at_once_on_the_smallest_pool_each_answer_and_count()
    {
        var db = await DatabaseAsync();
        // Two connections, the least sign-in starts with, and a short wait for one: a try that took a second while holding the
        // challenge's lock would wait on the other's, and time out.
        await using var app = await HostAsync(db, Codes, services: s => s.AddKeyedSingleton(IdentitySchema.Login, (sp, _) => LeveeDataSource.Create(
            sp.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(), sp.GetRequiredService<Microsoft.Extensions.Hosting.IHostEnvironment>(),
            IdentitySchema.Login, o => o.Builder = b => (b.ConnectionStringBuilder.MaxPoolSize, b.ConnectionStringBuilder.Timeout) = (2, 3))));
        using var api = Client(app);
        var address = Address();
        await CodeSignInAsync(Client(app), address);
        var session = (await FirstSendAsync(api, address)).Body.GetProperty("auth_session").GetString()!;
        var wrong = Outbox.Last(address) == "000000" ? "111111" : "000000";

        // The challenge's row held here until both tries wait on it, each holding one of the pool's two connections: the one
        // that gets it next has none to borrow.
        var answered = await AtOnceAsync(db, ChallengeRows, () => FirstVerifyAsync(Client(app), session, wrong), () => FirstVerifyAsync(Client(app), session, wrong));

        Assert.All(answered, a => Assert.Equal((HttpStatusCode.BadRequest, "invalid_code"), (a.Status, Error(a.Body))));
        Assert.Equal(2, (await FirstPartyHolderAsync(app, address))!.AccessFailedCount);
    }

    [Fact]
    public async Task A_web_names_its_credentials_by_http_basic_as_at_the_token_endpoint_or_in_the_body_never_both()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        using var api = Client(app);
        var address = Address();
        async Task<(HttpStatusCode Status, System.Text.Json.JsonElement Body)> BasicAsync(params (string Key, string Value)[] fields) =>
            await HeaderAsync(Convert.ToBase64String("first:first-secret"u8.ToArray()), fields);
        async Task<(HttpStatusCode Status, System.Text.Json.JsonElement Body)> HeaderAsync(string credentials, params (string Key, string Value)[] fields)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "connect/challenge")
            {
                Content = new FormUrlEncodedContent(fields.Select(f => KeyValuePair.Create(f.Key, f.Value))),
            };
            request.Headers.TryAddWithoutValidation("Authorization", "Basic " + credentials);
            using var response = await api.SendAsync(request, Ct);
            return (response.StatusCode, await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Ct));
        }

        // A client that waits to be asked: the endpoint's 401 names Basic, and the same request with it goes through.
        using var unasked = await api.PostAsync("connect/challenge", new FormUrlEncodedContent(new Dictionary<string, string> { ["login_hint"] = address }), Ct);
        var (sent, challenge) = await BasicAsync(("login_hint", address), ("levee_address", "203.0.113.40"));
        var (verified, _) = await BasicAsync(("auth_session", challenge.GetProperty("auth_session").GetString()!), ("code", Outbox.Last(address)));
        var (twice, twiceBody) = await BasicAsync(("client_secret", "first-secret"), ("login_hint", Address()));
        // Credentials that can't be read say so, never that they were sent twice.
        var unreadable = new List<(HttpStatusCode Status, System.Text.Json.JsonElement Body)>();
        foreach (var credentials in new[] { "not base64!", Convert.ToBase64String("first-and-no-colon"u8.ToArray()) })
        {
            unreadable.Add(await HeaderAsync(credentials, ("login_hint", Address())));
        }

        Assert.Equal((HttpStatusCode.Unauthorized, "Basic"), (unasked.StatusCode, unasked.Headers.WwwAuthenticate.Single().Scheme));
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (sent, verified));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), (twice, Error(twiceBody)));
        Assert.Contains("sent once", twiceBody.GetProperty("error_description").GetString(), StringComparison.Ordinal);
        Assert.All(unreadable, u =>
        {
            Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), (u.Status, Error(u.Body)));
            Assert.Contains("can be read", u.Body.GetProperty("error_description").GetString(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void A_try_whose_outcome_was_never_set_verifies_and_spends_nothing()
    {
        Assert.NotEqual(Verified.Yes, default(Verification).Outcome);
        Assert.NotEqual(Redeemed.Yes, default(Redeemed));
    }

    [Fact]
    public async Task A_challenge_the_store_never_writes_is_refused_by_its_table()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        using var api = Client(app);
        // The store's own lifecycle holds: sent, verified, redeemed.
        var (session, verification) = await FirstVerifiedAsync(api, Address());
        var (redeemed, _) = await FirstGrantAsync(api, verification, session);
        var (sent, _) = await FirstSendAsync(api, Address());
        await using var identity = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(db.Owner) { Username = "identity", Password = "identity" }.ConnectionString);
        async Task<string?> RefusedAsync(string set)
        {
            await using var command = identity.CreateCommand($"update identity.levee_sign_in_challenges set {set} where verified_at is null");
            try
            {
                await command.ExecuteNonQueryAsync(Ct);
                return null;
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.CheckViolation)
            {
                return e.ConstraintName;
            }
        }

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (redeemed, sent));
        Assert.Equal("levee_sign_in_challenges_redeemed", await RefusedAsync("redeemed_at = now()"));
        Assert.Equal("levee_sign_in_challenges_verified", await RefusedAsync("verified_at = now()"));
        Assert.Equal("levee_sign_in_challenges_verified", await RefusedAsync("verified_at = now(), verification_expires_at = now() - interval '1 minute'"));
        Assert.Equal("levee_sign_in_challenges_attempts", await RefusedAsync("attempts = -1"));
    }

    [Fact]
    public void A_native_apps_evidence_signs_this_digest_of_each_step()
    {
        // Computed apart from the provider, from the contract FirstPartyAttempt.Request states: a change to either is a change to what apps sign.
        Assert.Equal("tNRDYgwhKaF_5U8oZVwpyfNj9sO-cmrSHB6bQLxmoDc",
            FirstPartyClients.Request("https://id.example/", FirstPartyStep.Send, "notes-app", "person@example.test"));
        Assert.Equal("IbQIQA6wK5ztZqmb6gKXlBoBG1F3e3UXWf0FuGljcdY",
            FirstPartyClients.Request("https://id.example/", FirstPartyStep.Verify, "notes-app", "c2Vzc2lvbg", "123456"));
        Assert.Equal("I2LGZZ-XNpjjSlaClGzF_2xRuB7x9azi1Zssivln95w",
            FirstPartyClients.Request("https://id.example/", FirstPartyStep.SignIn, "notes-app", "c2Vzc2lvbg", "dmVyaWZpY2F0aW9u", "openid offline_access"));
        // The scope as the request sends it: the same scopes in another order are another request.
        Assert.Equal("lgx_fnKp3JZIzo1giwE4APx2gen2QNzsCMW8-1mFf6w",
            FirstPartyClients.Request("https://id.example/", FirstPartyStep.SignIn, "notes-app", "c2Vzc2lvbg", "dmVyaWZpY2F0aW9u", "offline_access openid"));
    }
}
