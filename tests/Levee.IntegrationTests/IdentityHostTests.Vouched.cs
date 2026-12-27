using System.Security.Claims;
using Levee.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Levee.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// An email a provider the app trusts vouches for, matched by an invitation and by nothing else: never a confirmed address,
/// never an account found, signed into or linked by it; and kept only as long as the login it came with and the provider's
/// latest word, judged by the app's trust as it is now.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>The test's trust: the verified flag and the email, read from the same identity of the provider's answer.</summary>
    private static string? Vouched(ClaimsPrincipal login) =>
        login.Identities.FirstOrDefault(i => i.FindFirst("email_verified")?.Value == "true")?.FindFirst(ClaimTypes.Email)?.Value;

    private static void Vouching(SignInMethods m) => Codes(m.ExternalLogins().EmailVouchedBy("Test", Vouched));

    private sealed class SetTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>The addresses an invitation is matched against for <paramref name="subject"/>, as <c>Join.Invited</c> asks.</summary>
    private static async Task<string[]> VerifiedOfAsync(WebApplication app, string subject)
    {
        using var scope = app.Services.CreateScope();
        return await VerifiedAddresses.OfAsync(scope.ServiceProvider, new Person(subject), "test", Ct);
    }

    /// <summary>A partition <paramref name="inviter"/> invites to (someone else its owner), granted as the database's owner would.</summary>
    private static async Task<string> PartitionAsync(Database db, string inviter)
    {
        var partition = $"ws-{Guid.NewGuid():N}";
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await LeveeOwner.GrantMembershipAsync(transaction, partition, $"owner-{Guid.NewGuid():N}", ["owner"], Ct);
        await LeveeOwner.GrantMembershipAsync(transaction, partition, inviter, ["inviter"], Ct);
        await transaction.CommitAsync(Ct);
        return partition;
    }

    /// <summary>An invitation to <paramref name="address"/> in a partition never joined, then <paramref name="subject"/>'s accepting write.</summary>
    private static async Task<Result<string>> InvitedAndAcceptedAsync(WebApplication app, Database db, string address, string subject)
    {
        var inviter = $"inviter-{Guid.NewGuid():N}";
        var partition = await PartitionAsync(db, inviter);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var invited = await dispatcher.SendAsync(new InviteByAddress(partition, address, "inviter"), new Person(inviter), Ct);
        Assert.True(invited.IsSuccess, invited.Error?.Code);
        return await dispatcher.SendAsync(new JoinInvited(partition), new Person(subject), Ct);
    }

    /// <summary>A new account of the login's own, made from the page the callback asks on.</summary>
    private static async Task<string> NewAccountAsync(WebApplication app, string key, string said)
    {
        using var http = ExternalClient(app, key, said);
        using var asked = await ExternalAsync(http);
        using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
        Assert.Equal("/", made.Headers.Location?.ToString());
        return (await HolderOfAsync(app, key))!;
    }

    /// <summary>A sign-in with a login an account holds: off to the provider, and back through the callback.</summary>
    private static async Task SignInWithAsync(WebApplication app, string key, string said)
    {
        using var http = ExternalClient(app, key, said);
        using var back = await ExternalAsync(http);
        Assert.Equal("/", back.Headers.Location?.ToString());
    }

    [Fact]
    public async Task An_email_a_trusted_provider_vouches_for_accepts_an_invitation_and_is_no_accounts_address()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Vouching, services: TestProviderAdded);
        var (key, address) = (Guid.NewGuid().ToString("N"), Address());

        var subject = await NewAccountAsync(app, key, $"Ada|{address}|true");
        var joined = await InvitedAndAcceptedAsync(app, db, address, subject);
        var user = await FindAsync(app, subject);
        IdentityUser? holder, found;
        using (var scope = app.Services.CreateScope())
        {
            holder = await scope.ServiceProvider.GetRequiredService<Levee.Identity.Accounts>().HolderAsync(CodeChannel.Email, address, Ct);
            found = await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByEmailAsync(address);
        }
        using var http = Client(app);
        var coded = await CodeSignInAsync(http, address);
        var signedIn = (await SendAsync(http, "identity.whoami", new { }, Access(coded))).Body.GetProperty("subject").GetString();

        Assert.Equal("inviter", joined.Value);
        Assert.Equal((null, false), (user!.Email, user.EmailConfirmed));
        Assert.Null(holder);
        Assert.Null(found);
        Assert.NotEqual(subject, signedIn);
    }

    [Fact]
    public async Task A_provider_vouches_for_nothing_unless_the_app_trusts_it_and_it_says_verified()
    {
        var db = await DatabaseAsync();
        var address = Address();
        string untrusted, unverified, unsaid, split;
        await using (var app = await HostAsync(db, m => Codes(m.ExternalLogins()), services: TestProviderAdded))
        {
            untrusted = await NewAccountAsync(app, Guid.NewGuid().ToString("N"), $"Ada|{address}|true");
        }
        await using var trusting = await HostAsync(db, Vouching, services: TestProviderAdded);
        unverified = await NewAccountAsync(trusting, Guid.NewGuid().ToString("N"), $"Ada|{address}|false");
        unsaid = await NewAccountAsync(trusting, Guid.NewGuid().ToString("N"), "Ada");
        split = await NewAccountAsync(trusting, Guid.NewGuid().ToString("N"), $"Ada|{address}|true|split");

        foreach (var subject in new[] { untrusted, unverified, unsaid, split })
        {
            Assert.Empty(await VerifiedOfAsync(trusting, subject));
            Assert.Equal("scope.uninvited", (await InvitedAndAcceptedAsync(trusting, db, address, subject)).Error?.Code);
        }
    }

    [Fact]
    public async Task A_vouched_address_another_account_holds_confirmed_finds_signs_into_and_links_nothing()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Vouching, services: TestProviderAdded);
        var (key, address) = (Guid.NewGuid().ToString("N"), Address());
        using (var first = Client(app))
        {
            await SendCodeAsync(first, address);
            using var signedUp = await VerifyAsync(first, address);
        }
        var confirmed = await AccountOfAsync(app, address);

        using var http = ExternalClient(app, key, $"Ada|{address}|true");
        using var asked = await ExternalAsync(http);
        var page = await asked.Content.ReadAsStringAsync(Ct);
        using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(page)));
        var vouched = (await HolderOfAsync(app, key))!;
        using var coder = Client(app);
        var coded = await CodeSignInAsync(coder, address);

        Assert.Contains("No account here uses this Test login yet.", page, StringComparison.Ordinal);
        Assert.NotEqual(confirmed, vouched);
        Assert.Empty(await LoginsAsync(app, confirmed));
        Assert.Equal(confirmed, (await SendAsync(coder, "identity.whoami", new { }, Access(coded))).Body.GetProperty("subject").GetString());
        Assert.False((await FindAsync(app, vouched))!.EmailConfirmed);
        Assert.Equal(await VerifiedOfAsync(app, confirmed), await VerifiedOfAsync(app, vouched));
    }

    [Fact]
    public async Task A_vouch_ends_with_the_providers_word_with_its_login_and_with_the_apps_trust()
    {
        var db = await DatabaseAsync();
        var (first, second, address, other) = (Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), Address(), Address());
        var time = new ShiftedTime();
        Action<IServiceCollection> services = s =>
        {
            TestProviderAdded(s);
            s.AddSingleton<TimeProvider>(time);
        };
        string subject;
        await using (var app = await HostAsync(db, Vouching, services: services))
        {
            subject = await NewAccountAsync(app, first, $"Ada|{address}|true");
            time.Shift += TimeSpan.FromSeconds(2);
            await SignInWithAsync(app, first, $"Ada|{address}|false");
            var unverified = await VerifiedOfAsync(app, subject);
            time.Shift += TimeSpan.FromSeconds(2);
            await SignInWithAsync(app, first, $"Ada|{address}|true");
            var again = await VerifiedOfAsync(app, subject);

            // A second login of the same provider, added on the Logins page just after signing in with the first.
            using var http = ExternalClient(app, first, $"Ada|{address}|true");
            (await ExternalAsync(http)).Dispose();
            http.DefaultRequestHeaders.Remove("X-Test-Login");
            http.DefaultRequestHeaders.Add("X-Test-Login", $"{second}|Ada|{other}|true");
            using (var challenged = await PostAsync(http, "Identity/Account/Logins", "Add", ("Provider", "Test")))
            {
                (await http.GetAsync(challenged.Headers.Location!.ToString().TrimStart('/'), Ct)).Dispose();
            }
            var both = await VerifiedOfAsync(app, subject);
            (await PostAsync(http, "Identity/Account/Logins", "Remove", ("Provider", "Test"), ("Key", first))).Dispose();

            Assert.Empty(unverified);
            Assert.Equal([address.ToUpperInvariant()], again);
            Assert.Equal(new[] { address.ToUpperInvariant(), other.ToUpperInvariant() }.Order(StringComparer.Ordinal), both.Order(StringComparer.Ordinal));
            Assert.Equal([other.ToUpperInvariant()], await VerifiedOfAsync(app, subject));
            Assert.Equal("scope.uninvited", (await InvitedAndAcceptedAsync(app, db, address, subject)).Error?.Code);
        }
        // Trust withdrawn: nothing vouched at once; and the provider's word meanwhile is the one trust given again starts from.
        await using (var withdrawn = await HostAsync(db, m => Codes(m.ExternalLogins()), services: services))
        {
            Assert.Empty(await VerifiedOfAsync(withdrawn, subject));
            time.Shift += TimeSpan.FromSeconds(2);
            await SignInWithAsync(withdrawn, second, $"Ada|{other}|false");
        }
        await using var restored = await HostAsync(db, Vouching, services: services);
        Assert.Empty(await VerifiedOfAsync(restored, subject));
        time.Shift += TimeSpan.FromSeconds(2);
        await SignInWithAsync(restored, second, $"Ada|{other}|true");
        Assert.Equal([other.ToUpperInvariant()], await VerifiedOfAsync(restored, subject));
    }

    [Fact]
    public async Task Trust_narrowed_holds_at_once_over_what_was_kept()
    {
        var db = await DatabaseAsync();
        var address = Address();
        string subject;
        await using (var app = await HostAsync(db, Vouching, services: TestProviderAdded))
        {
            subject = await NewAccountAsync(app, Guid.NewGuid().ToString("N"), $"Ada|{address}|true");
            Assert.Single(await VerifiedOfAsync(app, subject));
        }
        await using var narrowed = await HostAsync(db, m => Codes(m.ExternalLogins().EmailVouchedBy("Test", login =>
            Vouched(login) is { } email && email.EndsWith("@example.org", StringComparison.Ordinal) ? email : null)), services: TestProviderAdded);

        Assert.Empty(await VerifiedOfAsync(narrowed, subject));
    }

    [Fact]
    public async Task A_late_or_same_moment_answer_never_restores_what_the_provider_since_withdrew()
    {
        var db = await DatabaseAsync();
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var time = new SetTime(start);
        await using var app = await HostAsync(db, Vouching, services: s =>
        {
            TestProviderAdded(s);
            s.AddSingleton<TimeProvider>(time);
        });
        var (key, address) = (Guid.NewGuid().ToString("N"), Address());
        var subject = await NewAccountAsync(app, key, $"Ada|{address}|true");

        // Each browser is sent to the provider, and comes back when the test says: its ticket issued at the first.
        async Task<Func<Task>> ChallengedAsync(string said)
        {
            var http = ExternalClient(app, key, said);
            using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", "Test"), ("ReturnUrl", "/"));
            var back = challenged.Headers.Location!.ToString().TrimStart('/');
            return async () =>
            {
                using var answered = await http.GetAsync(back, Ct);
                http.Dispose();
            };
        }

        time.Now = start.AddSeconds(10);
        var verifiedSame = await ChallengedAsync($"Ada|{address}|true");
        var unverifiedSame = await ChallengedAsync($"Ada|{address}|false");
        await unverifiedSame();
        await verifiedSame();
        var tieOneWay = await VerifiedOfAsync(app, subject);

        time.Now = start.AddSeconds(20);
        var verifiedThen = await ChallengedAsync($"Ada|{address}|true");
        var unverifiedThen = await ChallengedAsync($"Ada|{address}|false");
        await verifiedThen();
        await unverifiedThen();
        var tieOtherWay = await VerifiedOfAsync(app, subject);

        time.Now = start.AddSeconds(30);
        var older = await ChallengedAsync($"Ada|{address}|true");
        time.Now = start.AddSeconds(40);
        var newer = await ChallengedAsync($"Ada|{address}|false");
        await newer();
        await older();
        var late = await VerifiedOfAsync(app, subject);

        time.Now = start.AddSeconds(50);
        await (await ChallengedAsync($"Ada|{address}|true"))();

        Assert.Empty(tieOneWay);
        Assert.Empty(tieOtherWay);
        Assert.Empty(late);
        Assert.Equal([address.ToUpperInvariant()], await VerifiedOfAsync(app, subject));
    }

    [Fact]
    public async Task An_answer_issued_before_its_login_was_attached_again_is_not_that_logins()
    {
        var db = await DatabaseAsync();
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var time = new SetTime(start);
        await using var app = await HostAsync(db, Vouching, services: s =>
        {
            TestProviderAdded(s);
            s.AddSingleton<TimeProvider>(time);
        });
        var (key, address) = (Guid.NewGuid().ToString("N"), Address());

        // One browser stops at "new here?" with the provider's word unverified; another makes the login an account's.
        using var pending = ExternalClient(app, key, $"Ada|{address}|false");
        using var asked = await ExternalAsync(pending);
        time.Now = start.AddSeconds(10);
        var holder = await NewAccountAsync(app, key, $"Ada|{address}|false");
        // A third is sent to the provider (verified) while the login is that account's, and comes back late.
        time.Now = start.AddSeconds(20);
        using var late = ExternalClient(app, key, $"Ada|{address}|true");
        using var challenged = await PostAsync(late, "Identity/Account/ExternalLogin", null, ("Provider", "Test"), ("ReturnUrl", "/"));
        // The login leaves that account, and the first browser makes it its own.
        await OwnerAsync(db, $"delete from identity.\"AspNetUserLogins\" where \"ProviderKey\" = '{key}'");
        time.Now = start.AddSeconds(30);
        using var made = await PostAsync(pending, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
        var subject = (await HolderOfAsync(app, key))!;
        using var back = await late.GetAsync(challenged.Headers.Location!.ToString().TrimStart('/'), Ct);

        Assert.NotEqual(holder, subject);
        Assert.Empty(await VerifiedOfAsync(app, subject));
    }

    [Fact]
    public async Task An_answer_held_across_an_attachment_made_before_any_trust_is_not_that_logins()
    {
        var db = await DatabaseAsync();
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var time = new SetTime(start);
        Action<IServiceCollection> services = s =>
        {
            TestProviderAdded(s);
            s.AddSingleton<TimeProvider>(time);
        };
        var (key, address) = (Guid.NewGuid().ToString("N"), Address());
        string subject, back, ticket;
        await using (var untrusting = await HostAsync(db, m => Codes(m.ExternalLogins()), services: services))
        {
            // One browser is sent to the provider (verified), and comes back only once the app trusts it.
            using var held = ExternalClient(untrusting, key, $"Ada|{address}|true");
            using var challenged = await PostAsync(held, "Identity/Account/ExternalLogin", null, ("Provider", "Test"), ("ReturnUrl", "/"));
            back = challenged.Headers.Location!.ToString().TrimStart('/');
            ticket = string.Join("; ", challenged.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]));
            time.Now = start.AddSeconds(10);
            subject = await NewAccountAsync(untrusting, key, $"Ada|{address}|false");
        }
        await using var trusting = await HostAsync(db, Vouching, services: services);
        using var late = Client(trusting);
        using var request = new HttpRequestMessage(HttpMethod.Get, back);
        request.Headers.Add("Cookie", ticket);
        using var answered = await late.SendAsync(request, Ct);

        Assert.Equal("/", answered.Headers.Location?.ToString());
        Assert.Empty(await VerifiedOfAsync(trusting, subject));
    }

    [Fact]
    public async Task An_answer_in_the_same_second_as_its_logins_attachment_that_disagrees_vouches_for_nothing()
    {
        var db = await DatabaseAsync();
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var time = new SetTime(start.AddMilliseconds(200));
        await using var app = await HostAsync(db, Vouching, services: s =>
        {
            TestProviderAdded(s);
            s.AddSingleton<TimeProvider>(time);
        });
        var (key, address) = (Guid.NewGuid().ToString("N"), Address());

        var subject = await NewAccountAsync(app, key, $"Ada|{address}|true");
        var attached = await VerifiedOfAsync(app, subject);
        time.Now = start.AddMilliseconds(800);
        await SignInWithAsync(app, key, $"Ada|{address}|false");

        Assert.Equal([address.ToUpperInvariant()], attached);
        Assert.Empty(await VerifiedOfAsync(app, subject));
    }

    [Fact]
    public async Task A_large_answer_still_links_and_one_too_large_to_keep_vouches_for_nothing()
    {
        var db = await DatabaseAsync();
        var time = new ShiftedTime();
        await using var app = await HostAsync(db, Vouching, services: s =>
        {
            TestProviderAdded(s);
            s.AddSingleton<TimeProvider>(time);
        });
        var (fits, address) = (Guid.NewGuid().ToString("N"), Address());
        var (over, another) = (Guid.NewGuid().ToString("N"), Address());

        // Too large for the pending login's one cookie, under what's kept: linked, then vouched once a sign-in brings it.
        var large = await NewAccountAsync(app, fits, $"Ada|{address}|true|pad:30");
        var linked = await VerifiedOfAsync(app, large);
        // Past what's kept at all.
        var tooLarge = await NewAccountAsync(app, over, $"Ada|{another}|true|pad:200");
        time.Shift += TimeSpan.FromSeconds(2);
        await SignInWithAsync(app, fits, $"Ada|{address}|true|pad:30");
        await SignInWithAsync(app, over, $"Ada|{another}|true|pad:200");

        Assert.Empty(linked);
        Assert.Equal([address.ToUpperInvariant()], await VerifiedOfAsync(app, large));
        Assert.Empty(await VerifiedOfAsync(app, tooLarge));
    }

    [Fact]
    public async Task Trusting_a_provider_no_sign_in_page_offers_refuses_the_Hosts_start()
    {
        var db = await DatabaseAsync();
        (Action<SignInMethods> Methods, Action<IServiceCollection> Services)[] wrong =
        [
            (m => Codes(m.ExternalLogins().EmailVouchedBy("Nope", Vouched)), TestProviderAdded),
            (m => Codes(m.EmailVouchedBy("Test", Vouched)), TestProviderAdded),
            (m => Codes(m.ExternalLogins().EmailVouchedBy("Hidden", Vouched)), s =>
            {
                TestProviderAdded(s);
                s.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestProvider>("Hidden", displayName: null, _ => { });
            }),
        ];

        for (var i = 0; i < wrong.Length; i++)
        {
            var refused = await Record.ExceptionAsync(() => HostAsync(db, wrong[i].Methods, services: wrong[i].Services));
            Assert.True(refused is InvalidOperationException { Message: var message } && message.Contains("EmailVouchedBy", StringComparison.Ordinal)
                && message.Contains("Fix:", StringComparison.Ordinal), $"{i}: {refused}");
        }
        Assert.Throws<ArgumentException>(() => SignInMethodsOf(m => m.EmailVouchedBy("Test", Vouched).EmailVouchedBy("Test", Vouched)));
    }

    [Fact]
    public async Task A_scheme_added_where_no_external_logins_are_declared_refuses_the_Hosts_start()
    {
        var db = await DatabaseAsync();

        var refused = await Record.ExceptionAsync(() => HostAsync(db, m => Codes(m), services: TestProviderAdded));
        await using var declared = await HostAsync(db, m => Codes(m.ExternalLogins()), services: TestProviderAdded);

        Assert.StartsWith("The Host adds the external sign-in scheme Test and the Host's sign-in declares no external logins",
            Assert.IsType<InvalidOperationException>(refused).Message, StringComparison.Ordinal);
        Assert.Contains("Fix: declare them where the Host composes sign-in, builder.AddLeveeHost(host => host.Identity(o => o.SignIn.ExternalLogins(), auth => auth.Add<YourScheme>(<YourOptions>)))", refused.Message, StringComparison.Ordinal);
    }

    private static SignInMethods SignInMethodsOf(Action<SignInMethods> declare)
    {
        var options = new LeveeIdentityOptions();
        declare(options.SignIn);
        return options.SignIn;
    }
}
