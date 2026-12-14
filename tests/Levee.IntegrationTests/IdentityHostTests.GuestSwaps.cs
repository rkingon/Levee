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
/// Another guest swapped onto a browser (a native app's handoff, a guest's link) writes only over the revision of the
/// browser's own guest it first read: a move of that guest begun after (under way, abandoned or done since) makes it ask to
/// try again, spending nothing, the browser's guest as it was; one begun after the move goes on.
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

    /// <summary>Whether the incoming guest's proof, or its link, is as it was before the swap: unspent, or unused.</summary>
    private static async Task<bool> UnusedAsync(Database db, string incoming, bool byLink) =>
        await CountAsync(db, $"select count(*) from identity.levee_guests where subject = '{incoming}' and {(byLink ? "used_at is null" : "handoff_hash is not null")}") == 1;

    /// <summary>
    /// A swap that read the browser's guest, held there while a sign-in carrying that guest reaches its last step and the app
    /// refuses its move, then goes on: it writes nothing, its proof or link unspent, the browser's cookie the guest's as the
    /// refusal left it; asked again, begun after the refusal, it swaps.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_swap_begun_before_a_move_of_the_browsers_guest_that_was_refused_meanwhile_writes_nothing_and_one_begun_after_swaps(bool byLink)
    {
        var db = await DatabaseAsync();
        await NativeAsync(db);
        var lookups = new UserLookups();
        await using var app = await HostAsync(db, m => Guests(m.Passwords()), services: s => s.AddSingleton(lookups).AddScoped<UserManager<IdentityUser>, HeldUsers>());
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
        lookups.Arm(incoming);
        Outbox.RefusingWork[subject] = true;

        try
        {
            // Past the page's first read of the browser's guest; then a sign-in carrying it ends, its move refused.
            var swapping = SwapAsync();
            await lookups.Gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            using var refused = await MovedAsync(http,
                await PostAsync(http, "Identity/Account/Login", "Password", ("Name", email), ("Password", password), ("ReturnUrl", For("web"))));
            Assert.Equal("access_denied", ClientError(refused));
            lookups.Gate.Released.SetResult();
            using var unswapped = await swapping;
            Assert.Contains("couldn't be kept just now", await TextAsync(unswapped), StringComparison.Ordinal);
            Assert.All(AppCookies(app, unswapped), s => Assert.Equal(subject, s));
            Assert.True(await UnusedAsync(db, incoming, byLink));
        }
        finally
        {
            lookups.Gate.Released.TrySetResult();
            Outbox.RefusingWork.TryRemove(subject, out _);
        }
        await StillTheGuestAsync(app, http, guest, subject);
        using var swapped = await SwapAsync();

        Assert.Equal(HttpStatusCode.Redirect, swapped.StatusCode);
        Assert.Equal(new string?[] { incoming }, AppCookies(app, swapped));
        Assert.False(await UnusedAsync(db, incoming, byLink));
        Assert.Equal(["abandoned"], await MovesAsync(app, subject));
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


}
