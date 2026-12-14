using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web.Tests;

/// <summary>A session 0.14.0 kept whole in its cookie, or in the app's ticket store, moved into this release's store as it's read.</summary>
public sealed partial class SignInTests
{
    /// <summary>An app's ticket store, as 0.14.0's cookie kept its tickets in, holding what the fixture's did.</summary>
    private sealed class Tickets(IReadOnlyDictionary<string, string> kept) : ITicketStore
    {
        private readonly ConcurrentDictionary<string, byte[]> _kept = new(kept.ToDictionary(k => k.Key, k => Convert.FromBase64String(k.Value)));

        public Task<string> StoreAsync(AuthenticationTicket ticket) => throw new InvalidOperationException("This release keeps no ticket here.");

        public Task RenewAsync(string key, AuthenticationTicket ticket) => throw new InvalidOperationException("This release keeps no ticket here.");

        public Task<AuthenticationTicket?> RetrieveAsync(string key) => Task.FromResult(_kept.TryGetValue(key, out var t) ? TicketSerializer.Default.Deserialize(t) : null);

        public Task RemoveAsync(string key) => Task.CompletedTask;
    }

    /// <summary>A web reading the fixture's sessions as 0.14.0 kept them (<paramref name="kept"/>: whole, or in the ticket store), its key ring 0.14.0's.</summary>
    private async Task<Func<string, string>> EarlierAsync(string kept, DirectoryInfo keys)
    {
        var fixtures = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.14.0");
        foreach (var key in Directory.GetFiles(Path.Combine(fixtures, "keys")))
        {
            File.Copy(key, Path.Combine(keys.FullName, Path.GetFileName(key)), overwrite: true);
        }
        await WebAsync(services: s =>
        {
            s.AddDataProtection().SetApplicationName("Levee.Web.Tests.SignIn").PersistKeysToFileSystem(keys);
            if (kept == "stored")
            {
                var stored = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(fixtures, kept, "tickets.json")))!;
                s.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, o => o.SessionStore = new Tickets(stored));
            }
        });
        return name => File.ReadAllText(Path.Combine(fixtures, kept, name + ".txt"));
    }

    private static string CookieName(string cookie) => cookie[..cookie.IndexOf('=', StringComparison.Ordinal)];

    [Theory]
    [InlineData("whole")]
    [InlineData("jti")]
    [InlineData("stored")]
    public async Task A_0_14_0_session_whose_provider_sends_no_sid_moves_in_once_and_another_sign_in_stays_its_own(string kept)
    {
        var keys = Directory.CreateTempSubdirectory("levee-0.14.0-keys-");
        try
        {
            var cookie = await EarlierAsync(kept, keys);

            using var signedIn = await SendAsync("/me", cookie("signed-in"), htmx: true);
            using var renewed = await SendAsync("/me", cookie("renewed"), htmx: true);
            using var twin = await SendAsync("/me", cookie("twin"), htmx: true);
            using var twinClaim = await SendAsync("/me", cookie("twin-claim"), htmx: true);
            using var independent = await SendAsync("/me", cookie("independent"), htmx: true);

            Assert.Equal("ada", await signedIn.Content.ReadAsStringAsync(Ct));
            // A sign-in a second later, or the same instant with a claim of its own: a session of its own.
            foreach (var own in new[] { twinClaim, independent })
            {
                Assert.Equal("ada", await own.Content.ReadAsStringAsync(Ct));
                Assert.NotEqual(CookieName(Kept(signedIn)), CookieName(Kept(own)));
            }
            if (kept is "stored" or "jti")
            {
                // What names the sign-in alone (the ticket store's key, its identity token's id) is the session's however 0.14.0
                // renewed it, and no other's.
                Assert.Equal("ada", await renewed.Content.ReadAsStringAsync(Ct));
                Assert.Equal(CookieName(Kept(signedIn)), CookieName(Kept(renewed)));
                Assert.Equal("ada", await twin.Content.ReadAsStringAsync(Ct));
                Assert.NotEqual(CookieName(Kept(signedIn)), CookieName(Kept(twin)));
            }
            else
            {
                // Nothing names the sign-in alone, and these carry tokens the import wasn't made with: never given its tokens,
                // signed in afresh.
                Assert.All(new[] { renewed, twin }, r => Assert.Equal(System.Net.HttpStatusCode.Unauthorized, r.StatusCode));
                Assert.All(new[] { renewed, twin }, r => Assert.DoesNotContain(r.Headers.TryGetValues("Set-Cookie", out var set) ? set : [],
                    c => c.StartsWith(".Levee.Session.", StringComparison.Ordinal) && !c.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase)));
            }
        }
        finally
        {
            keys.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_0_14_0_session_renewed_by_0_14_0_before_it_moved_in_moves_in_as_renewed()
    {
        var keys = Directory.CreateTempSubdirectory("levee-0.14.0-keys-");
        try
        {
            var cookie = await EarlierAsync("whole", keys);

            using var renewed = await SendAsync("/me", cookie("renewed"));
            using var after = await SendAsync("/anyone", Kept(renewed));

            Assert.Equal("ada", await renewed.Content.ReadAsStringAsync(Ct));
            // The renewal's own token, as 0.14.0 refreshed it.
            Assert.Equal("next-access", await after.Content.ReadAsStringAsync(Ct));
        }
        finally
        {
            keys.Delete(recursive: true);
        }
    }
}
