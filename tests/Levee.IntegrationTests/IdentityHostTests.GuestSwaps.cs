using System.Collections.Concurrent;
using System.Net;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Levee.Identity.Pages.Account;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Another guest swapped onto a browser (a native app's handoff, a guest's link), or a code asked for there, while the
/// browser's own guest is held undecided in its turn, through the proof spent, the code made and the cookie written: a merge
/// of the browser's guest decided after the page's first check makes the page ask to try again, spending nothing, and a
/// refusal gives the browser back its guest.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>The lookups of the subjects armed, each held at <see cref="Gate"/> once, which opens when they've all arrived.</summary>
    private sealed class UserLookups
    {
        private readonly ConcurrentDictionary<string, bool> _armed = new(StringComparer.Ordinal);
        private int _waiting;

        public Outbox.Gate Gate { get; } = new();

        public void Arm(params string[] subjects)
        {
            foreach (var subject in subjects)
            {
                _armed[subject] = true;
            }
            _waiting = subjects.Length;
        }

        public async Task PassAsync(string subject)
        {
            if (!_armed.TryRemove(subject, out _))
            {
                return;
            }
            if (Interlocked.Decrement(ref _waiting) == 0)
            {
                Gate.Entered.SetResult();
            }
            await Gate.Released.Task;
        }
    }

    /// <summary>Identity's users, a lookup of an armed subject held (<see cref="UserLookups"/>): a page's step between two of its reads.</summary>
    private sealed class HeldUsers(UserLookups lookups, IUserStore<IdentityUser> store, IOptions<IdentityOptions> options, IPasswordHasher<IdentityUser> hasher,
        IEnumerable<IUserValidator<IdentityUser>> users, IEnumerable<IPasswordValidator<IdentityUser>> passwords, ILookupNormalizer normalizer,
        IdentityErrorDescriber errors, IServiceProvider services, ILogger<UserManager<IdentityUser>> log)
        : UserManager<IdentityUser>(store, options, hasher, users, passwords, normalizer, errors, services, log)
    {
        public override async Task<IdentityUser?> FindByIdAsync(string userId)
        {
            await lookups.PassAsync(userId);
            return await base.FindByIdAsync(userId);
        }
    }

    /// <summary>Whether, as the incoming guest's cookie is written, another connection finds the outgoing guest's turn taken.</summary>
    private sealed class TurnAtWrite(string owner)
    {
        public (string Outgoing, string Incoming)? Watched { get; set; }

        public bool? Held { get; private set; }

        public void Watch(CookieAuthenticationOptions options)
        {
            var signingIn = options.Events.OnSigningIn;
            options.Events.OnSigningIn = async context =>
            {
                var subject = context.HttpContext.RequestServices.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.UserIdClaimType;
                if (Watched is var (outgoing, incoming) && context.Principal?.FindFirst(subject)?.Value == incoming)
                {
                    await using var connection = new NpgsqlConnection(owner);
                    await connection.OpenAsync(Ct);
                    await using var take = new NpgsqlCommand("select pg_try_advisory_lock(hashtextextended('levee_guest_turn:' || $1, 0))", connection);
                    take.Parameters.Add(new() { Value = outgoing });
                    Held = !(bool)(await take.ExecuteScalarAsync(Ct))!;
                }
                await signingIn(context);
            };
        }
    }

    /// <summary>A request waiting on a guest's turn, its patience run out on <paramref name="clock"/>, moved only while it waits.</summary>
    private static async Task<HttpResponseMessage> RunOutAsync(FakeTimeProvider clock, Task<HttpResponseMessage> waiting)
    {
        while (await Task.WhenAny(waiting, Task.Delay(TimeSpan.FromSeconds(1), Ct)) != waiting)
        {
            clock.Advance(TimeSpan.FromSeconds(31));
        }
        return await waiting;
    }

    /// <summary>Whether the incoming guest's proof, or its link, is as it was before the swap: unspent, or unused.</summary>
    private static async Task<bool> UnusedAsync(Database db, string incoming, bool byLink) =>
        await CountAsync(db, $"select count(*) from identity.levee_guests where subject = '{incoming}' and {(byLink ? "used_at is null" : "handoff_hash is not null")}") == 1;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_guest_swapped_onto_a_browser_whose_guests_merge_is_decided_after_the_pages_check_waits_spending_nothing_and_is_swapped_once_refused(bool byLink)
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var lookups = new UserLookups();
        var probe = new TurnAtWrite(db.Owner);
        await using var app = await HostAsync(db, m => Guests(m.Passwords()), services: s =>
        {
            s.AddSingleton<TimeProvider>(clock).AddSingleton(lookups).AddScoped<UserManager<IdentityUser>, HeldUsers>();
            s.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, probe.Watch);
        });
        var (email, password) = ($"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        await ConfirmedAsync(app, await UserAsync(app, email, password), email);
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, guest);
        using var other = Client(app);
        var handoff = NativeAuthorization();
        string key;
        if (byLink)
        {
            await GuestAsync(other);
            key = await GuestLinkAsync(other);
        }
        else
        {
            key = (await ProofAsync(other, Access((await GuestGrantAsync(other)).Body))).Proof!;
        }
        var incoming = (byLink ? key.Split('#')[1] : key).Split('.')[0];
        Task<HttpResponseMessage> SwapAsync() => byLink ? ReturnAsync(http, key) : HandoffAsync(http, handoff, key, go: true);
        var token = await FormTokenAsync(http, "Identity/Account/Login");
        var gate = Outbox.Gated[subject] = new();
        probe.Watched = (subject, incoming);
        lookups.Arm(incoming);

        try
        {
            // Past the page's first check, the browser's guest undecided; then its merge is decided, its send in flight.
            var swapping = SwapAsync();
            await lookups.Gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            var deciding = PostTokenAsync(http, token, "Identity/Account/Login", "Password", ("Name", email), ("Password", password), ("ReturnUrl", For("web")));
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            lookups.Gate.Released.SetResult();
            using var unswapped = await RunOutAsync(clock, swapping);
            Assert.Contains("couldn't be kept just now", await TextAsync(unswapped), StringComparison.Ordinal);
            Assert.All(AppCookies(app, unswapped), s => Assert.Equal(subject, s));
            Assert.True(await UnusedAsync(db, incoming, byLink));

            Outbox.RefusingWork[subject] = true;
            gate.Released.SetResult();
            using var refused = await deciding;
            Assert.Contains(LoginModel.Unmerged, await TextAsync(refused), StringComparison.Ordinal);
        }
        finally
        {
            lookups.Gate.Released.TrySetResult();
            gate.Released.TrySetResult();
            Outbox.Gated.TryRemove(subject, out _);
            Outbox.RefusingWork.TryRemove(subject, out _);
        }
        await StillTheGuestAsync(app, http, guest, subject);
        using var swapped = await SwapAsync();

        Assert.Equal(HttpStatusCode.Redirect, swapped.StatusCode);
        Assert.Equal(new string?[] { incoming }, AppCookies(app, swapped));
        Assert.False(await UnusedAsync(db, incoming, byLink));
        // Its turn held through the cookie's write, so no merge of the browser's guest is decided until it's replaced.
        Assert.True(probe.Held);
    }

    /// <summary>
    /// What a guest's turn does for a swap or a code (a link used, a proof spent, a code made or spent, a session ended) is done on the turn's
    /// own connection: with turns holding the identity login's whole pool, each still finishes.
    /// </summary>
    [Fact]
    public async Task What_a_guests_turn_does_takes_no_connection_but_the_turns_own()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, Guests, settings: IdentityCeiling(4),
            services: s => s.Remove(s.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(IdentitySweep))));
        using var browser = Client(app);
        await GuestAsync(browser);
        var key = (await GuestLinkAsync(browser)).Split('#')[1];
        using var native = Client(app);
        var proof = (await ProofAsync(native, Access((await GuestGrantAsync(native)).Body))).Proof!;
        using var scope = app.Services.CreateScope();
        var (guests, returns, codes) = (scope.ServiceProvider.GetRequiredService<GuestStore>(), scope.ServiceProvider.GetRequiredService<GuestReturns>(),
            scope.ServiceProvider.GetRequiredService<SignInCodeStore>());
        var link = (await returns.OpenAsync(key, Ct))!;
        var pool = new NpgsqlConnectionStringBuilder(app.Services.GetRequiredKeyedService<NpgsqlDataSource>(IdentitySchema.Login).ConnectionString).MaxPoolSize;
        Assert.True(pool >= 3, $"The identity login's pool holds {pool}.");
        var turns = new List<GuestTurn>();
        try
        {
            for (var i = 0; i < pool; i++)
            {
                turns.Add((await guests.TurnAsync($"held-{Guid.NewGuid():N}", Ct))!);
            }

            var used = await returns.UseAsync(link, turns[0], Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
            var spent = await guests.SpendAsync(proof, "app", Ct, turns[1]).WaitAsync(TimeSpan.FromSeconds(10), Ct);
            var address = Address();
            var issued = await codes.IssueAsync(CodeChannel.Email, address, CodePurpose.SignIn, null, 10, 10, Ct, turns[2]).WaitAsync(TimeSpan.FromSeconds(10), Ct);
            var redeemed = await codes.RedeemAsync(issued!.Challenge, CodeChannel.Email, address, CodePurpose.SignIn, issued.Code.Code, Ct, turns[0])
                .WaitAsync(TimeSpan.FromSeconds(10), Ct);
            var ended = await turns[1].EndSessionAsync(Guid.NewGuid().ToString("N"), null, Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);

            Assert.True(used);
            Assert.True(spent);
            Assert.NotNull(issued);
            Assert.Equal(Redeemed.Yes, redeemed);
            Assert.True(ended);
        }
        finally
        {
            foreach (var turn in turns)
            {
                await turn.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_handoff_whose_apps_session_is_revoked_while_the_page_waits_spends_nothing_and_writes_no_cookie()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        var lookups = new UserLookups();
        await using var app = await HostAsync(db, Guests, services: s => s.AddSingleton(lookups).AddScoped<UserManager<IdentityUser>, HeldUsers>());
        using var http = Client(app);
        using var native = Client(app);
        var proof = (await ProofAsync(native, Access((await GuestGrantAsync(native)).Body))).Proof!;
        var incoming = proof.Split('.')[0];
        lookups.Arm(incoming);

        var handing = HandoffAsync(http, NativeAuthorization(), proof, go: true);
        await lookups.Gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await OwnerAsync(db, $"""
            update identity."OpenIddictAuthorizations" set "Status" = 'revoked'
            where "Id" = (select handoff_authorization from identity.levee_guests where subject = '{incoming}')
            """);
        lookups.Gate.Released.SetResult();
        using var handedOff = await handing;

        Assert.Contains("expired, or was already used", await TextAsync(handedOff), StringComparison.Ordinal);
        Assert.DoesNotContain(incoming, AppCookies(app, handedOff));
        Assert.True(await UnusedAsync(db, incoming, byLink: false));
    }

    /// <summary>Whether <paramref name="response"/> writes the browser's code flow.</summary>
    private static bool WritesFlow(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var set) && set.Any(c => c.StartsWith(".Levee.Identity.Code=", StringComparison.Ordinal));

    [Fact]
    public async Task A_code_asked_for_as_the_guests_merge_is_decided_after_the_pages_check_sends_none_and_the_first_code_merges_it_once_refused()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await HostAsync(db, m => Routed(m.Guests(p => new KeepGuestWork(p.Partition, p.Member)).Passwords()),
            services: s => s.AddSingleton<TimeProvider>(clock));
        var (email, password) = ($"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        await ConfirmedAsync(app, await UserAsync(app, email, password), email);
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        var address = Address();
        using (var sent = await SendCodeAsync(http, address, For("web")))
        {
        }
        var first = Outbox.Last(address);
        var token = await FormTokenAsync(http, "Identity/Account/Login");
        var gate = Outbox.Gated[subject] = new();
        var route = RoutedAddresses.Gated[address] = new();

        try
        {
            // Past the page's first check, the guest undecided; then its merge is decided, its send in flight.
            var sending = SendCodeAsync(http, address, For("web"));
            await route.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            var deciding = PostTokenAsync(http, token, "Identity/Account/Login", "Password", ("Name", email), ("Password", password), ("ReturnUrl", For("web")));
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            route.Released.SetResult();
            using var unsent = await RunOutAsync(clock, sending);
            Assert.Contains("so no code was sent", await TextAsync(unsent), StringComparison.Ordinal);
            Assert.False(WritesFlow(unsent));
            Assert.Equal((first, 1L), (Outbox.Last(address), await CodesToAsync(db, address)));

            Outbox.RefusingWork[subject] = true;
            gate.Released.SetResult();
            using var refused = await deciding;
            Assert.Contains(LoginModel.Unmerged, await TextAsync(refused), StringComparison.Ordinal);
        }
        finally
        {
            route.Released.TrySetResult();
            gate.Released.TrySetResult();
            RoutedAddresses.Gated.TryRemove(address, out _);
            Outbox.Gated.TryRemove(subject, out _);
            Outbox.RefusingWork.TryRemove(subject, out _);
        }
        using var signedIn = await VerifyAsync(http, address, first);

        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{await AccountOfAsync(app, address)}"]);
    }

    [Fact]
    public async Task A_code_asked_for_on_an_earlier_releases_registration_whose_guest_is_decided_sends_none_and_its_code_merges_the_guest_once_undone()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await HostAsync(db, m => Guests(m.Passwords()), services: s => s.AddSingleton<TimeProvider>(clock), map: EarlierRegistration);
        var account = await UserAsync(app, $"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        string subject;
        using (var guestBrowser = Client(app))
        {
            subject = await SubjectOfAsync(guestBrowser, await GuestAsync(guestBrowser));
        }
        // A browser holding no guest of its own: the flow alone names it.
        using var http = Client(app);
        var address = Address();
        var code = await EarlierRegistrationAsync(http, subject, address, For("web"));
        using var scope = app.Services.CreateScope();
        var guests = scope.ServiceProvider.GetRequiredService<GuestStore>();

        await using (var turn = await guests.TurnAsync(subject, Ct))
        {
            var decided = (await turn!.DecideAsync(account, "password:" + account, null, Ct)).Decided!;
            using var unsent = await RunOutAsync(clock, SendCodeAsync(http, address, For("web")));
            Assert.Contains("so no code was sent", await TextAsync(unsent), StringComparison.Ordinal);
            Assert.False(WritesFlow(unsent));
            Assert.Equal(("", 1L), (Outbox.Last(address), await CodesToAsync(db, address)));
            Assert.True(await turn.UndecideAsync(decided, Ct));
        }
        using var verified = await VerifyAsync(http, address, code);

        Assert.Equal(HttpStatusCode.Redirect, verified.StatusCode);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{await AccountOfAsync(app, address)}"]);
    }

    /// <summary>A browser whose guest's merge is stranded, an operator's, is asked as anyone signed in is, and hands off once they go on.</summary>
    [Fact]
    public async Task A_handoff_onto_a_browser_whose_guests_merge_is_stranded_asks_first_and_goes_on()
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        await using var app = await HostAsync(db, m => Guests(m.Passwords()));
        var other = await UserAsync(app, $"bea.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        await OwnerAsync(db, $"""
            update identity.levee_guests set member = '{other}', proof = 'password:{other}', decided_at = now() - interval '2 days' where subject = '{subject}'
            """);
        using var native = Client(app);
        var (_, proof) = await ProofAsync(native, Access((await GuestGrantAsync(native)).Body));
        var handoff = NativeAuthorization();

        using var asked = await HandoffAsync(http, handoff, proof!);
        using var handedOff = await HandoffAsync(http, handoff, proof!, go: true);

        Assert.Equal(HttpStatusCode.OK, asked.StatusCode);
        Assert.DoesNotContain("couldn't be kept", await TextAsync(asked), StringComparison.Ordinal);
        Assert.All(AppCookies(app, asked), s => Assert.Equal(subject, s));
        Assert.Equal(HttpStatusCode.Redirect, handedOff.StatusCode);
        Assert.Equal(new string?[] { proof!.Split('.')[0] }, AppCookies(app, handedOff));
    }
}
