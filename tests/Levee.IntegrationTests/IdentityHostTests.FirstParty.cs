using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Levee.IntegrationTests;

/// <summary>
/// A first-party client's sign-in with no browser at the provider: a code sent to the address its own page collected, checked for a
/// verification of the address that makes no account and signs no one in, and that verification redeemed, once, for the person's
/// sign-in. Only a client the Tool registered first-party reaches any step; a public one only as its app's attested instance.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static async Task<(HttpStatusCode Status, JsonElement Body)> ChallengeAsync(HttpClient http, params (string Key, string Value)[] fields)
    {
        using var response = await http.PostAsync("connect/challenge", new FormUrlEncodedContent(fields.Select(f => KeyValuePair.Create(f.Key, f.Value))), Ct);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Ct));
    }

    private static Task<(HttpStatusCode Status, JsonElement Body)> FirstSendAsync(HttpClient http, string address, string client = "first", string? secret = null) =>
        ChallengeAsync(http, ("client_id", client), ("client_secret", secret ?? client + "-secret"), ("login_hint", address), ("levee_address", "203.0.113.40"));

    private static Task<(HttpStatusCode Status, JsonElement Body)> FirstVerifyAsync(HttpClient http, string session, string code, string client = "first") =>
        ChallengeAsync(http, ("client_id", client), ("client_secret", client + "-secret"), ("auth_session", session), ("code", code));

    private static async Task<(HttpStatusCode Status, JsonElement Body)> FirstGrantAsync(HttpClient http, string verification, string session, string client = "first",
        params (string Key, string Value)[] more)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "urn:levee:params:oauth:grant-type:verification", ["client_id"] = client, ["client_secret"] = client + "-secret",
            ["scope"] = "openid offline_access", ["levee_verification_token"] = verification, ["levee_session_token"] = session,
        };
        foreach (var (key, value) in more)
        {
            form[key] = value;
        }
        if (client == "first-app")
        {
            form.Remove("client_secret");
        }
        using var response = await http.PostAsync("connect/token", new FormUrlEncodedContent(form), Ct);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Ct));
    }

    /// <summary>A code sent and checked for <paramref name="address"/>: the challenge's session and the verification.</summary>
    private static async Task<(string Session, string Verification)> FirstVerifiedAsync(HttpClient http, string address)
    {
        var (sent, challenge) = await FirstSendAsync(http, address);
        Assert.Equal(HttpStatusCode.OK, sent);
        var session = challenge.GetProperty("auth_session").GetString()!;
        var (verified, proof) = await FirstVerifyAsync(http, session, Outbox.Last(address));
        Assert.Equal(HttpStatusCode.OK, verified);
        return (session, proof.GetProperty("verification").GetString()!);
    }

    private static string Field(JsonElement body, string name) => body.TryGetProperty(name, out var value) ? value.ToString() : "";

    private static async Task<IdentityUser?> FirstPartyHolderAsync(WebApplication app, string email)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByEmailAsync(email);
    }

    [Fact]
    public async Task A_first_party_web_sends_verifies_and_redeems_once_its_verification_made_no_account_and_its_sign_in_is_the_persons()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => { Codes(m); Decided(m); });
        using var api = Client(app);
        var address = Address();

        var (sent, challenge) = await FirstSendAsync(api, address.ToUpperInvariant());
        var session = challenge.GetProperty("auth_session").GetString()!;
        var (wrong, wrongBody) = await FirstVerifyAsync(api, session, "000000" == Outbox.Last(address) ? "111111" : "000000");
        var (verified, proof) = await FirstVerifyAsync(api, session, Outbox.Last(address));
        var verification = proof.GetProperty("verification").GetString()!;
        // Verifying proved the address and nothing more: no account holds it.
        var before = await FirstPartyHolderAsync(app, address);
        var (again, againBody) = await FirstVerifyAsync(api, session, Outbox.Last(address));

        var (granted, tokens) = await FirstGrantAsync(api, verification, session);
        var (replayed, replayedBody) = await FirstGrantAsync(api, verification, session);
        var holder = await FirstPartyHolderAsync(app, address);
        var who = (await SendAsync(api, "identity.whoami", new { }, Access(tokens))).Body;
        var refreshed = await RefreshedAsync(api, tokens, "first");

        Assert.Equal((HttpStatusCode.OK, address, "email", 5), (sent, Field(challenge, "levee_address"), Field(challenge, "levee_channel"),
            challenge.GetProperty("levee_codes_per_hour").GetInt32()));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_code"), (wrong, Error(wrongBody)));
        Assert.Equal((HttpStatusCode.OK, address), (verified, Field(proof, "levee_address")));
        Assert.Null(before);
        Assert.Equal((HttpStatusCode.BadRequest, "expired_code"), (again, Error(againBody)));
        Assert.Equal(HttpStatusCode.OK, granted);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), (replayed, Error(replayedBody)));
        Assert.NotNull(holder);
        Assert.True(holder.EmailConfirmed);
        Assert.Equal(holder.Id, who.GetProperty("subject").GetString());
        Assert.Equal(("person", "first"), (Field(IdClaims(tokens), "levee_caller"), Field(IdClaims(tokens), "levee_first_party")));
        // Every refresh is still the first-party sign-in it was, asked of the app again as one.
        Assert.Equal("first", Field(IdClaims(refreshed), "levee_first_party"));
        Assert.Equal(Sid(tokens), Sid(refreshed));
        Assert.All(Staffing.Asked[holder.Id], d => Assert.True(d.FirstParty && d.Method == "otp" && d.Client == "first"));
        Assert.Equal(2, Staffing.Asked[holder.Id].Count);
    }

    [Fact]
    public async Task A_first_party_sign_in_finds_the_account_holding_the_address_and_is_held_to_the_apps_decision()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => { Codes(m); Decided(m); });
        using var api = Client(app);
        var address = Address();
        var earlier = Access(await CodeSignInAsync(Client(app), address));
        var subject = (await SendAsync(api, "identity.whoami", new { }, earlier)).Body.GetProperty("subject").GetString()!;

        var (session, verification) = await FirstVerifiedAsync(api, address);
        var (_, tokens) = await FirstGrantAsync(api, verification, session);
        Staffing.RefusedClients["first"] = true;
        try
        {
            var (refusedSession, refusedVerification) = await FirstVerifiedAsync(api, address);
            var (refused, refusal) = await FirstGrantAsync(api, refusedVerification, refusedSession);
            Assert.Equal((HttpStatusCode.BadRequest, "access_denied"), (refused, Error(refusal)));
        }
        finally
        {
            Staffing.RefusedClients.TryRemove("first", out _);
        }

        Assert.Equal(subject, (await SendAsync(api, "identity.whoami", new { }, Access(tokens))).Body.GetProperty("subject").GetString());
    }

    [Fact]
    public async Task Only_a_client_registered_first_party_reaches_a_step_and_a_verification_is_its_own_challenges_alone()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        using var api = Client(app);
        var address = Address();

        var (other, otherBody) = await FirstSendAsync(api, address, client: "web");
        var (badSecret, badSecretBody) = await FirstSendAsync(api, address, secret: "guess");
        var (thirdParty, _) = await FirstSendAsync(api, address, client: "acme-live");
        var (unknown, unknownBody) = await FirstSendAsync(api, "not an address");
        var (session, verification) = await FirstVerifiedAsync(api, address);
        var (otherSession, _) = await FirstVerifiedAsync(api, Address());
        var (byOther, _) = await FirstGrantAsync(api, verification, session, client: "web");
        // A second first-party client passes the client's own checks: what refuses it is whose challenge it is.
        var siblings = Address();
        var (_, siblingsChallenge) = await FirstSendAsync(api, siblings);
        var siblingsSession = siblingsChallenge.GetProperty("auth_session").GetString()!;
        var (checkedBySibling, checkedBySiblingBody) = await FirstVerifyAsync(api, siblingsSession, Outbox.Last(siblings), client: "first-two");
        var (checkedByOwner, _) = await FirstVerifyAsync(api, siblingsSession, Outbox.Last(siblings));
        var (bySibling, bySiblingBody) = await FirstGrantAsync(api, verification, session, client: "first-two");
        var (bySession, bySessionBody) = await FirstGrantAsync(api, verification, otherSession);
        var (forged, forgedBody) = await FirstGrantAsync(api, verification[..^4] + "AAAA", session);
        var (redeemed, _) = await FirstGrantAsync(api, verification, session);

        Assert.Equal((HttpStatusCode.BadRequest, "unauthorized_client"), (other, Error(otherBody)));
        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), (badSecret, Error(badSecretBody)));
        Assert.Equal(HttpStatusCode.BadRequest, thirdParty);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), (unknown, Error(unknownBody)));
        Assert.NotEqual(HttpStatusCode.OK, byOther);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_session"), (checkedBySibling, Error(checkedBySiblingBody)));
        Assert.Equal(HttpStatusCode.OK, checkedByOwner);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), (bySibling, Error(bySiblingBody)));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), (bySession, Error(bySessionBody)));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), (forged, Error(forgedBody)));
        Assert.Equal(HttpStatusCode.OK, redeemed);
    }

    [Fact]
    public async Task A_challenge_answers_alike_whether_its_code_went_and_counts_its_own_tries()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await HostAsync(db, Codes, services: s => s.AddSingleton<TimeProvider>(clock));
        using var api = Client(app);
        var address = Address();
        // A vendor taking its time over each code it sends: the five sent answer as the one the cap held back.
        var began = clock.GetUtcNow();
        Outbox.Sending[address] = () => clock.Advance(TimeSpan.FromSeconds(30));
        var sessions = new List<string>();
        var expiresIn = new List<long>();
        try
        {
            for (var i = 0; i < 6; i++)
            {
                var (status, body) = await FirstSendAsync(api, address);
                Assert.Equal(HttpStatusCode.OK, status);
                sessions.Add(body.GetProperty("auth_session").GetString()!);
                expiresIn.Add(body.GetProperty("expires_in").GetInt64());
            }
        }
        finally
        {
            Outbox.Sending.TryRemove(address, out _);
        }
        Assert.Equal(TimeSpan.FromSeconds(150), clock.GetUtcNow() - began);
        Assert.All(expiresIn, e => Assert.Equal((long)SignInCodeStore.Lifetime.TotalSeconds, e));
        // The sixth's code the address's hourly cap held back: it answers as the fifth's, which a newer send never superseded.
        var codes = Outbox.Codes[address].Count;
        var capped = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            capped.Add(Error((await FirstVerifyAsync(api, sessions[5], "123456")).Body));
        }
        var live = await FirstVerifyAsync(api, sessions[4], Outbox.Last(address));

        Assert.Equal(5, codes);
        Assert.Equal(["invalid_code", "invalid_code", "invalid_code", "invalid_code", "invalid_code", "too_many_attempts"], capped);
        Assert.Equal(HttpStatusCode.OK, live.Status);
    }

    [Fact]
    public async Task A_first_party_web_merges_its_guest_into_the_person_its_verification_signed_in()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var api = Client(app);
        var (status, guestTokens) = await WebGuestAsync(api, client: "first");
        Assert.Equal(HttpStatusCode.OK, status);
        var guestToken = Access(guestTokens);
        var guest = (await SendAsync(api, "identity.whoami", new { }, guestToken)).Body.GetProperty("subject").GetString()!;
        var since = Now();

        var (session, verification) = await FirstVerifiedAsync(api, Address());
        var (_, tokens) = await FirstGrantAsync(api, verification, session);
        var person = Access(tokens);
        var member = (await SendAsync(api, "identity.whoami", new { }, person)).Body.GetProperty("subject").GetString()!;
        var merged = await MergeAsync(api, person, guestToken, guest, NewTransfer(), since, client: "first");
        // A refreshed token is no fresh sign-in: it moves no guest.
        var (_, other) = await WebGuestAsync(api, client: "first");
        var otherGuest = (await SendAsync(api, "identity.whoami", new { }, Access(other))).Body.GetProperty("subject").GetString()!;
        var stale = await MergeAsync(api, Access(await RefreshedAsync(api, tokens, "first")), Access(other), otherGuest, NewTransfer(), since, client: "first");

        Assert.Equal((HttpStatusCode.OK, "True"), merged);
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{member}"]);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), stale);
    }

    [Fact]
    public async Task A_first_party_session_ends_server_to_server_as_a_sign_out_the_app_is_told_of()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.SignsOut(ended => new ForgetSession(ended.Subject, ended.Session))));
        using var api = Client(app);
        var (session, verification) = await FirstVerifiedAsync(api, Address());
        var (_, tokens) = await FirstGrantAsync(api, verification, session);
        var subject = (await SendAsync(api, "identity.whoami", new { }, Access(tokens))).Body.GetProperty("subject").GetString()!;

        // Another web can't end it; its own does.
        using var byOther = await api.PostAsync("connect/guest/end", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = "funnel", ["client_secret"] = "funnel-secret", ["id_token"] = tokens.GetProperty("id_token").GetString()!,
        }), Ct);
        using var ended = await api.PostAsync("connect/guest/end", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = "first", ["client_secret"] = "first-secret", ["id_token"] = tokens.GetProperty("id_token").GetString()!,
        }), Ct);

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.OK), (byOther.StatusCode, ended.StatusCode));
        Assert.Single(SignedOut.Told, t => t == (subject, Sid(tokens)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(api, "identity.whoami", new { }, Access(tokens))).Status);
        Assert.Equal("invalid_grant", Error(await RefreshedAsync(api, tokens, "first")));
    }

    [Fact]
    public async Task A_first_party_session_ends_only_by_its_identity_token_never_another_token_signed_for_the_web()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.SignsOut(ended => new ForgetSession(ended.Subject, ended.Session))));
        using var api = Client(app);
        var (session, verification) = await FirstVerifiedAsync(api, Address());
        var (_, tokens) = await FirstGrantAsync(api, verification, session);
        var identity = new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(tokens.GetProperty("id_token").GetString()!);
        var server = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<OpenIddict.Server.OpenIddictServerOptions>>().CurrentValue;
        // What the identity token says, signed by the provider for the same web, typed as another kind of token.
        var retyped = new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler().CreateToken(new Microsoft.IdentityModel.Tokens.SecurityTokenDescriptor
        {
            Issuer = identity.Issuer,
            Audience = "first",
            TokenType = "at+jwt",
            SigningCredentials = server.SigningCredentials[0],
            Subject = new System.Security.Claims.ClaimsIdentity(identity.Claims.Where(c => c.Type is not ("aud" or "iss" or "exp" or "nbf" or "iat"))),
        });
        async Task<HttpResponseMessage> EndAsync(string token) => await api.PostAsync("connect/guest/end", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = "first", ["client_secret"] = "first-secret", ["id_token"] = token,
        }), Ct);

        using var byRetyped = await EndAsync(retyped);
        var stillSignedIn = (await SendAsync(api, "identity.whoami", new { }, Access(tokens))).Status;
        using var ended = await EndAsync(identity.EncodedToken);

        Assert.Equal("JWT", identity.Typ);
        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.OK, HttpStatusCode.OK), (byRetyped.StatusCode, stillSignedIn, ended.StatusCode));
    }

    [Fact]
    public async Task A_first_party_sign_out_through_its_webs_session_store_is_written_once()
    {
        var db = await DatabaseAsync();
        // Each write of a sign-out, counted.
        await PostgresFixture.ExecuteOnAsync(db.Owner, """
            create table public.ended_writes (at timestamptz not null default clock_timestamp());
            create function public.ended_written() returns trigger language plpgsql security definer set search_path = pg_catalog, public
              as $$ begin insert into public.ended_writes default values; return null; end $$;
            create trigger ended_written after insert or update of signed_out_at on identity.levee_ended_sessions
              for each row when (new.signed_out_at is not null) execute function public.ended_written();
            """);
        await using var app = await HostAsync(db, m => Codes(m.SignsOut(ended => new ForgetSession(ended.Subject, ended.Session))));
        using var api = Client(app);
        var (session, verification) = await FirstVerifiedAsync(api, Address());
        var (_, tokens) = await FirstGrantAsync(api, verification, session);
        var subject = (await SendAsync(api, "identity.whoami", new { }, Access(tokens))).Body.GetProperty("subject").GetString()!;
        var key = Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(session)));
        var expires = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);

        var written = await StoreAsync(api, "connect/web/session/write", "first", "first-secret", ("key", key), ("expected", ""), ("version", "version-out-xxxxxxx"),
            ("state", Convert.ToBase64String("signed out"u8)), ("expires", expires), ("ends", tokens.GetProperty("id_token").GetString()!), ("signed_out", "1"));
        await using var owner = Npgsql.NpgsqlDataSource.Create(db.Owner);
        await using var count = owner.CreateCommand("select count(*) from public.ended_writes");

        Assert.True(written.Body.GetProperty("written").GetBoolean());
        Assert.Single(SignedOut.Told, t => t == (subject, Sid(tokens)));
        Assert.Equal(1L, await count.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task A_visitor_is_counted_by_one_address_on_the_providers_pages_and_at_first_party_sends()
    {
        var db = await DatabaseAsync();
        // A dual-stack listener writes an IPv4 visitor as IPv4 mapped into IPv6.
        await using var app = await HostAsync(db, m => { Codes(m); m.CodesPerClientPerHour = 1; }, front: a => a.Use((http, next) =>
        {
            http.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:203.0.113.60");
            return next(http);
        }));
        var (onPage, atSend) = (Address(), Address());

        using var sent = await SendCodeAsync(Client(app), onPage);
        var (started, _) = await ChallengeAsync(Client(app), ("client_id", "first"), ("client_secret", "first-secret"), ("login_hint", atSend),
            ("levee_address", "203.0.113.60"));

        // The page's code is the visitor's hour's one: the send's challenge starts, its code held back.
        Assert.Single(Outbox.Codes[onPage]);
        Assert.Equal((HttpStatusCode.OK, ""), (started, Outbox.Last(atSend)));
    }

    [Fact]
    public async Task A_first_party_native_app_signs_in_only_as_the_attested_instance_its_code_was_sent_to()
    {
        var db = await DatabaseAsync();
        await using var unattested = await HostAsync(db, Codes);
        var (refused, refusedBody) = await ChallengeAsync(Client(unattested), ("client_id", "first-app"), ("login_hint", Address()), ("levee_attestation", "a|x"));
        await unattested.StopAsync(Ct);

        await using var app = await HostAsync(db, Codes, services: s => s.AddSingleton<IFirstPartyAttestation, RequestAttestation>());
        using var api = Client(app);
        var address = Address();
        var issuer = "https://localhost/";
        string Evidence(string instance, FirstPartyStep step, params string[] inputs) =>
            instance + "|" + FirstPartyClients.Request(issuer, step, "first-app", inputs);
        var (stale, _) = await ChallengeAsync(api, ("client_id", "first-app"), ("login_hint", address),
            ("levee_attestation", Evidence("phone-a", FirstPartyStep.Send, "someone-else@example.test")));
        var (sent, challenge) = await ChallengeAsync(api, ("client_id", "first-app"), ("login_hint", address),
            ("levee_attestation", Evidence("phone-a", FirstPartyStep.Send, address)));
        var session = challenge.GetProperty("auth_session").GetString()!;
        var code = Outbox.Last(address);
        // Another genuine installation of the same app holds no challenge of the first's.
        var (elsewhere, elsewhereBody) = await ChallengeAsync(api, ("client_id", "first-app"), ("auth_session", session), ("code", code),
            ("levee_attestation", Evidence("phone-b", FirstPartyStep.Verify, FirstPartyClients.Digest(session), code)));
        var (verified, proof) = await ChallengeAsync(api, ("client_id", "first-app"), ("auth_session", session), ("code", code),
            ("levee_attestation", Evidence("phone-a", FirstPartyStep.Verify, FirstPartyClients.Digest(session), code)));
        var verification = proof.GetProperty("verification").GetString()!;
        // Evidence of the grant signs the scope as the request sends it: the same verification asking for more is another request.
        var (widened, widenedBody) = await FirstGrantAsync(api, verification, session, "first-app", ("scope", "offline_access openid"),
            ("levee_attestation_token", Evidence("phone-a", FirstPartyStep.SignIn, FirstPartyClients.Digest(session), FirstPartyClients.Digest(verification), "openid")));
        var (granted, tokens) = await FirstGrantAsync(api, verification, session, "first-app", ("scope", "offline_access openid"),
            ("levee_attestation_token", Evidence("phone-a", FirstPartyStep.SignIn, FirstPartyClients.Digest(session), FirstPartyClients.Digest(verification),
                "offline_access openid")));

        Assert.Equal((HttpStatusCode.BadRequest, "unauthorized_client"), (refused, Error(refusedBody)));
        Assert.Equal(HttpStatusCode.BadRequest, stale);
        Assert.Equal(HttpStatusCode.OK, sent);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_session"), (elsewhere, Error(elsewhereBody)));
        Assert.Equal(HttpStatusCode.OK, verified);
        Assert.Equal((HttpStatusCode.BadRequest, "unauthorized_client"), (widened, Error(widenedBody)));
        Assert.Equal(HttpStatusCode.OK, granted);
        Assert.Equal("first-app", Field(IdClaims(tokens), "levee_first_party"));
    }

    [Fact]
    public async Task A_code_pages_code_out_of_tries_signs_no_one_in_even_right()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        using var browser = Client(app);
        var address = Address();
        using var page = await browser.GetAsync("Identity/Account/Login", Ct);
        using var sent = await SendCodeAsync(browser, address);
        var code = Outbox.Last(address);
        for (var i = 0; i < 5; i++)
        {
            using var wrong = await VerifyAsync(browser, address, code == "000000" ? "111111" : "000000");
        }
        using var right = await VerifyAsync(browser, address, code);

        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
        Assert.Null(await FirstPartyHolderAsync(app, address));
    }
}

/// <summary>An attestation whose evidence is <c>{instance}|{the request's digest}</c>: refused for any other request.</summary>
internal sealed class RequestAttestation : IFirstPartyAttestation
{
    public Task<FirstPartyAttestation> AttestAsync(FirstPartyAttempt attempt, CancellationToken ct) =>
        Task.FromResult(attempt.Evidence.Split('|') is [var instance, var signed] && signed == attempt.Request
            ? FirstPartyAttestation.Attested(instance)
            : FirstPartyAttestation.Refused);
}
