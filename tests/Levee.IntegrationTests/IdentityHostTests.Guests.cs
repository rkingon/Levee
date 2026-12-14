using System.Net;
using System.Text.Json;
using Levee.Identity;
using Levee.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A guest who becomes a member: started by a web with no page, held to a partition of its own, and, once it verifies, what
/// it made moved to the member by the app's one operation, sent once.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static void Guests(SignInMethods m) => Codes(m.Guests(p => new KeepGuestWork(p.Partition, p.Member)));

    /// <summary>A guest started on this browser, as a web's guest sign-in starts one: no page, its tokens at once.</summary>
    private static async Task<JsonElement> GuestAsync(HttpClient http)
    {
        var authorization = Authorization.New("&levee_guest=1");
        using var back = await http.GetAsync(authorization.Url, Ct);
        return await RedeemAsync(http, authorization, back);
    }

    private static string Access(JsonElement tokens) => tokens.GetProperty("access_token").GetString()!;

    [Fact]
    public async Task A_guest_is_held_to_its_own_partition_whatever_the_policy_grants()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var http = Client(app);

        var guest = await GuestAsync(http);
        var who = await SendAsync(http, "identity.whoami", new { }, Access(guest));
        var subject = who.Body.GetProperty("subject").GetString()!;
        var own = await SendAsync(http, "identity.guest_write", new { scope = subject }, Access(guest));
        var elsewhere = await SendAsync(http, "identity.guest_write", new { scope = "acme" }, Access(guest));
        using var scope = app.Services.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<Dispatcher>();
        var job = new JobPrincipal(subject, System: false, Scope: subject) { Guest = true };
        var jobElsewhere = await dispatcher.SendAsync(new GuestWrite("acme"), job, Ct);
        var jobOwn = await dispatcher.SendAsync(new GuestWrite(subject), job, Ct);

        Assert.Equal(("Visitor", subject), (who.Body.GetProperty("kind").GetString(), who.Body.GetProperty("scope").GetString()));
        Assert.Equal(HttpStatusCode.OK, own.Status);
        Assert.Equal((HttpStatusCode.Forbidden, "scope.guest"), (elsewhere.Status, elsewhere.Body.GetProperty("code").GetString()));
        Outcomes.Failed(jobElsewhere, ErrorKind.Forbidden, LeveeErrors.GuestElsewhere);
        Assert.True(jobOwn.IsSuccess, jobOwn.Error?.Message);
    }

    [Fact]
    public async Task A_guest_verifying_a_new_address_is_merged_into_the_account_it_makes_and_keeps_its_work()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = (await SendAsync(http, "identity.whoami", new { }, Access(guest))).Body.GetProperty("subject").GetString()!;
        var address = Address();

        var member = await CodeSignInAsync(http, address);

        var who = await SendAsync(http, "identity.whoami", new { }, Access(member));
        var person = who.Body.GetProperty("subject").GetString()!;
        Assert.Equal("Person", who.Body.GetProperty("kind").GetString());
        Assert.NotEqual(subject, person);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{person}"]);
        Assert.Equal((address, true), ((await FindAsync(app, person))!.Email, (await FindAsync(app, person))!.EmailConfirmed));
        Assert.Null(await FindAsync(app, subject));
        // What it made is the person's: its partition, now theirs to work in.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.keys_list", new { scope = subject }, Access(member))).Status);
        // Whatever the guest held before it proved who it is ends: its refresh, its access token, its cookie elsewhere.
        Assert.Equal("invalid_grant", (await RefreshAsync(http, guest)).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.whoami", new { }, Access(guest))).Status);
    }

    [Fact]
    public async Task A_guest_verifying_an_address_an_account_holds_is_merged_into_that_account()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        var address = Address();
        string existing;
        using (var before = Client(app))
        {
            var tokens = await CodeSignInAsync(before, address);
            existing = (await SendAsync(before, "identity.whoami", new { }, Access(tokens))).Body.GetProperty("subject").GetString()!;
        }
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = (await SendAsync(http, "identity.whoami", new { }, Access(guest))).Body.GetProperty("subject").GetString()!;

        var member = await CodeSignInAsync(http, address);

        Assert.Equal(existing, (await SendAsync(http, "identity.whoami", new { }, Access(member))).Body.GetProperty("subject").GetString());
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{existing}"]);
        Assert.Null(await FindAsync(app, subject));
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.whoami", new { }, Access(guest))).Status);
    }

    [Fact]
    public async Task A_guest_0_14_promoted_in_place_is_the_persons_and_one_it_left_decided_is_never_sent_or_removed()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var http = Client(app);
        var left = await SubjectOfAsync(http, await GuestAsync(http));
        using var other = Client(app);
        var (promoted, address) = (await SubjectOfAsync(other, await GuestAsync(other)), Address());
        // As 0.14 left them: one promoted in place and finished, its address confirmed on the guest's own account; one decided in
        // place, its Host stopped before it finished, its send perhaps committed.
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var account = (await users.FindByIdAsync(promoted))!;
            (account.Email, account.EmailConfirmed) = (address, true);
            Assert.True((await users.UpdateAsync(account)).Succeeded);
        }
        await OwnerAsync(db, $"""
            update identity.levee_guests set member = subject, proof = '{Accounts.Proof(CodeChannel.Email, address)}', decided_at = now() - interval '10 minutes',
              promoted_at = now() - interval '10 minutes' where subject = '{promoted}';
            update identity.levee_guests set member = subject, proof = 'email:left-{left}@example.test', decided_at = now() - interval '10 minutes'
            where subject = '{left}';
            """);

        using var person = Client(app);
        var tokens = await CodeSignInAsync(person, address);
        var kept = await GuestRowAsync(app, promoted);
        await SweepAsync(app);

        Assert.Equal((false, promoted), (kept!.Live, kept.Member));
        Assert.Equal(promoted, await SubjectOfAsync(person, tokens));
        Assert.True((await RefreshedAsync(person, tokens, "web")).TryGetProperty("access_token", out _));
        Assert.Equal(promoted, await SubjectOfAsync(person, await AuthorizedAsync(person)));
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(left + "->", StringComparison.Ordinal));
        Assert.Equal((true, left), ((await GuestRowAsync(app, left))!.Live, (await GuestRowAsync(app, left))!.Member));
        Assert.NotNull(await FindAsync(app, left));
    }

    private static async Task<GuestRow?> GuestRowAsync(WebApplication app, string subject)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<GuestStore>().FindAsync(subject, Ct);
    }

    [Fact]
    public async Task More_than_a_page_of_promotions_past_their_window_hold_back_no_promotion_decided_since()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        // The test's sweeps alone, so none of the Host's comes between.
        await using var app = await HostAsync(db, Guests,
            services: s =>
            {
                s.AddSingleton<TimeProvider>(clock);
                s.Remove(s.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(IdentitySweep)));
            },
            levee: o => o.IdempotencyKeyLifetime = SignInCaller.ShortestLifetime);
        List<string> stranded = [];
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            for (var i = 0; i < 3; i++)
            {
                var user = new IdentityUser();
                user.UserName = user.Id;
                Assert.True((await users.CreateAsync(user)).Succeeded);
                stranded.Add(user.Id);
            }
        }
        await OwnerAsync(db, string.Concat(stranded.Select((subject, i) => $"""
            insert into identity.levee_guests (subject, member, proof, decided_at)
              values ('{subject}', 'member-{subject}', 'email:stranded-{i}@example.test', now() - interval '1 hour' - interval '{i} seconds');
            """)));
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = (await SendAsync(http, "identity.whoami", new { }, Access(guest))).Body.GetProperty("subject").GetString()!;
        var address = Address();
        string member;
        using (var scope = app.Services.CreateScope())
        {
            member = (await scope.ServiceProvider.GetRequiredService<Accounts>().CreateAsync())!.Id;
            Assert.NotNull(await DecidedAsync(scope.ServiceProvider.GetRequiredService<GuestStore>(), subject, member, Accounts.Proof(CodeChannel.Email, address)));
        }
        clock.Advance(SignInCaller.Settle + TimeSpan.FromMinutes(1));

        await using (var scope = app.Services.CreateAsyncScope())
        {
            await IdentitySweep.ResumeAsync(scope.ServiceProvider, clock.GetUtcNow(), Ct, page: 2);
        }

        Assert.Equal(1, Outbox.Promotions[$"{subject}->{member}"]);
        Assert.Null(await FindAsync(app, subject));
        Assert.All(stranded, s => Assert.False(Outbox.Promotions.ContainsKey($"{s}->member-{s}")));
    }

    [Fact]
    public async Task A_guest_registering_with_a_password_is_merged_into_the_account_it_registers()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Guests(m.Passwords()));
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = (await SendAsync(http, "identity.whoami", new { }, Access(guest))).Body.GetProperty("subject").GetString()!;
        var address = Address();

        using var registered = await PostAsync(http, "Identity/Account/Register", "Password", ("Name", address), ("Password", "Correct-horse-7"), ("ReturnUrl", "/"));
        using var verified = await VerifyAsync(http, address);

        Assert.Equal("/", verified.Headers.Location?.ToString());
        var member = (await FindAsync(app, await AccountOfAsync(app, address)))!;
        Assert.NotEqual(subject, member.Id);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{member.Id}"]);
        Assert.Equal((true, true), (member.EmailConfirmed, member.PasswordHash is not null));
        Assert.Null(await FindAsync(app, subject));
    }

    [Fact]
    public async Task A_client_address_starts_a_few_guests_an_hour()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Guests(m.Passkeys()), o => o.SignIn.GuestsPerAddressPerHour = 2);

        var answers = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            using var http = Client(app);
            var authorization = Authorization.New("&levee_guest=1");
            using var back = await http.GetAsync(authorization.Url, Ct);
            answers.Add(System.Web.HttpUtility.ParseQueryString(back.Headers.Location!.Query)["error"] ?? "code");
        }

        Assert.Equal(["code", "code", "temporarily_unavailable"], answers);
    }

    [Fact]
    public async Task An_unused_guest_is_swept_and_its_codes_with_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = (await SendAsync(http, "identity.whoami", new { }, Access(guest))).Body.GetProperty("subject").GetString()!;
        var address = Address();
        await SendCodeAsync(http, address);
        await OwnerAsync(db, $"""
            update identity.levee_guests set created_at = now() - interval '31 days' where subject = '{subject}';
            update identity."OpenIddictTokens" set "ExpirationDate" = now() - interval '1 day' where "Subject" = '{subject}';
            update identity.levee_sign_in_codes set created_at = now() - interval '2 hours' where address = '{address}';
            """);

        await SweepAsync(app);

        Assert.Null(await FindAsync(app, subject));
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var left = new NpgsqlCommand($"select count(*) from identity.levee_sign_in_codes where address = '{address}'", owner);
        Assert.Equal(0L, await left.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task Ending_a_session_another_site_asks_for_is_confirmed_first()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests);
        using var http = Client(app);
        await CodeSignInAsync(http, Address());

        using var asked = await http.GetAsync("connect/endsession", Ct);

        Assert.Equal("/Identity/Account/Logout", At(asked).AbsolutePath);
    }

    /// <summary>A sweep of the test's own: the Host's, as it starts, may hold the lock a while.</summary>
    private static async Task SweepAsync(WebApplication app)
    {
        var sweep = app.Services.GetServices<IHostedService>().OfType<IdentitySweep>().Single();
        while (!await sweep.SweepAsync(Ct))
        {
            await Task.Delay(50, Ct);
        }
    }
}
