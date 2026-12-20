using System.Net;
using System.Reflection;
using System.Web;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A code's hours and keys across a Host's visitors and replicas: a visitor told of its own count without losing the code it has,
/// never anything of an address's; a key another ring sealed said in the log; codes issued by an earlier release beside this one;
/// and a Host refused on a sign-in store its Tool hasn't migrated.
/// </summary>
public sealed partial class IdentityHostTests
{
    private const string VisitorCapped = "No new code was sent";

    /// <summary>Each request from the visitor its <c>X-Test-Visitor</c> names, as a browser at that address is.</summary>
    private static void Visitors(WebApplication app) => app.Use((http, next) =>
    {
        if (http.Request.Headers["X-Test-Visitor"] is [{ } visitor])
        {
            http.Connection.RemoteIpAddress = IPAddress.Parse(visitor);
        }
        return next(http);
    });

    private static HttpClient VisitorClient(WebApplication app, string visitor)
    {
        var http = Client(app);
        http.DefaultRequestHeaders.Add("X-Test-Visitor", visitor);
        return http;
    }

    private static string FlowOf(HttpResponseMessage sent) => HttpUtility.ParseQueryString(At(sent).Query)[CodeFlow.Field]!;

    private static async Task<HttpResponseMessage> SendAgainAsync(HttpClient http, string address, string flow) =>
        await PostAsync(http, "Identity/Account/Code", "Send", ("Via", "email"), ("Address", address), ("ReturnUrl", "/"), (CodeFlow.Field, flow));

