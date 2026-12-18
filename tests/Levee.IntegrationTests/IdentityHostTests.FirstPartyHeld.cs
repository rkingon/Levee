using System.Net;
using System.Net.Http.Json;
using Levee.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A first-party sign-in's steps held to what they answer under strain: a send whose delivery throws, a code that can't be one,
/// two right codes at once, a challenge's hour's cap, a verification's ten minutes, a client registered again under its id, and
/// the digest a native app's evidence signs.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static async Task ReRegisterFirstAsync(Database db, string secret = "first-secret", bool fresh = false)
    {
        await using var source = NpgsqlDataSource.Create(db.Owner);
        if (fresh)
        {
            await using var removed = source.CreateCommand("""delete from identity."OpenIddictApplications" where "ClientId" = 'first'""");
            await removed.ExecuteNonQueryAsync(Ct);
        }
        await LeveeIdentitySetup.WebClientAsync(source, "first", secret, new Uri(Web), new Uri("https://web.test/signout-callback-oidc"), guests: true,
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
        var address = Address();
        var (_, challenge) = await FirstSendAsync(api, address);
        var live = challenge.GetProperty("auth_session").GetString()!;
        var tries = new List<string>();
        foreach (var code in new[] { "", new string('1', 33), "", new string('2', 40), "" })
        {
            tries.Add(Error((await FirstVerifyAsync(api, live, code)).Body));
        }
        var (right, rightBody) = await FirstVerifyAsync(api, live, Outbox.Last(address));

        Assert.Equal("expired_code", onVerified);
        Assert.All(tries, t => Assert.Equal("invalid_code", t));
        Assert.Equal((HttpStatusCode.TooManyRequests, "too_many_attempts"), (right, Error(rightBody)));
    }

    [Fact]
    public async Task Two_right_codes_at_once_verify_one_challenge_once()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        using var api = Client(app);
        var address = Address();
        var (_, challenge) = await FirstSendAsync(api, address);
        var session = challenge.GetProperty("auth_session").GetString()!;
        var code = Outbox.Last(address);
        using var other = Client(app);

        var answers = await Task.WhenAll(FirstVerifyAsync(api, session, code), FirstVerifyAsync(other, session, code));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest], answers.Select(a => a.Status).Order());
        Assert.Equal("expired_code", Error(answers.Single(a => a.Status == HttpStatusCode.BadRequest).Body));
    }

    [Fact]
    public async Task A_visitors_challenges_at_a_client_are_capped_an_hour_and_at_another_client_counted_apart()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => { Codes(m); m.CodesPerClientPerHour = 2; });
        using var api = Client(app);

        var first = await FirstSendAsync(api, Address());
        var second = await FirstSendAsync(api, Address());
        using var third = await api.PostAsync("connect/challenge", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = "first", ["client_secret"] = "first-secret", ["login_hint"] = Address(), ["levee_address"] = "203.0.113.40",
        }), Ct);
        var thirdBody = await third.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Ct);
        var (sibling, _) = await FirstSendAsync(api, Address(), client: "first-two");
        var (elsewhere, _) = await ChallengeAsync(api, ("client_id", "first"), ("client_secret", "first-secret"), ("login_hint", Address()),
            ("levee_address", "203.0.113.41"));

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.Status, second.Status));
        Assert.Equal((HttpStatusCode.TooManyRequests, "slow_down"), (third.StatusCode, Error(thirdBody)));
        Assert.NotNull(third.Headers.RetryAfter?.Delta);
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (sibling, elsewhere));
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

        await ReRegisterFirstAsync(db, fresh: true);
        var (check, checkBody) = await FirstVerifyAsync(api, session, Outbox.Last(address));
        var (grant, grantBody) = await FirstGrantAsync(api, verification, verifiedSession);
        // The registration made again begins and verifies its own.
        await FirstVerifiedAsync(api, Address());

        Assert.Equal((HttpStatusCode.BadRequest, "invalid_session"), (check, Error(checkBody)));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), (grant, Error(grantBody)));
    }

    [Fact]
    public async Task A_grant_by_a_client_no_longer_registered_is_answered_invalid_client()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => { Codes(m); Decided(m); });
        using var api = Client(app);
        // Redeemed once, so the provider has the client's registration at hand as it was.
        var (warm, warmVerification) = await FirstVerifiedAsync(api, Address());
        Assert.Equal(HttpStatusCode.OK, (await FirstGrantAsync(api, warmVerification, warm)).Status);
        var (session, verification) = await FirstVerifiedAsync(api, Address());

        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await using var removed = source.CreateCommand("""
                delete from identity."OpenIddictTokens" where "ApplicationId" in (select "Id" from identity."OpenIddictApplications" where "ClientId" = 'first');
                delete from identity."OpenIddictAuthorizations" where "ApplicationId" in (select "Id" from identity."OpenIddictApplications" where "ClientId" = 'first');
                delete from identity."OpenIddictApplications" where "ClientId" = 'first';
                """);
            await removed.ExecuteNonQueryAsync(Ct);
        }
        var (_, refusal) = await FirstGrantAsync(api, verification, session);

        Assert.Equal("invalid_client", Error(refusal));
    }

    [Fact]
    public void A_native_apps_evidence_signs_this_digest_of_each_step()
    {
        // Computed apart from the provider, from the contract FirstPartyAttempt.Request states: a change to either is a change to what apps sign.
        Assert.Equal("tNRDYgwhKaF_5U8oZVwpyfNj9sO-cmrSHB6bQLxmoDc",
            FirstPartyClients.Request("https://id.example/", FirstPartyStep.Send, "notes-app", "person@example.test"));
        Assert.Equal("I2LGZZ-XNpjjSlaClGzF_2xRuB7x9azi1Zssivln95w",
            FirstPartyClients.Request("https://id.example/", FirstPartyStep.SignIn, "notes-app", "c2Vzc2lvbg", "dmVyaWZpY2F0aW9u", "openid offline_access"));
        // The scope as the request sends it: the same scopes in another order are another request.
        Assert.Equal("lgx_fnKp3JZIzo1giwE4APx2gen2QNzsCMW8-1mFf6w",
            FirstPartyClients.Request("https://id.example/", FirstPartyStep.SignIn, "notes-app", "c2Vzc2lvbg", "dmVyaWZpY2F0aW9u", "offline_access openid"));
    }
}
