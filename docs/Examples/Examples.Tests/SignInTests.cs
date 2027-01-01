using System.Globalization;
using System.Net;
using System.Text.Json;
using Examples.Adapters;
using Examples.Composition;
using Examples.Contracts;
using Levee;
using Levee.EntityFrameworkCore;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Examples.Tests;

/// <summary>
/// What sign-in sends as the system: a code's email, a guest's work kept for the member it became, an organization's member
/// provisioned at their first sign-in, and who signs into which web.
/// </summary>
[Collection(PipelineFixture.Shared)]
public sealed class SignInTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SystemPrincipal SignIn = new(IdentitySender.Subject);

    private static readonly string Acme = SchemeName.Of("acme", Guid.Parse("0193a5c2-7b1e-7cc0-9d2e-4f1a2b3c4d5e"));

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    /// <summary>What the app's role sees in <paramref name="tenant"/>'s scope, held to its row-level security.</summary>
    private async Task<object?> AsAppAsync(string tenant, string sql)
    {
        await using var app = new NpgsqlConnection(pipeline.App);
        await app.OpenAsync(Ct);
        await using var transaction = await app.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("select set_config('levee.scope', $1, true)", app, transaction) { Parameters = { new() { Value = tenant } } })
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, app, transaction);
        return await command.ExecuteScalarAsync(Ct);
    }

    [Fact]
    public async Task A_code_is_emailed_and_its_send_is_refused_to_anyone_else()
    {
        pipeline.Mail.Answers(HttpStatusCode.Accepted);
        var expires = DateTimeOffset.UtcNow.AddMinutes(10);
        var key = $"sign-in:ada@example.test:{expires.ToUnixTimeMilliseconds()}";

        var sent = await Dispatcher.SendAsync(new SendSignInEmail("ada@example.test", "123456", expires, key), SignIn, Ct);
        var byPerson = await Dispatcher.SendAsync(new SendSignInEmail("ada@example.test", "123456", expires, key), new Person($"ada-{Guid.NewGuid():N}"), Ct);

        Assert.True(sent.IsSuccess, sent.Error?.Message);
        // To the address the code was asked for, not the platform's account alone.
        var mail = Assert.Single(pipeline.Mail.Sent, s => s.SendId == key);
        Assert.Equal("ada@example.test", JsonDocument.Parse(mail.Body).RootElement.GetProperty("to").GetString());
        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (byPerson.Error!.Kind, byPerson.Error.Code));
    }

    [Fact]
    public async Task A_sign_in_code_is_texted_by_sign_in_alone_to_the_number_it_was_asked_for()
    {
        pipeline.Texts.Answers(HttpStatusCode.Accepted);
        var expires = DateTimeOffset.UtcNow.AddMinutes(10);
        var key = $"sign-in:+15550100123:{expires.ToUnixTimeMilliseconds()}";

        var sent = await Dispatcher.SendAsync(new SendSignInText("+15550100123", "123456", expires, key), SignIn, Ct);
        var byPerson = await Dispatcher.SendAsync(new SendSignInText("+15550100123", "123456", expires, key), new Person($"ada-{Guid.NewGuid():N}"), Ct);

        Assert.True(sent.IsSuccess, sent.Error?.Message);
        var text = Assert.Single(pipeline.Texts.Sent, s => s.SendId == key);
        Assert.Equal("+15550100123", JsonDocument.Parse(text.Body).RootElement.GetProperty("to").GetString());
        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (byPerson.Error!.Kind, byPerson.Error.Code));
    }

    [Fact]
    public async Task A_code_its_vendor_makes_is_judged_by_the_vendors_word_alone()
    {
        var id = Guid.NewGuid();
        pipeline.Verify.AnswersJson(HttpStatusCode.Created, """{"id":"VE1"}""");
        var sent = await Dispatcher.SendAsync(new SendSignInVerification(id, "+15550100177"), SignIn, Ct);
        pipeline.Verify.AnswersJson(HttpStatusCode.OK, """{"status":"approved"}""");
        var right = await Dispatcher.SendAsync(new CheckSignInVerification(Guid.NewGuid(), "VE1", "482913"), SignIn, Ct);
        pipeline.Verify.AnswersJson(HttpStatusCode.OK, """{"status":"pending"}""");
        var wrong = await Dispatcher.SendAsync(new CheckSignInVerification(Guid.NewGuid(), "VE1", "000000"), SignIn, Ct);
        pipeline.Verify.Answers(HttpStatusCode.NotFound);
        var expired = await Dispatcher.SendAsync(new CheckSignInVerification(Guid.NewGuid(), "VE1", "482913"), SignIn, Ct);
        pipeline.Verify.AnswersJson(HttpStatusCode.OK, """{"status":"canceled"}""");
        var unknown = await Dispatcher.SendAsync(new CheckSignInVerification(Guid.NewGuid(), "VE1", "482913"), SignIn, Ct);

        Assert.Equal("VE1", sent.Value);
        Assert.Single(pipeline.Verify.Sent, s => s.SendId == id.ToString());
        Assert.Equal((SignInCodeVerdict.Right, SignInCodeVerdict.Wrong, SignInCodeVerdict.Expired), (right.Value, wrong.Value, expired.Value));
        Outcomes.Failed(unknown, ErrorKind.Conflict, LeveeErrors.ProviderUnexpectedResponse);
    }

    [Fact]
    public async Task A_tenants_owner_configures_its_provider_which_sign_in_alone_reads_in_that_tenant_by_its_schemes_name()
    {
        var (ada, eve) = (new Person($"ada-{Guid.NewGuid():N}"), new Person($"eve-{Guid.NewGuid():N}"));
        var (acme, globex, provider) = ($"acme-{Guid.NewGuid():N}", $"globex-{Guid.NewGuid():N}", Guid.NewGuid());
        await Dispatcher.SendAsync(new FoundTenant(acme, "Core"), ada, Ct);
        await Dispatcher.SendAsync(new FoundTenant(globex, "Core"), eve, Ct);
        var secret = $"secret-{Guid.NewGuid():N}";

        var configured = await Dispatcher.SendAsync(new ConfigureSignOn(acme, provider, "https://login.acme.example/", "levee-app", secret), ada, Ct);
        var intoAnother = await Dispatcher.SendAsync(new ConfigureSignOn(globex, provider, "https://login.acme.example/", "levee-app"), ada, Ct);
        var before = (byte[]?)await AsAppAsync(acme, $"select \"Client\" from sign_on_providers where \"Id\" = '{provider}'");
        // Another tenant's owner, naming acme's row in their own tenant: it isn't there to rotate, and its id is taken.
        var rotatedByAnother = await Dispatcher.SendAsync(new ConfigureSignOn(globex, provider, "https://login.acme.example/", "levee-app", "eves"), eve, Ct);
        var underItsOwn = await Dispatcher.SendAsync(new ConfigureSignOn(globex, Guid.NewGuid(), "https://login.acme.example/", "levee-app", "eves"), eve, Ct);
        var reissued = await Dispatcher.SendAsync(new ConfigureSignOn(acme, provider, "https://login.elsewhere.example/", "levee-app"), ada, Ct);
        var unreachable = await Dispatcher.SendAsync(new ConfigureSignOn(acme, Guid.NewGuid(), "http://login.acme.example/", "levee-app"), ada, Ct);
        var found = await Dispatcher.SendAsync(new ReadSignOnProvider(SchemeName.Of(acme, provider)), SignIn, Ct);
        // Another tenant's name for this row's id: read in that tenant's scope, where the row isn't.
        var forged = await Dispatcher.SendAsync(new ReadSignOnProvider(SchemeName.Of(globex, provider)), SignIn, Ct);
        var bare = await Dispatcher.SendAsync(new ReadSignOnProvider(provider.ToString("D")), SignIn, Ct);
        var byPerson = await Dispatcher.SendAsync(new ReadSignOnProvider(SchemeName.Of(acme, provider)), ada, Ct);
        var stored = (byte[]?)await AsAppAsync(acme, $"select \"Client\" from sign_on_providers where \"Id\" = '{provider}'");

        Assert.Equal(new SignOnConfigured(SchemeName.Of(acme, provider)), configured.Value);
        Assert.Equal((ErrorKind.Forbidden, "scope.member"), (intoAnother.Error!.Kind, intoAnother.Error.Code));
        Outcomes.Failed(rotatedByAnother, ErrorKind.Conflict, "sign_on.provider_taken");
        Assert.True(underItsOwn.IsSuccess, underItsOwn.Error?.Message);
        Outcomes.Failed(reissued, ErrorKind.Conflict, "sign_on.issuer_changed");
        Outcomes.Failed(unreachable, ErrorKind.Validation, "sign_on.issuer_invalid");
        Assert.Equal(before, stored);
        Assert.Equal(new SignOnProvider(SchemeName.Of(acme, provider), acme, "https://login.acme.example/", "levee-app", Confidential: true), found.Value);
        Assert.True(forged.IsSuccess, forged.Error?.Message);
        Assert.Null(forged.Value);
        Assert.Equal((ErrorKind.Validation, LeveeErrors.ScopeMissing), (bare.Error!.Kind, bare.Error.Code));
        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (byPerson.Error!.Kind, byPerson.Error.Code));
        Assert.NotNull(stored);
        Assert.DoesNotContain(secret, System.Text.Encoding.UTF8.GetString(stored), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_provider_configured_with_what_sign_in_cant_use_is_refused_and_its_row_left_as_it_was()
    {
        var ada = new Person($"ada-{Guid.NewGuid():N}");
        var (tenant, provider, another) = ($"acme-{Guid.NewGuid():N}", Guid.NewGuid(), Guid.NewGuid());
        await Dispatcher.SendAsync(new FoundTenant(tenant, "Core"), ada, Ct);
        var configured = await Dispatcher.SendAsync(new ConfigureSignOn(tenant, provider, "https://login.acme.example/", "levee-app", "secret"), ada, Ct);
        async Task<(object? ClientId, object? Client)> RowAsync() =>
            (await AsAppAsync(tenant, $"select \"ClientId\" from sign_on_providers where \"Id\" = '{provider}'"),
                await AsAppAsync(tenant, $"select \"Client\" from sign_on_providers where \"Id\" = '{provider}'"));
        var before = await RowAsync();

        var credentialed = await Dispatcher.SendAsync(new ConfigureSignOn(tenant, another, "https://ada:pw@login.acme.example/", "levee-app"), ada, Ct);
        var unnamed = await Dispatcher.SendAsync(new ConfigureSignOn(tenant, provider, "https://login.acme.example/", " "), ada, Ct);
        var blank = await Dispatcher.SendAsync(new ConfigureSignOn(tenant, provider, "https://login.acme.example/", "levee-app", " "), ada, Ct);
        var after = await RowAsync();
        var kept = await AsAppAsync(tenant, $"select count(*) from sign_on_providers where \"Id\" = '{another}'");
        // No secret entered: the one sealed before is kept.
        var renamed = await Dispatcher.SendAsync(new ConfigureSignOn(tenant, provider, "https://login.acme.example/", "levee-app-2"), ada, Ct);
        var keptSecret = await RowAsync();

        Assert.True(configured.IsSuccess, configured.Error?.Message);
        Outcomes.Failed(credentialed, ErrorKind.Validation, "sign_on.issuer_invalid");
        Outcomes.Failed(unnamed, ErrorKind.Validation, "sign_on.client_invalid");
        Outcomes.Failed(blank, ErrorKind.Validation, "sign_on.client_invalid");
        Assert.Equal(("levee-app", "levee-app"), (before.ClientId, after.ClientId));
        Assert.Equal((byte[]?)before.Client, (byte[]?)after.Client);
        Assert.Equal(0L, kept);
        Assert.True(renamed.IsSuccess, renamed.Error?.Message);
        Assert.Equal("levee-app-2", keptSecret.ClientId);
        Assert.Equal((byte[]?)before.Client, (byte[]?)keptSecret.Client);
    }

    [Fact]
    public async Task A_tenant_whose_key_no_schemes_name_carries_is_refused_and_keeps_no_provider()
    {
        var ada = new Person($"ada-{Guid.NewGuid():N}");
        var (tenant, provider) = ($"Acme-{Guid.NewGuid():N}", Guid.NewGuid());
        var founded = await Dispatcher.SendAsync(new FoundTenant(tenant, "Core"), ada, Ct);

        var configured = await Dispatcher.SendAsync(new ConfigureSignOn(tenant, provider, "https://login.acme.example/", "levee-app", "secret"), ada, Ct);
        var rows = await AsAppAsync(tenant, $"select count(*) from sign_on_providers where \"Id\" = '{provider}'");

        Assert.True(founded.IsSuccess, founded.Error?.Message);
        Outcomes.Failed(configured, ErrorKind.Validation, "sign_on.tenant_unnamed");
        Assert.Equal(0L, rows);
    }

    [Theory]
    [InlineData("sign_on_providers")]
    [InlineData("sign_on_domains")]
    public async Task The_migration_isolated_the_sign_on_tables_by_their_tenant_and_held_their_aggregates(string table)
    {
        var policy = await AsAppAsync("acme", $"select string_agg(polname, ',') from pg_policy where polrelid = '{table}'::regclass");
        var held = await AsAppAsync("acme", $"select count(*) from pg_trigger where tgrelid = '{table}'::regclass and tgname = 'levee_aggregate_root'");

        Assert.Equal("levee_scope", policy);
        Assert.Equal(1L, held);
    }

    /// <summary>acme's owner configured its provider and verified acme.example for it; idempotent, so any test may ask first.</summary>
    private async Task AcmeVerifiedAsync()
    {
        var ada = new Person($"ada-{Guid.NewGuid():N}");
        await using (var owner = new NpgsqlConnection(pipeline.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var transaction = await owner.BeginTransactionAsync(Ct);
            await LeveeOwner.GrantMembershipAsync(transaction, "acme", ada.Subject, ["owner"], Ct);
            await transaction.CommitAsync(Ct);
        }
        var provider = SchemeName.ProviderOf(Acme)!.Value;
        var configured = await Dispatcher.SendAsync(new ConfigureSignOn("acme", provider, "https://login.acme.example/", "levee-app", "acme-secret"), ada, Ct);
        var claimed = await Dispatcher.SendAsync(new ClaimSignOnDomain("acme", provider, "acme.example"), ada, Ct);
        ExampleDns.Published[("acme.example", claimed.Value.Proof)] = true;
        var verified = await Dispatcher.SendAsync(new VerifySignOnDomain("acme", "acme.example"), ada, Ct);
        Assert.True(configured.IsSuccess && claimed.IsSuccess && verified.IsSuccess, (configured.Error ?? claimed.Error ?? verified.Error)?.Message);
    }

    [Fact]
    public async Task A_domain_is_verified_by_one_tenant_and_another_tenants_claim_on_it_is_refused_as_taken()
    {
        var (ada, eve) = (new Person($"ada-{Guid.NewGuid():N}"), new Person($"eve-{Guid.NewGuid():N}"));
        var (acme, globex, acmes, globexes) = ($"acme-{Guid.NewGuid():N}", $"globex-{Guid.NewGuid():N}", Guid.NewGuid(), Guid.NewGuid());
        // One domain, spelled its Unicode way and its ASCII way: one key to the index.
        var label = $"bücher-{Guid.NewGuid():N}"[..20];
        var (unicode, domain) = ($"{label}.example", new IdnMapping().GetAscii($"{label}.example"));
        await Dispatcher.SendAsync(new FoundTenant(acme, "Core"), ada, Ct);
        await Dispatcher.SendAsync(new FoundTenant(globex, "Core"), eve, Ct);
        await Dispatcher.SendAsync(new ConfigureSignOn(acme, acmes, "https://login.acme.example/", "levee-app"), ada, Ct);
        await Dispatcher.SendAsync(new ConfigureSignOn(globex, globexes, "https://login.globex.example/", "levee-app"), eve, Ct);

        // Both claim it, each publishing its own proof: claims are each tenant's own, and only a verified one is held to one
        // per domain.
        var acmeClaim = await Dispatcher.SendAsync(new ClaimSignOnDomain(acme, acmes, unicode.ToUpperInvariant() + "."), ada, Ct);
        var globexClaim = await Dispatcher.SendAsync(new ClaimSignOnDomain(globex, globexes, unicode + "\u3002"), eve, Ct);
        // acme's proof alone: globex's claim isn't proved by another tenant's record.
        ExampleDns.Published[(domain, acmeClaim.Value.Proof)] = true;
        var unproven = await Dispatcher.SendAsync(new VerifySignOnDomain(globex, domain), eve, Ct);
        ExampleDns.Published[(domain, globexClaim.Value.Proof)] = true;
        var verified = await Dispatcher.SendAsync(new VerifySignOnDomain(acme, unicode), ada, Ct);
        var taken = await Dispatcher.SendAsync(new VerifySignOnDomain(globex, domain), eve, Ct);
        var again = await Dispatcher.SendAsync(new VerifySignOnDomain(acme, domain), ada, Ct);
        var routed = await Dispatcher.SendAsync(new RouteSignInAddress($"kim@{unicode}"), SignIn, Ct);
        var routedAscii = await Dispatcher.SendAsync(new RouteSignInAddress($"kim@{domain.ToUpperInvariant()}."), SignIn, Ct);
        var vouched = await Dispatcher.SendAsync(new SignOnVouches(SchemeName.Of(acme, acmes), unicode), SignIn, Ct);
        var notGlobex = await Dispatcher.SendAsync(new SignOnVouches(SchemeName.Of(globex, globexes), domain), SignIn, Ct);
        var globexVerified = await AsAppAsync(globex, $"select \"Verified\" from sign_on_domains where \"Name\" = '{domain}'");
        // acme's second provider, claiming the domain acme claimed for its first: refused, the route left as it was.
        var second = Guid.NewGuid();
        await Dispatcher.SendAsync(new ConfigureSignOn(acme, second, "https://login.acme-2.example/", "levee-app"), ada, Ct);
        var reclaimed = await Dispatcher.SendAsync(new ClaimSignOnDomain(acme, second, domain), ada, Ct);
        var stillRouted = await Dispatcher.SendAsync(new RouteSignInAddress($"kim@{domain}"), SignIn, Ct);
        var unclaimed = await Dispatcher.SendAsync(new VerifySignOnDomain(globex, $"other-{domain}"), eve, Ct);
        var unnamed = await Dispatcher.SendAsync(new ClaimSignOnDomain(acme, acmes, "not a domain"), ada, Ct);
        var unconfigured = await Dispatcher.SendAsync(new ClaimSignOnDomain(globex, acmes, $"other-{domain}"), eve, Ct);

        Assert.Equal((domain, false), (acmeClaim.Value.Domain, acmeClaim.Value.Verified));
        Assert.Equal((domain, false), (globexClaim.Value.Domain, globexClaim.Value.Verified));
        Assert.NotEqual(acmeClaim.Value.Proof, globexClaim.Value.Proof);
        Outcomes.Failed(unproven, ErrorKind.Validation, "sign_on.domain_unproven");
        Assert.True(verified.Value.Verified);
        Outcomes.Failed(taken, ErrorKind.Conflict, "sign_on.domain_taken");
        Assert.True(again.Value.Verified);
        Assert.Equal((SchemeName.Of(acme, acmes), SchemeName.Of(acme, acmes)), (routed.Value, routedAscii.Value));
        Assert.Equal((true, false), (vouched.Value, notGlobex.Value));
        Assert.Equal(false, globexVerified);
        Outcomes.Failed(reclaimed, ErrorKind.Conflict, "sign_on.domain_claimed");
        Assert.Equal(SchemeName.Of(acme, acmes), stillRouted.Value);
        Outcomes.Failed(unclaimed, ErrorKind.NotFound, "sign_on.domain_unclaimed");
        Outcomes.Failed(unnamed, ErrorKind.Validation, "sign_on.domain_invalid");
        Outcomes.Failed(unconfigured, ErrorKind.NotFound, "sign_on.provider_missing");
    }

    [Fact]
    public async Task First_claims_on_a_domain_at_once_in_one_tenant_are_taken_in_turn()
    {
        var ada = new Person($"ada-{Guid.NewGuid():N}");
        var (acme, first, second) = ($"acme-{Guid.NewGuid():N}", Guid.NewGuid(), Guid.NewGuid());
        await Dispatcher.SendAsync(new FoundTenant(acme, "Core"), ada, Ct);
        await Dispatcher.SendAsync(new ConfigureSignOn(acme, first, "https://login.acme.example/", "levee-app"), ada, Ct);
        await Dispatcher.SendAsync(new ConfigureSignOn(acme, second, "https://login.acme-2.example/", "levee-app"), ada, Ct);
        var (same, other) = ($"same-{Guid.NewGuid():N}.example", $"other-{Guid.NewGuid():N}.example");

        var (sameFirst, sameAgain) = await InTurnAsync("sign_on_domains",
            () => Dispatcher.SendAsync(new ClaimSignOnDomain(acme, first, same), ada, Ct),
            () => Dispatcher.SendAsync(new ClaimSignOnDomain(acme, first, same), ada, Ct));
        var (otherFirst, otherSecond) = await InTurnAsync("sign_on_domains",
            () => Dispatcher.SendAsync(new ClaimSignOnDomain(acme, first, other), ada, Ct),
            () => Dispatcher.SendAsync(new ClaimSignOnDomain(acme, second, other), ada, Ct));

        Assert.True(sameFirst.IsSuccess && sameAgain.IsSuccess && otherFirst.IsSuccess, (sameFirst.Error ?? sameAgain.Error ?? otherFirst.Error)?.Message);
        Assert.Equal(sameFirst.Value.Proof, sameAgain.Value.Proof);
        Assert.Equal<(ErrorKind?, string?)>((ErrorKind.Conflict, "sign_on.domain_claimed"), (otherSecond.Error?.Kind, otherSecond.Error?.Code));
    }

    [Fact]
    public async Task First_configurings_of_a_provider_at_once_in_one_tenant_are_taken_in_turn()
    {
        var ada = new Person($"ada-{Guid.NewGuid():N}");
        var (acme, same, other) = ($"acme-{Guid.NewGuid():N}", Guid.NewGuid(), Guid.NewGuid());
        await Dispatcher.SendAsync(new FoundTenant(acme, "Core"), ada, Ct);

        var (sameFirst, sameAgain) = await InTurnAsync("sign_on_providers",
            () => Dispatcher.SendAsync(new ConfigureSignOn(acme, same, "https://login.acme.example/", "levee-app"), ada, Ct),
            () => Dispatcher.SendAsync(new ConfigureSignOn(acme, same, "https://login.acme.example/", "levee-app", "secret"), ada, Ct));
        var (otherFirst, otherSecond) = await InTurnAsync("sign_on_providers",
            () => Dispatcher.SendAsync(new ConfigureSignOn(acme, other, "https://login.acme.example/", "levee-app"), ada, Ct),
            () => Dispatcher.SendAsync(new ConfigureSignOn(acme, other, "https://login.elsewhere.example/", "levee-app"), ada, Ct));
        var found = await Dispatcher.SendAsync(new ReadSignOnProvider(SchemeName.Of(acme, same)), SignIn, Ct);

        Assert.True(sameFirst.IsSuccess && sameAgain.IsSuccess && otherFirst.IsSuccess, (sameFirst.Error ?? sameAgain.Error ?? otherFirst.Error)?.Message);
        Assert.Equal(sameFirst.Value, sameAgain.Value);
        Assert.True(found.Value!.Confidential);
        Assert.Equal<(ErrorKind?, string?)>((ErrorKind.Conflict, "sign_on.issuer_changed"), (otherSecond.Error?.Kind, otherSecond.Error?.Code));
    }

    /// <summary>
    /// Both writes sent while the table takes no insert, each waiting before the second is sent, then let go: without their
    /// turn, both find no row before either writes one.
    /// </summary>
    private async Task<(Result<T>, Result<T>)> InTurnAsync<T>(string table, Func<Task<Result<T>>> a, Func<Task<Result<T>>> b)
    {
        Task<Result<T>> first, second;
        await using (var owner = new NpgsqlConnection(pipeline.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var transaction = await owner.BeginTransactionAsync(Ct);
            await using (var hold = new NpgsqlCommand($"lock table {table} in share mode", owner, transaction))
            {
                await hold.ExecuteNonQueryAsync(Ct);
            }
            first = a();
            await WaitingAsync(owner, table, 1);
            second = b();
            await WaitingAsync(owner, table, 2);
        }
        return (await first, await second);
    }

    private static async Task WaitingAsync(NpgsqlConnection owner, string table, long count)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await using var waiting = new NpgsqlCommand("select count(*) from pg_locks where not granted and (locktype = 'advisory' or relation = $1::regclass)", owner)
        {
            Parameters = { new() { Value = table } },
        };
        while ((long)(await waiting.ExecuteScalarAsync(timeout.Token))! < count)
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    [Fact]
    public async Task An_address_at_a_verified_domain_is_routed_to_the_provider_its_tenants_owner_configured()
    {
        await AcmeVerifiedAsync();

        var routed = await Dispatcher.SendAsync(new RouteSignInAddress("kim@acme.example"), SignIn, Ct);
        var provider = await Dispatcher.SendAsync(new ReadSignOnProvider(routed.Value!), SignIn, Ct);
        var open = await Dispatcher.SendAsync(new RouteSignInAddress("kim@elsewhere.example"), SignIn, Ct);
        var phone = await Dispatcher.SendAsync(new RouteSignInAddress("+15550100100"), SignIn, Ct);
        var byPerson = await Dispatcher.SendAsync(new RouteSignInAddress("kim@acme.example"), new Person($"ada-{Guid.NewGuid():N}"), Ct);

        Assert.Equal(Acme, routed.Value);
        Assert.Equal(new SignOnProvider(Acme, "acme", "https://login.acme.example/", "levee-app", Confidential: true), provider.Value);
        Assert.True(open.IsSuccess, open.Error?.Message);
        Assert.Null(open.Value);
        Assert.Null(phone.Value);
        // Every tenant's domains are the platform's to read: a person, a member of some, is refused before the policy asks.
        Assert.Equal((ErrorKind.Forbidden, "scope.member"), (byPerson.Error!.Kind, byPerson.Error.Code));
    }

    [Fact]
    public async Task A_tenants_provider_vouches_for_its_verified_domain_alone_asked_by_sign_in_alone()
    {
        await AcmeVerifiedAsync();
        var verified = await Dispatcher.SendAsync(new SignOnVouches(Acme, "ACME.example"), SignIn, Ct);
        var outside = await Dispatcher.SendAsync(new SignOnVouches(Acme, "evil.example"), SignIn, Ct);
        var noTenant = await Dispatcher.SendAsync(new SignOnVouches("sso-gone", "acme.example"), SignIn, Ct);
        var byPerson = await Dispatcher.SendAsync(new SignOnVouches(Acme, "acme.example"), new Person($"ada-{Guid.NewGuid():N}"), Ct);

        Assert.True(verified.Value);
        Assert.False(outside.Value);
        Assert.Equal((ErrorKind.Validation, LeveeErrors.ScopeMissing), (noTenant.Error!.Kind, noTenant.Error.Code));
        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (byPerson.Error!.Kind, byPerson.Error.Code));
    }

    [Fact]
    public async Task A_guests_work_becomes_its_members()
    {
        var guest = new Guest($"guest-{Guid.NewGuid():N}", "");
        var partition = guest.Subject;
        var member = new Person($"ada-{Guid.NewGuid():N}");

        var kept = await Dispatcher.SendAsync(new KeepGuestWork(partition, member.Subject), SignIn, Ct);
        var byGuest = await Dispatcher.SendAsync(new KeepGuestWork(partition, member.Subject), guest with { ScopeKey = partition }, Ct);
        var theirs = await Dispatcher.SendAsync(new MyTenants(), member, Ct);

        Assert.True(kept.IsSuccess, kept.Error?.Message);
        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (byGuest.Error!.Kind, byGuest.Error.Code));
        Assert.Equal([(partition, "owner")], theirs.Value.Select(t => (t.Tenant, string.Join(",", t.Roles))));
    }

    [Fact]
    public async Task A_first_sign_in_by_an_organizations_provider_makes_its_member_sent_by_sign_in_alone()
    {
        var organization = $"org-{Guid.NewGuid():N}";
        var person = new Person($"kim-{Guid.NewGuid():N}");
        var founded = await Dispatcher.SendAsync(new KeepGuestWork(organization, $"owner-{Guid.NewGuid():N}"), SignIn, Ct);

        var provisioned = await Dispatcher.SendAsync(new ProvisionSignOnMember(organization, person.Subject), SignIn, Ct);
        var byPerson = await Dispatcher.SendAsync(new ProvisionSignOnMember(organization, person.Subject), person, Ct);
        var theirs = await Dispatcher.SendAsync(new MyTenants(), person, Ct);

        Assert.True(founded.IsSuccess, founded.Error?.Message);
        Assert.True(provisioned.IsSuccess, provisioned.Error?.Message);
        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (byPerson.Error!.Kind, byPerson.Error.Code));
        Assert.Equal([(organization, "member")], theirs.Value.Select(t => (t.Tenant, string.Join(",", t.Roles))));
    }

    [Fact]
    public async Task Admin_is_the_operators_alone_and_the_portal_its_members_and_guests()
    {
        var (operator_, member) = ($"ops-{Guid.NewGuid():N}", $"ada-{Guid.NewGuid():N}");
        await using (var owner = new NpgsqlConnection(pipeline.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var seed = new NpgsqlCommand($"""
                begin;
                select set_config('levee.platform', 'on', true);
                insert into operators ("Id", "Subject", "AddedAt") values (gen_random_uuid(), '{operator_}', now());
                commit;
                """, owner);
            await seed.ExecuteNonQueryAsync(Ct);
        }

        var answers = new List<SignInAs>();
        foreach (var (subject, client, guest, thirdParty) in new[]
        {
            (operator_, "admin", false, false), (member, "admin", false, false), (member, "portal", false, false), (operator_, "portal", false, false),
            (member, "portal", true, false), (member, "admin", true, false), (member, "https://connector.example/client", false, true),
        })
        {
            answers.Add((await Dispatcher.SendAsync(new DecideSignIn(subject, client, guest, thirdParty), SignIn, Ct)).Value);
        }
        // A connector staff under the platform's grant connect acts for them as staff.
        answers.Add((await Dispatcher.SendAsync(new DecideSignIn(operator_, "https://connector.example/client", false, true, Granted: true), SignIn, Ct)).Value);
        var byPerson = await Dispatcher.SendAsync(new DecideSignIn(member, "admin", false, false), new Person(member), Ct);

        Assert.Equal([SignInAs.Staff, SignInAs.Refused, SignInAs.Person, SignInAs.Refused, SignInAs.Guest, SignInAs.Refused, SignInAs.Person, SignInAs.Staff], answers);
        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (byPerson.Error!.Kind, byPerson.Error.Code));
    }

    [Fact]
    public async Task A_sign_out_is_told_by_sign_in_alone()
    {
        var subject = $"ada-{Guid.NewGuid():N}";

        var told = await Dispatcher.SendAsync(new SignedOut(subject, "session"), SignIn, Ct);
        var byPerson = await Dispatcher.SendAsync(new SignedOut(subject, "session"), new Person(subject), Ct);

        Assert.True(told.IsSuccess, told.Error?.Message);
        Outcomes.Failed(byPerson, ErrorKind.Forbidden, "access.denied");
    }

    [Fact]
    public async Task Staff_are_granted_by_the_platforms_staff_alone()
    {
        var staff = new Staff($"ops-{Guid.NewGuid():N}", "session");
        await using (var owner = new NpgsqlConnection(pipeline.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var seed = new NpgsqlCommand($"""
                begin;
                select set_config('levee.platform', 'on', true);
                insert into operators ("Id", "Subject", "AddedAt") values (gen_random_uuid(), '{staff.Subject}', now());
                commit;
                """, owner);
            await seed.ExecuteNonQueryAsync(Ct);
        }

        var byAddress = await Dispatcher.SendAsync(new GrantStaff($"kim-{Guid.NewGuid():N}@corp.example"), staff, Ct);
        var byDomain = await Dispatcher.SendAsync(new GrantStaffDomain($"{Guid.NewGuid():N}.corp.example"), staff, Ct);
        var notADomain = await Dispatcher.SendAsync(new GrantStaffDomain("corp"), staff, Ct);
        var byPerson = await Dispatcher.SendAsync(new GrantStaff("lee@corp.example"), new Person($"ada-{Guid.NewGuid():N}"), Ct);

        Assert.True(byAddress.IsSuccess, byAddress.Error?.Message);
        Assert.NotEqual(byAddress.Value.Grant, byDomain.Value.Grant);
        Outcomes.Failed(notADomain, ErrorKind.Validation, LeveeErrors.InvalidInput);
        // A member reaches no platform operation, refused before the policy is asked.
        Outcomes.Failed(byPerson, ErrorKind.Forbidden, LeveeErrors.NotAMember);
    }
}