    [Fact]
    public async Task A_visitor_past_its_hours_codes_is_told_so_and_keeps_the_code_it_was_sent()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => { Codes(m); m.CodesPerClientPerHour = 2; }, front: Visitors);
        using var http = VisitorClient(app, "198.51.100.1");
        var address = Address();

        using var sent = await SendCodeAsync(http, address);
        using var again = await SendAgainAsync(http, address, FlowOf(sent));
        var (flow, code) = (FlowOf(again), Outbox.Last(address));
        using var capped = await SendAgainAsync(http, address, flow);
        using var entered = await PostAsync(http, "Identity/Account/Code", "Verify", ("Code", code), (CodeFlow.Field, flow));
        using var fresh = await SendCodeAsync(http, Address());

        Assert.Equal(HttpStatusCode.OK, capped.StatusCode);
        Assert.Contains(VisitorCapped, await TextAsync(capped), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, entered.StatusCode);
        Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
        Assert.Contains(VisitorCapped, await TextAsync(fresh), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_visitor_past_its_hours_codes_is_told_so_by_a_passwords_second_factor_and_by_registering_and_no_registration_waits()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => { Codes(m.Passwords(secondFactor: true)); m.CodesPerAddressPerHour = 1; m.CodesPerClientPerHour = 1; },
            front: Visitors);
        var (_, address) = await SecondFactoredAsync(app, "vic");
        var registering = Address();

        using (var first = VisitorClient(app, "198.51.100.20"))
        {
            using var asked = await PasswordAtAsync(first, "vic", "Correct-horse-5");
            Assert.Equal("/Identity/Account/Code", At(asked).AbsolutePath);
        }
        using var again = await PasswordAtAsync(VisitorClient(app, "198.51.100.20"), "vic", "Correct-horse-5");
        using (var other = VisitorClient(app, "198.51.100.21"))
        {
            await SendCodeAsync(other, Address());
        }
        using var registered = await PostAsync(VisitorClient(app, "198.51.100.21"), "Identity/Account/Register", "Password", ("Name", registering),
            ("Password", "Correct-horse-5"), ("ReturnUrl", "/"));

        // An address at its own hour's codes, asked for by a visitor under its own: answered as a code sent, its registration kept.
        using var addressCapped = await PasswordAtAsync(VisitorClient(app, "198.51.100.22"), "vic", "Correct-horse-5");
        using (var other = VisitorClient(app, "198.51.100.23"))
        {
            await PostAsync(other, "Identity/Account/Register", "Password", ("Name", registering), ("Password", "Correct-horse-5"), ("ReturnUrl", "/"));
        }
        using var registeredCapped = await PostAsync(VisitorClient(app, "198.51.100.24"), "Identity/Account/Register", "Password", ("Name", registering),
            ("Password", "Correct-horse-5"), ("ReturnUrl", "/"));

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Contains("No code was sent", await TextAsync(again), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
        Assert.Contains("No code was sent", await TextAsync(registered), StringComparison.Ordinal);
        Assert.Equal("/Identity/Account/Code", At(addressCapped).AbsolutePath);
        Assert.Equal("/Identity/Account/Code", At(registeredCapped).AbsolutePath);
        Assert.Equal(2L, await CountAsync(db, "select count(*) from identity.levee_registrations"));
    }

    [Fact]
    public async Task When_a_visitor_is_told_of_its_hours_codes_says_nothing_of_the_addresses_it_asked_for()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await HostAsync(db, m => { Codes(m); m.CodesPerAddressPerHour = 1; m.CodesPerClientPerHour = 3; }, front: Visitors,
            services: s =>
            {
                s.AddSingleton<TimeProvider>(clock);
                NoHostedSweep(s);
            });
        var capped = Address();
        using (var other = VisitorClient(app, "198.51.100.10"))
        {
            await SendCodeAsync(other, capped);
        }
        // A code a 0.19 Host sent the visitor, recorded as it records one: its request isn't, so it's no request of this hour's.
        await OwnerAsync(db, $"""
            insert into identity.levee_sign_in_codes (id, address, purpose, client, key, hash, created_at, expires_at)
            values (gen_random_uuid(), '{Address()}', 'email:sign-in', '198.51.100.11', '\x00', '\x00', '{clock.GetUtcNow():O}', '{clock.GetUtcNow():O}')
            """);

        async Task<int> ToldAtAsync(string visitor, Func<string> address)
        {
            using var http = VisitorClient(app, visitor);
            for (var request = 1; request <= 5; request++)
            {
                using var sent = await SendCodeAsync(http, address());
                if (sent.StatusCode == HttpStatusCode.OK && (await TextAsync(sent)).Contains(VisitorCapped, StringComparison.Ordinal))
                {
                    return request;
                }
            }
            return 0;
        }

        // Every request to an address already at its hour's codes, or every one to an address with none yet.
        var toCapped = await ToldAtAsync("198.51.100.11", () => capped);
        var toFresh = await ToldAtAsync("198.51.100.12", Address);
        // The hour over, the visitor is sent codes again.
        clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
        using var later = await SendCodeAsync(VisitorClient(app, "198.51.100.12"), Address());

        Assert.Equal((4, 4), (toCapped, toFresh));
        Assert.Equal(HttpStatusCode.Redirect, later.StatusCode);
    }

    private NpgsqlDataSource IdentityRole(Database db) =>
        NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(db.Owner) { Username = "identity", Password = "identity" }.ConnectionString);

    [Fact]
    public async Task A_code_whose_key_another_key_ring_sealed_signs_no_one_in_and_says_why_in_the_log()
    {
        var db = await DatabaseAsync();
        await using var identity = IdentityRole(db);
        var logs = new EventLogs();
        using var logging = LoggerFactory.Create(l => l.AddProvider(logs));
        var issuing = new SignInCodeStore(identity, new EphemeralDataProtectionProvider(), TimeProvider.System, logging.CreateLogger<SignInCodeStore>());
        var elsewhere = new SignInCodeStore(identity, new EphemeralDataProtectionProvider(), TimeProvider.System, logging.CreateLogger<SignInCodeStore>());
        var address = Address();

        var issued = (await issuing.IssueAsync(CodeChannel.Email, address, CodePurpose.SignIn, null, 5, 20, Ct)).Code!;
        var tried = await elsewhere.RedeemAsync(issued.Challenge, CodeChannel.Email, address, CodePurpose.SignIn, issued.Code.Code, Ct);
        var said = logs.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).ToList();
        var opened = await issuing.RedeemAsync(issued.Challenge, CodeChannel.Email, address, CodePurpose.SignIn, issued.Code.Code, Ct);

        Assert.Equal(Redeemed.NoLiveCode, tried);
        var warning = Assert.Single(said);
        Assert.Contains("SetApplicationName", warning, StringComparison.Ordinal);
        Assert.Contains("Fix:", warning, StringComparison.Ordinal);
        Assert.DoesNotContain(address, warning, StringComparison.Ordinal);
        Assert.DoesNotContain(issued.Code.Code, warning, StringComparison.Ordinal);
        // The Host that sealed it still opens it: the other's try was counted, nothing spent.
        Assert.Equal(Redeemed.Yes, opened);
    }

    public enum Issuer
    {
        /// <summary>0.19.1 or this release: stamped after the address's last code for the purpose.</summary>
        Current,

        /// <summary>0.19.0, its clock a minute behind: stamped with its own clock's time.</summary>
        OldBehind,

        /// <summary>0.19.0, its clock a minute ahead.</summary>
        OldAhead,

        /// <summary>0.19.0, stamping the very microsecond the code before it was stamped.</summary>
        OldSame,
    }

    [Theory]
    // The one live code is the last issued...
    [InlineData(Issuer.Current, Issuer.OldAhead, false, true)]
    [InlineData(Issuer.OldBehind, Issuer.Current, false, true)]
    [InlineData(Issuer.OldAhead, Issuer.Current, false, true)]
    // ...but where a 0.19.0 Host's clock puts its code behind the one before (that one stays live), or at its very stamp (both are).
    [InlineData(Issuer.Current, Issuer.OldBehind, true, false)]
    [InlineData(Issuer.Current, Issuer.OldSame, true, true)]
    public async Task Codes_issued_beside_a_019_Host_are_honored_by_both_as_the_rollout_note_says(Issuer earlier, Issuer later, bool earlierLive, bool laterLive)
    {
        var db = await DatabaseAsync();
        await using var identity = IdentityRole(db);
        var keys = new EphemeralDataProtectionProvider();
        var now = DateTimeOffset.UtcNow;
        SignInCodeStore At(TimeSpan skew) => new(identity, keys, new FakeTimeProvider(now + skew), NullLogger<SignInCodeStore>.Instance);
        var skews = new Dictionary<Issuer, TimeSpan> { [Issuer.Current] = TimeSpan.Zero, [Issuer.OldBehind] = TimeSpan.FromMinutes(-1), [Issuer.OldAhead] = TimeSpan.FromMinutes(1) };

        async Task<IssuedCode> IssueAsync(string address, Issuer by, DateTimeOffset? before)
        {
            var issued = (await At(skews.GetValueOrDefault(by)).IssueAsync(CodeChannel.Email, address, CodePurpose.SignIn, null, 50, 50, Ct)).Code!;
            // 0.19.0 writes the same row, stamped as its own clock reads.
            if (by != Issuer.Current)
            {
                var stamp = by == Issuer.OldSame ? before!.Value : now + skews[by];
                await OwnerAsync(db, $"update identity.levee_sign_in_codes set created_at = '{stamp:O}' where id = '{issued.Challenge}'");
            }
            return issued;
        }

        async Task<DateTimeOffset> StampAsync(Guid id)
        {
            await using var read = identity.CreateCommand("select created_at from identity.levee_sign_in_codes where id = $1");
            read.Parameters.Add(new() { Value = id });
            await using var row = await read.ExecuteReaderAsync(Ct);
            await row.ReadAsync(Ct);
            return row.GetFieldValue<DateTimeOffset>(0);
        }

        // Each Host's tries on rows of their own, so one's spending never answers the other's.
        foreach (var redeemer in new[] { TimeSpan.FromSeconds(2), skews.GetValueOrDefault(earlier == Issuer.Current ? later : earlier) + TimeSpan.FromSeconds(2) })
        {
            var address = Address();
            var first = await IssueAsync(address, earlier, null);
            var second = await IssueAsync(address, later, await StampAsync(first.Challenge));
            var host = At(redeemer);
            var laterTried = await host.RedeemAsync(second.Challenge, CodeChannel.Email, address, CodePurpose.SignIn, second.Code.Code, Ct);
            var earlierTried = await host.RedeemAsync(first.Challenge, CodeChannel.Email, address, CodePurpose.SignIn, first.Code.Code, Ct);

            Assert.Equal((earlierLive, laterLive), (earlierTried == Redeemed.Yes, laterTried == Redeemed.Yes));
        }
    }

    [Fact]
    public async Task A_Host_on_a_sign_in_store_missing_its_last_migration_refuses_to_start_and_one_on_a_newer_store_starts()
    {
        var unmigrated = await DatabaseAsync();
        // As the store is where the Tool stopped one migration short: its tables there, the last one's constraints not.
        await OwnerAsync(unmigrated, """
            alter table identity.levee_sign_in_challenges drop constraint levee_sign_in_challenges_attempts,
              drop constraint levee_sign_in_challenges_verified, drop constraint levee_sign_in_challenges_redeemed;
            delete from identity.levee_identity_users_migrations where "MigrationId" = '20261220000000_ChallengeLifecycle';
            """);
        var newer = await DatabaseAsync();
        // A later release's: more than this one knows of, what it needs still there.
        await OwnerAsync(newer, """
            create table identity.levee_later (id int primary key);
            alter table identity.levee_sign_in_codes add column later text;
            alter table identity.levee_sign_in_challenges add constraint levee_later check (attempts < 1000);
            """);

        var refused = await Record.ExceptionAsync(() => HostAsync(unmigrated));
        await using var started = await HostAsync(newer);
        var unreached = await Record.ExceptionAsync(() => HostAsync(newer, settings: new Dictionary<string, string?> { ["Postgres:Logins:identity:Password"] = "wrong" }));

        Assert.Contains("20261220000000_ChallengeLifecycle", (refused as InvalidOperationException)?.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: run the Tool", refused!.Message, StringComparison.Ordinal);
        Assert.Contains("Sign-in's store couldn't be checked", (unreached as InvalidOperationException)?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_sign_in_store_check_names_each_contexts_newest_migration()
    {
        foreach (var (context, migration, _, _) in SignInStoreAtStart.Newest)
        {
            var newest = typeof(SignInStoreAtStart).Assembly.GetTypes()
                .Where(t => t.GetCustomAttribute<DbContextAttribute>()?.ContextType == context)
                .Select(t => t.GetCustomAttribute<MigrationAttribute>()?.Id).OfType<string>().Max(StringComparer.Ordinal);
            Assert.Equal(newest, migration);
        }
        Assert.Equal(2, SignInStoreAtStart.Newest.Select(n => n.Context).Distinct().Count());
    }
}
