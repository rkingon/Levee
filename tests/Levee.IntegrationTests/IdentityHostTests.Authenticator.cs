using System.Net;
using System.Security.Cryptography;
using System.Web;
using System.Text.Json;
using Examples.Host;
using Levee.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>
/// A password's second factor by an Identity token provider (an authenticator app): asked only of an account that enrolled it,
/// through the account-bound challenge a code's flow has, its tries, lockout and single use; enrolled on the app's own page.
/// </summary>
public sealed partial class IdentityHostTests
{
    private const string Authenticator = "authenticator app";

    private static SignInMethods ByAuthenticator(SignInMethods m) => m.Passwords(secondFactor: true).SecondFactorBy(TokenOptions.DefaultAuthenticatorProvider);

    private static readonly AuthorizeAttribute SignedInHere = new() { AuthenticationSchemes = IdentityConstants.ApplicationScheme };

    /// <summary>docs/Examples' enrollment page, as written, mapped where a Host maps its own.</summary>
    private static void Enrolling(WebApplication app)
    {
        app.MapGet("/test/signed-in", () => Results.Ok()).RequireAuthorization(SignedInHere);
        app.MapAuthenticatorEnrollment("/test/authenticator");
    }

    private static void Enrollments(IServiceCollection services) => services.AddScoped<AuthenticatorEnrollment>();

    /// <summary>The page's GET: what it shows (null for none), the token its confirmation carries, and whether a cache may keep it.</summary>
    private static async Task<(string? Key, string? Uri, string? Token, bool Kept)> ShownAsync(HttpClient http)
    {
        using var shown = await http.GetAsync("test/authenticator", Ct);
        var kept = shown.Headers.CacheControl?.NoStore != true;
        if (shown.StatusCode != HttpStatusCode.OK)
        {
            return (null, null, null, kept);
        }
        using var body = JsonDocument.Parse(await shown.Content.ReadAsStringAsync(Ct));
        return (body.RootElement.GetProperty("key").GetString(), body.RootElement.GetProperty("uri").GetString(), body.RootElement.GetProperty("requestToken").GetString(), kept);
    }

    /// <summary>The page's confirmation, posted as its form posts it: the code, with the page's antiforgery token unless it's null.</summary>
    private static async Task<HttpResponseMessage> ConfirmAsync(HttpClient http, string? token, string code)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "test/authenticator") { Content = new FormUrlEncodedContent([KeyValuePair.Create("code", code)]) };
        if (token is not null)
        {
            request.Headers.Add("RequestVerificationToken", token);
        }
        return await http.SendAsync(request, Ct);
    }

    private static string Totp(string key)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = string.Concat(key.ToUpperInvariant().Where(alphabet.Contains).Select(c => Convert.ToString(alphabet.IndexOf(c), 2).PadLeft(5, '0')));
        var secret = Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
        var step = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(step, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        // What RFC 6238 and every authenticator app compute; nothing here is protected by it.
#pragma warning disable CA5350
        var hash = HMACSHA1.HashData(secret, step);
#pragma warning restore CA5350
        var at = hash[^1] & 0xf;
        var value = (hash[at] & 0x7f) << 24 | hash[at + 1] << 16 | hash[at + 2] << 8 | hash[at + 3];
        return (value % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>An account the app provisioned: its password, and its authenticator's key, set up unless <paramref name="enrolled"/> is false.</summary>
    private static async Task<(string Id, string Key)> ProvisionedAsync(WebApplication app, string name, string password, bool enrolled = true, string? email = null)
    {
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var user = new IdentityUser { UserName = name, Email = email, EmailConfirmed = email is not null };
        Assert.True((await users.CreateAsync(user, password)).Succeeded);
        var key = users.GenerateNewAuthenticatorKey();
        await ((IUserAuthenticatorKeyStore<IdentityUser>)scope.ServiceProvider.GetRequiredService<IUserStore<IdentityUser>>()).SetAuthenticatorKeyAsync(user, key, Ct);
        Assert.True((await users.UpdateAsync(user)).Succeeded);
        if (enrolled)
        {
            Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);
        }
        return (user.Id, key);
    }

    private static async Task<HttpResponseMessage> PasswordAtAsync(HttpClient http, string name, string password, string returnUrl = "/") =>
        await PostAsync(http, "Identity/Account/Login", "Password", ("Name", name), ("Password", password), ("ReturnUrl", returnUrl));

    private static async Task<HttpResponseMessage> EnterAsync(HttpClient http, string code) =>
        await PostAsync(http, "Identity/Account/Code", "Verify", ("Code", code));

    private static async Task MoveStampAsync(WebApplication app, string id)
    {
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        Assert.True((await users.UpdateSecurityStampAsync((await users.FindByIdAsync(id))!)).Succeeded);
    }

    [Fact]
    public async Task A_person_who_set_up_an_authenticator_signs_in_with_their_password_and_its_code_and_one_who_hasnt_with_an_email_code()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m =>
        {
            Codes(ByAuthenticator(m));
            Decided(m);
        }, services: Enrollments, map: Enrolling);
        using var http = Client(app);
        var address = Address();

        // Registered as the page makes one: the password, then the code to the address.
        using var registered = await PostAsync(http, "Identity/Account/Register", "Password", ("Name", address), ("Password", "Correct-horse-5"), ("ReturnUrl", "/"));
        using var confirmed = await VerifyAsync(http, address);
        var id = await AccountOfAsync(app, address);
        // Not set up yet: the password is followed by an email code, as before.
        using (var before = Client(app))
        {
            using var asked = await PasswordAtAsync(before, address, "Correct-horse-5");
            Assert.Equal("/Identity/Account/Code", At(asked).AbsolutePath);
            Assert.DoesNotContain(Authenticator, await before.GetStringAsync(At(asked).PathAndQuery.TrimStart('/'), Ct), StringComparison.Ordinal);
        }
        // The app's page: the key shown, the same again for a page left half-way, a wrong first code refused, the right one sets it up.
        var (key, uri, token, kept) = await ShownAsync(http);
        var again = await ShownAsync(http);
        using var unforged = await ConfirmAsync(http, null, Totp(key!));
        using var wrongFirst = await ConfirmAsync(http, token, "not-a-code");
        using var setUp = await ConfirmAsync(http, token, Totp(key!));
        // Setting it up moved the stamp: this browser's sign-in ended with every other.
        using var ended = await http.GetAsync("test/signed-in", Ct);

        var sent = Outbox.Codes[address].Count;
        var authorization = Authorization.New();
        using var first = await http.GetAsync(authorization.Url, Ct);
        var back = HttpUtility.ParseQueryString(At(first).Query)["ReturnUrl"]!;
        using var password = await PasswordAtAsync(http, address, "Correct-horse-5", back);
        var asking = await http.GetStringAsync(At(password).PathAndQuery.TrimStart('/'), Ct);
        using var wrong = await EnterAsync(http, "not-a-code");
        using var right = await EnterAsync(http, Totp(key!));
        using var coded = await http.GetAsync(right.Headers.Location!.ToString().TrimStart('/'), Ct);
        // Signed in with it, the key is never shown again, nor set up afresh.
        using var signedIn = await http.GetAsync("test/signed-in", Ct);
        var shownAgain = await ShownAsync(http);
        using var setUpAgain = await ConfirmAsync(http, token, Totp(key!));

        Assert.Equal(HttpStatusCode.Redirect, confirmed.StatusCode);
        Assert.Equal(key, again.Key);
        // Labelled with the address the person knows, not the account's id; a key no cache keeps; a post without the page's token refused.
        Assert.Equal($"otpauth://totp/Examples:{address}?secret={key}&issuer=Examples&digits=6", System.Uri.UnescapeDataString(uri!));
        Assert.DoesNotContain(id, uri!, StringComparison.Ordinal);
        Assert.False(kept);
        Assert.Equal(HttpStatusCode.BadRequest, unforged.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, wrongFirst.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, setUp.StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, ended.StatusCode);
        Assert.Equal("/Identity/Account/Code", At(password).AbsolutePath);
        Assert.Contains(Authenticator, WebUtility.HtmlDecode(asking), StringComparison.Ordinal);
        // Once set up, no email code: it would be a way round the authenticator.
        Assert.Equal(sent, Outbox.Codes[address].Count);
        Assert.Contains("That code isn't right.", await TextAsync(wrong), StringComparison.Ordinal);
        Assert.True((await RedeemAsync(http, authorization, coded)).TryGetProperty("access_token", out _));
        Assert.Equal("pwd+otp", LastAsked(id, "web").Method);
        Assert.Equal((HttpStatusCode.OK, null, HttpStatusCode.BadRequest), (signedIn.StatusCode, shownAgain.Key, setUpAgain.StatusCode));
    }

    [Fact]
    public async Task An_authenticators_challenge_never_counts_against_an_address_and_a_code_sent_before_it_became_the_second_factor_signs_no_one_in()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => { Codes(ByAuthenticator(m)); m.CodesPerAddressPerHour = 1; });
        var address = Address();
        // An adopted account, its id an email: its authenticator's challenges are never that address's codes.
        string key;
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var adopted = new IdentityUser { Id = address, UserName = "adopted" };
            Assert.True((await users.CreateAsync(adopted, "Correct-horse-5")).Succeeded);
            key = users.GenerateNewAuthenticatorKey();
            await ((IUserAuthenticatorKeyStore<IdentityUser>)scope.ServiceProvider.GetRequiredService<IUserStore<IdentityUser>>()).SetAuthenticatorKeyAsync(adopted, key, Ct);
            Assert.True((await users.UpdateAsync(adopted)).Succeeded);
            Assert.True((await users.SetTwoFactorEnabledAsync(adopted, true)).Succeeded);
        }
        using (var signingIn = Client(app))
        {
            await PasswordAtAsync(signingIn, "adopted", "Correct-horse-5");
        }
        using (var coding = Client(app))
        {
            await SendCodeAsync(coding, address);
        }
        // An account not yet set up is sent an email code; set up (as a deploy naming the provider finds it) before the code is
        // entered, the code is no way round its authenticator.
        var (id, _) = await ProvisionedAsync(app, "late", "Correct-horse-5", enrolled: false, email: Address());
        var late = (await FindAsync(app, id))!.Email!;
        using var http = Client(app);
        using var asked = await PasswordAtAsync(http, "late", "Correct-horse-5");
        await OwnerAsync(db, $"update identity.\"AspNetUsers\" set \"TwoFactorEnabled\" = true where \"Id\" = '{id}'");
        using var entered = await VerifyAsync(http, late);

        Assert.NotEqual("", Outbox.Last(address));
        Assert.Equal("/Identity/Account/Code", At(asked).AbsolutePath);
        Assert.Equal("/Identity/Account/Login", At(entered).AbsolutePath);
    }

    [Fact]
    public async Task With_no_code_declared_a_password_account_is_the_apps_to_provision_and_its_first_authenticator_set_up_after_another_sign_in()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m =>
        {
            ByAuthenticator(m).ExternalLogins();
            Decided(m);
        }, services: s => { TestProviderAdded(s); Enrollments(s); }, map: Enrolling);
        var key = Guid.NewGuid().ToString("N");
        using var http = ExternalClient(app, key, "Ada");

        // No account is made by a password here: it could never complete; and with nothing else to register by, no Register page.
        using var register = await http.GetAsync("Identity/Account/Register", Ct);
        using var registering = await PostAsync(http, "Identity/Account/Register", "Password", ("Name", "ada"), ("Password", "Correct-horse-5"), ("ReturnUrl", "/"));
        // Signed in by the provider, a new account; the app's own provisioning gives it a password.
        using var asked = await ExternalAsync(http);
        using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
        var id = (await HolderOfAsync(app, key))!;
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            Assert.True((await users.AddPasswordAsync((await users.FindByIdAsync(id))!, "Correct-horse-5")).Succeeded);
        }
        using (var unenrolled = Client(app))
        {
            using var refused = await PasswordAtAsync(unenrolled, id, "Correct-horse-5");
            Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
            Assert.Contains(Levee.Identity.Pages.Account.LoginModel.Unenrolled, await TextAsync(refused), StringComparison.Ordinal);
        }
        // The password moved the stamp: signed in by the provider again, then the authenticator set up on the app's page.
        using var again = await ExternalAsync(http);
        var shown = await ShownAsync(http);
        using var setUp = await ConfirmAsync(http, shown.Token, Totp(shown.Key!));

        using var browser = Client(app);
        var authorization = Authorization.New();
        using var first = await browser.GetAsync(authorization.Url, Ct);
        var back = HttpUtility.ParseQueryString(At(first).Query)["ReturnUrl"]!;
        using var password = await PasswordAtAsync(browser, id, "Correct-horse-5", back);
        using var right = await EnterAsync(browser, Totp(shown.Key!));
        using var coded = await browser.GetAsync(right.Headers.Location!.ToString().TrimStart('/'), Ct);

        Assert.Equal(HttpStatusCode.NotFound, register.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, registering.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, setUp.StatusCode);
        Assert.Equal("/Identity/Account/Code", At(password).AbsolutePath);
        Assert.True((await RedeemAsync(browser, authorization, coded)).TryGetProperty("access_token", out _));
        Assert.Equal("pwd+otp", LastAsked(id, "web").Method);
    }

    [Fact]
    public async Task Where_Identitys_user_id_claim_is_sub_the_session_carries_one_sub_and_the_page_still_finds_its_account()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(ByAuthenticator(m)), identity: o => o.Identity = i => i.ClaimsIdentity.UserIdClaimType = "sub",
            services: Enrollments, map: a =>
            {
                Enrolling(a);
                a.MapGet("/test/subjects", (HttpContext http) => http.User.FindAll("sub").Count())
                    .RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = LeveeIdentitySession.Scheme });
            });
        using var http = Client(app);
        var address = Address();
        using var registered = await PostAsync(http, "Identity/Account/Register", "Password", ("Name", address), ("Password", "Correct-horse-5"), ("ReturnUrl", "/"));
        using var confirmed = await VerifyAsync(http, address);

        var shown = await ShownAsync(http);
        var subjects = await http.GetStringAsync("test/subjects", Ct);

        Assert.NotNull(shown.Key);
        Assert.Equal("1", subjects);
    }

    [Fact]
    public async Task A_key_waiting_to_be_set_up_is_never_shown_once_another_request_set_it_up()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => ByAuthenticator(m).Passkeys());
        var (id, key) = await ProvisionedAsync(app, "kay", "Correct-horse-5", enrolled: false);

        using var showing = app.Services.CreateScope();
        var users = showing.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var stale = (await users.FindByIdAsync(id))!;
        using (var confirming = app.Services.CreateScope())
        {
            var others = confirming.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            Assert.True(await new AuthenticatorEnrollment(others, confirming.ServiceProvider.GetRequiredService<IUserStore<IdentityUser>>())
                .ConfirmAsync((await others.FindByIdAsync(id))!, Totp(key)));
        }

        Assert.Null(await new AuthenticatorEnrollment(users, showing.ServiceProvider.GetRequiredService<IUserStore<IdentityUser>>()).ShowAsync(stale));
    }

    [Fact]
    public async Task Wrong_authenticator_codes_lock_the_account_out_the_one_that_locks_it_saying_so()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => ByAuthenticator(m).Passkeys(), identity: o => o.Identity = i => i.Lockout.MaxFailedAccessAttempts = 2);
        var (id, key) = await ProvisionedAsync(app, "lou", "Correct-horse-5");
        using var http = Client(app);

        await PasswordAtAsync(http, "lou", "Correct-horse-5");
        using var once = await EnterAsync(http, "not-a-code");
        using var twice = await EnterAsync(http, "not-a-code");
        using var right = await EnterAsync(http, Totp(key));
        using var again = await PasswordAtAsync(http, "lou", "Correct-horse-5");

        Assert.Contains("That code isn't right.", await TextAsync(once), StringComparison.Ordinal);
        Assert.Equal("/Identity/Account/Lockout", At(twice).AbsolutePath);
        Assert.False(WritesIdentitysCookie(right));
        Assert.Equal("/Identity/Account/Lockout", At(again).AbsolutePath);
        Assert.True((await FindAsync(app, id))!.LockoutEnd > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Two_right_authenticator_codes_at_once_sign_in_once()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => ByAuthenticator(m).Passkeys());
        var (_, key) = await ProvisionedAsync(app, "ted", "Correct-horse-5");
        using var http = Client(app);
        await PasswordAtAsync(http, "ted", "Correct-horse-5");
        var token = await FormTokenAsync(http, "Identity/Account/Login");
        var code = Totp(key);

        var answers = await AtOnceAsync(db, "select 1 from identity.levee_sign_in_codes where purpose = 'authenticator:second-factor' for update",
            () => PostTokenAsync(http, token, "Identity/Account/Code", "Verify", ("Code", code)),
            () => PostTokenAsync(http, token, "Identity/Account/Code", "Verify", ("Code", code)));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Redirect], answers.Select(a => a.StatusCode).Order());
    }

    /// <summary>An app's own provider, whose answer each try waits for: what the account does meanwhile is the test's.</summary>
    private sealed class HeldProvider : IUserTwoFactorTokenProvider<IdentityUser>
    {
        public TaskCompletionSource Asked { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> Answer { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string? Typed { get; private set; }

        public void Reset() => (Asked, Answer) = (new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously));

        public Task<bool> CanGenerateTwoFactorTokenAsync(UserManager<IdentityUser> manager, IdentityUser user) => Task.FromResult(true);

        public Task<string> GenerateAsync(string purpose, UserManager<IdentityUser> manager, IdentityUser user) => Task.FromResult("");

        public async Task<bool> ValidateAsync(string purpose, string token, UserManager<IdentityUser> manager, IdentityUser user)
        {
            Typed = token;
            Asked.TrySetResult();
            return await Answer.Task;
        }
    }

    [Fact]
    public async Task An_apps_own_provider_signs_in_and_an_account_changed_while_its_code_is_judged_is_neither_signed_in_nor_counted_against()
    {
        var db = await DatabaseAsync();
        var held = new HeldProvider();
        // The app's own under Identity's authenticator's name: kept in its place, and handed the code as typed.
        await using var app = await HostAsync(db, m => ByAuthenticator(m).Passkeys(),
            identity: o => o.Identity = i => i.Tokens.ProviderMap[TokenOptions.DefaultAuthenticatorProvider] = new TokenProviderDescriptor(typeof(HeldProvider)),
            services: s => s.AddSingleton(held));
        var (id, _) = await ProvisionedAsync(app, "hal", "Correct-horse-5");

        // Judged right while the account's stamp moved: no sign-in.
        using var moved = Client(app);
        await PasswordAtAsync(moved, "hal", "Correct-horse-5");
        var judging = EnterAsync(moved, "anything");
        await held.Asked.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await MoveStampAsync(app, id);
        held.Answer.SetResult(true);
        using var unsigned = await judging;
        // Judged wrong while it moved: the try was at the account as it was, so nothing counts.
        held.Reset();
        using var wrongly = Client(app);
        await PasswordAtAsync(wrongly, "hal", "Correct-horse-5");
        var guessing = EnterAsync(wrongly, "anything");
        await held.Asked.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await MoveStampAsync(app, id);
        held.Answer.SetResult(false);
        using var uncounted = await guessing;
        var after = (await FindAsync(app, id))!;
        // Its answer alone, the provider the app named signs the person in.
        held.Reset();
        held.Answer.SetResult(true);
        using var signing = Client(app);
        await PasswordAtAsync(signing, "hal", "Correct-horse-5");
        using var signed = await EnterAsync(signing, "any thing-1");

        Assert.Equal(HttpStatusCode.OK, unsigned.StatusCode);
        Assert.DoesNotContain(unsigned.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies : [], c => c.StartsWith(".AspNetCore.Identity.Application=", StringComparison.Ordinal) && !c.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("That code isn't right.", await TextAsync(uncounted), StringComparison.Ordinal);
        Assert.Equal((0, null), (after.AccessFailedCount, after.LockoutEnd));
        Assert.Equal(HttpStatusCode.Redirect, signed.StatusCode);
        Assert.Equal("any thing-1", held.Typed);
    }

    /// <summary>The app's own authenticator, derived from Identity's: it takes a code only as typed, punctuation and all.</summary>
    private sealed class Punctuated : AuthenticatorTokenProvider<IdentityUser>
    {
        public override Task<bool> ValidateAsync(string purpose, string token, UserManager<IdentityUser> manager, IdentityUser user) =>
            Task.FromResult(token == "12 34-56");
    }

    /// <summary>What only disposes asynchronously, held by a provider the Host makes per scope.</summary>
    private sealed class AsyncOnly : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Scoped(AsyncOnly held) : IUserTwoFactorTokenProvider<IdentityUser>
    {
        public AsyncOnly Held { get; } = held;

        public Task<bool> CanGenerateTwoFactorTokenAsync(UserManager<IdentityUser> manager, IdentityUser user) => Task.FromResult(true);

        public Task<string> GenerateAsync(string purpose, UserManager<IdentityUser> manager, IdentityUser user) => Task.FromResult("");

        public Task<bool> ValidateAsync(string purpose, string token, UserManager<IdentityUser> manager, IdentityUser user) => Task.FromResult(false);
    }

    [Fact]
    public async Task An_authenticator_derived_from_Identitys_is_handed_the_code_as_typed_and_a_provider_holding_async_disposables_starts()
    {
        var db = await DatabaseAsync();
        // Registered in the place of Identity's own, its name's mapping left as Levee made it.
        await using var app = await HostAsync(db, m => ByAuthenticator(m).Passkeys(),
            services: s => s.AddTransient<AuthenticatorTokenProvider<IdentityUser>, Punctuated>());
        await ProvisionedAsync(app, "pia", "Correct-horse-5");
        using var http = Client(app);
        await PasswordAtAsync(http, "pia", "Correct-horse-5");
        using var signed = await EnterAsync(http, "12 34-56");

        await using var scoped = await HostAsync(db, m => m.Passwords(secondFactor: true).SecondFactorBy("Scoped").Passkeys(),
            identity: o => o.Identity = i => i.Tokens.ProviderMap["Scoped"] = new TokenProviderDescriptor(typeof(Scoped)),
            services: s => s.AddScoped<AsyncOnly>().AddScoped<Scoped>());

        Assert.Equal(HttpStatusCode.Redirect, signed.StatusCode);
    }

    [Fact]
    public async Task A_password_with_an_authenticator_set_up_is_a_way_in_and_without_one_or_without_a_password_isnt()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => ByAuthenticator(m).ExternalLogins(), services: TestProviderAdded);

        async Task<(HttpResponseMessage Removed, string? Holder)> RemoveAsync(bool password, bool enrolled)
        {
            var key = Guid.NewGuid().ToString("N");
            using var http = ExternalClient(app, key, "Ada");
            using var asked = await ExternalAsync(http);
            using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
            var id = (await HolderOfAsync(app, key))!;
            using (var scope = app.Services.CreateScope())
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
                var user = (await users.FindByIdAsync(id))!;
                if (password)
                {
                    Assert.True((await users.AddPasswordAsync(user, "Correct-horse-5")).Succeeded);
                }
                await ((IUserAuthenticatorKeyStore<IdentityUser>)scope.ServiceProvider.GetRequiredService<IUserStore<IdentityUser>>())
                    .SetAuthenticatorKeyAsync(user, users.GenerateNewAuthenticatorKey(), Ct);
                Assert.True((await users.UpdateAsync(user)).Succeeded);
                if (enrolled)
                {
                    Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);
                }
            }
            using var again = await ExternalAsync(http);
            var removed = await PostAsync(http, "Identity/Account/Logins", "Remove", ("Provider", "Test"), ("Key", key));
            return (removed, await HolderOfAsync(app, key));
        }

        var (both, gone) = await RemoveAsync(password: true, enrolled: true);
        var (unenrolled, keptUnenrolled) = await RemoveAsync(password: true, enrolled: false);
        var (passwordless, keptPasswordless) = await RemoveAsync(password: false, enrolled: true);

        Assert.Equal(HttpStatusCode.Redirect, both.StatusCode);
        Assert.Null(gone);
        Assert.Contains("the only way you have to sign in", await TextAsync(unenrolled), StringComparison.Ordinal);
        Assert.NotNull(keptUnenrolled);
        Assert.Contains("the only way you have to sign in", await TextAsync(passwordless), StringComparison.Ordinal);
        Assert.NotNull(keptPasswordless);
    }

    [Fact]
    public async Task A_second_factor_by_a_provider_declared_wrong_refuses_the_Hosts_start()
    {
        var db = await DatabaseAsync();

        var unasked = await Record.ExceptionAsync(() => HostAsync(db, m => m.Passwords().SecondFactorBy(TokenOptions.DefaultAuthenticatorProvider).Passkeys()));
        var unknown = await Record.ExceptionAsync(() => HostAsync(db, m => m.Passwords(secondFactor: true).SecondFactorBy("Nowhere").Passkeys()));
        // A provider alone, beside no other way in: its accounts are the app's to provision.
        await using (var alone = await HostAsync(db, m => ByAuthenticator(m)))
        {
        }
        // Beside passkeys, registering offers a passkey and no password.
        await using var passkeys = await HostAsync(db, m => ByAuthenticator(m).Passkeys());
        var register = await Client(passkeys).GetStringAsync("Identity/Account/Register", Ct);

        Assert.Contains("declares no second factor", (unasked as InvalidOperationException)?.Message, StringComparison.Ordinal);
        Assert.Contains("Fix:", unasked!.Message, StringComparison.Ordinal);
        Assert.Contains("no two-factor token provider under that name", (unknown as InvalidOperationException)?.Message, StringComparison.Ordinal);
        Assert.Contains("data-passkey=\"create\"", register, StringComparison.Ordinal);
        Assert.DoesNotContain("new-password", register, StringComparison.Ordinal);
    }
}
