using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>
/// A password and the code sent as its second factor, raced on connections of their own: the code bound to the account as the
/// password proved it, as an authenticator's is; every wrong password and code counted, whether or not the browser waits and
/// however many at once; and the count ended only by the sign-in they were tries at.
/// </summary>
public sealed partial class IdentityHostTests
{
    private const string SecondFactorCodes = "select 1 from identity.levee_sign_in_codes where purpose = 'email:second-factor' for update";

    private static string AccountRow(string id) => $"select 1 from identity.\"AspNetUsers\" where \"Id\" = '{id}' for update";

    /// <summary>An account with a password and a confirmed email, on a Host whose password is followed by a code to it.</summary>
    private static async Task<(string Id, string Address)> SecondFactoredAsync(WebApplication app, string name)
    {
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var user = new IdentityUser { UserName = name, Email = Address(), EmailConfirmed = true };
        Assert.True((await users.CreateAsync(user, "Correct-horse-5")).Succeeded);
        return (user.Id, user.Email);
    }

    /// <summary><paramref name="send"/>, held at <paramref name="hold"/> until it waits there, <paramref name="meanwhile"/> done before it goes on.</summary>
    private static async Task<HttpResponseMessage> MeanwhileAsync(Database db, string hold, Func<Task<HttpResponseMessage>> send, Func<Task> meanwhile)
    {
        Task<HttpResponseMessage> sent;
        await using (var held = await Held.TakeAsync(db, hold))
        {
            sent = Task.Run(send, Ct);
            await held.WaitedOnByAsync(1);
            await meanwhile();
            await held.ReleaseAsync();
        }
        return await sent;
    }

    private static async Task<int> FailedCountAsync(WebApplication app, string id) => (await FindAsync(app, id))!.AccessFailedCount;

    [Fact]
    public async Task A_sent_second_factors_right_code_signs_no_one_in_once_the_account_changed_or_locked_under_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passwords(secondFactor: true)));
        var (id, address) = await SecondFactoredAsync(app, "sam");

        using var moved = Client(app);
        using var movedAsked = await PasswordAtAsync(moved, "sam", "Correct-horse-5");
        var token = await FormTokenAsync(moved, "Identity/Account/Login");
        var code = Outbox.Last(address);
        using var afterMove = await MeanwhileAsync(db, SecondFactorCodes,
            () => PostTokenAsync(moved, token, "Identity/Account/Code", "Verify", ("Code", code)), () => MoveStampAsync(app, id));

        using var locked = Client(app);
        using var lockedAsked = await PasswordAtAsync(locked, "sam", "Correct-horse-5");
        token = await FormTokenAsync(locked, "Identity/Account/Login");
        code = Outbox.Last(address);
        using var afterLock = await MeanwhileAsync(db, SecondFactorCodes,
            () => PostTokenAsync(locked, token, "Identity/Account/Code", "Verify", ("Code", code)),
            () => OwnerAsync(db, $"update identity.\"AspNetUsers\" set \"LockoutEnd\" = now() + interval '1 hour' where \"Id\" = '{id}'"));

        // Neither signed in nor spent: the code was never the account's as it is now.
        Assert.Equal(HttpStatusCode.OK, afterMove.StatusCode);
        Assert.False(WritesIdentitysCookie(afterMove));
        Assert.Contains("didn't sign you in", await TextAsync(afterMove), StringComparison.Ordinal);
        Assert.Equal(1L, await CountAsync(db, $"select count(*) from identity.levee_sign_in_codes where id = '{FlowOf(movedAsked)}' and consumed_at is null"));
        Assert.Equal(HttpStatusCode.OK, afterLock.StatusCode);
        Assert.False(WritesIdentitysCookie(afterLock));
        Assert.Contains("didn't sign you in", await TextAsync(afterLock), StringComparison.Ordinal);
        Assert.Equal(1L, await CountAsync(db, $"select count(*) from identity.levee_sign_in_codes where id = '{FlowOf(lockedAsked)}' and consumed_at is null"));
    }

    [Fact]
    public async Task A_wrong_second_factor_code_counts_against_the_account_as_its_password_proved_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passwords(secondFactor: true)));
        var (id, _) = await SecondFactoredAsync(app, "wes");

        // Tried at the account as it was: once its stamp moved, the guess was at no one.
        using var moved = Client(app);
        using var asked = await PasswordAtAsync(moved, "wes", "Correct-horse-5");
        var token = await FormTokenAsync(moved, "Identity/Account/Login");
        using var wrongAfterMove = await MeanwhileAsync(db, SecondFactorCodes,
            () => PostTokenAsync(moved, token, "Identity/Account/Code", "Verify", ("Code", "not-a-code")), () => MoveStampAsync(app, id));
        var uncounted = await FailedCountAsync(app, id);

        Assert.Contains("That code isn't right.", await TextAsync(wrongAfterMove), StringComparison.Ordinal);
        Assert.Equal(0, uncounted);
        Assert.Equal(1L, await CountAsync(db, $"select attempts::bigint from identity.levee_sign_in_codes where id = '{FlowOf(asked)}'"));
    }

    [Fact]
    public async Task A_wrong_second_factor_code_counts_whether_or_not_the_browser_waits_for_the_answer()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passwords(secondFactor: true)));
        var (id, _) = await SecondFactoredAsync(app, "lea");

        using var leaving = Client(app);
        await PasswordAtAsync(leaving, "lea", "Correct-horse-5");
        var token = await FormTokenAsync(leaving, "Identity/Account/Login");
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using (var held = await Held.TakeAsync(db, AccountRow(id)))
        {
            var abandoned = Task.Run(async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "Identity/Account/Code?handler=Verify")
                {
                    Content = new FormUrlEncodedContent([KeyValuePair.Create("Code", "not-a-code"), KeyValuePair.Create("__RequestVerificationToken", token)]),
                };
                request.Headers.Add("Origin", "https://localhost");
                using var response = await leaving.SendAsync(request, gone.Token);
            }, Ct);
            await held.WaitedOnByAsync(1);
            await gone.CancelAsync();
            await held.ReleaseAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
        }
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (await FailedCountAsync(app, id) == 0 && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(50, Ct);
        }

        Assert.Equal(1, await FailedCountAsync(app, id));
    }

    [Fact]
    public async Task Two_wrong_passwords_at_once_both_count()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passwords(secondFactor: true)));
        var (id, _) = await SecondFactoredAsync(app, "tia");
        using var first = Client(app);
        using var second = Client(app);
        var (one, other) = (await FormTokenAsync(first, "Identity/Account/Login"), await FormTokenAsync(second, "Identity/Account/Login"));

        var answers = await AtOnceAsync(db, AccountRow(id),
            () => PostTokenAsync(first, one, "Identity/Account/Login", "Password", ("Name", "tia"), ("Password", "Wrong-horse-1"), ("ReturnUrl", "/")),
            () => PostTokenAsync(second, other, "Identity/Account/Login", "Password", ("Name", "tia"), ("Password", "Wrong-horse-2"), ("ReturnUrl", "/")));

        Assert.All(answers, a => Assert.Equal(HttpStatusCode.OK, a.StatusCode));
        Assert.Equal(2, await FailedCountAsync(app, id));
    }

    [Fact]
    public async Task A_right_password_clears_no_wrong_code_before_it_and_the_sign_in_it_completes_does()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passwords(secondFactor: true)), identity: o => o.Identity = i => i.Lockout.MaxFailedAccessAttempts = 3);
        var (id, address) = await SecondFactoredAsync(app, "ike");
        var (done, doneAddress) = await SecondFactoredAsync(app, "una");

        using var http = Client(app);
        await PasswordAtAsync(http, "ike", "Correct-horse-5");
        await EnterAsync(http, "not-a-code");
        await EnterAsync(http, "not-a-code");
        using var again = await PasswordAtAsync(http, "ike", "Correct-horse-5");
        var kept = await FailedCountAsync(app, id);
        using var locking = await EnterAsync(http, "not-a-code");
        using var right = await VerifyAsync(http, address);
        using var completing = Client(app);
        await PasswordAtAsync(completing, "una", "Wrong-horse-1");
        await PasswordAtAsync(completing, "una", "Correct-horse-5");
        var beforeCode = await FailedCountAsync(app, done);
        using var completed = await VerifyAsync(completing, doneAddress);

        Assert.Equal("/Identity/Account/Code", At(again).AbsolutePath);
        Assert.Equal(2, kept);
        Assert.Equal("/Identity/Account/Lockout", At(locking).AbsolutePath);
        Assert.False(WritesIdentitysCookie(right));
        Assert.True((await FindAsync(app, id))!.LockoutEnd > DateTimeOffset.UtcNow);
        Assert.Equal(1, beforeCode);
        Assert.Equal(("/", true), (completed.Headers.Location?.ToString(), WritesIdentitysCookie(completed)));
        Assert.Equal(0, await FailedCountAsync(app, done));
    }

    [Fact]
    public async Task A_right_second_factor_code_the_account_cant_sign_in_past_ends_no_count()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passwords(secondFactor: true)), identity: o => o.Identity = i => i.SignIn.RequireConfirmedEmail = true);
        var (id, address) = await SecondFactoredAsync(app, "wes");

        using var http = Client(app);
        await PasswordAtAsync(http, "wes", "Wrong-horse-1");
        await PasswordAtAsync(http, "wes", "Correct-horse-5");
        // Its address unconfirmed between the steps, its stamp as it was: the code is right, and the account can't sign in.
        await OwnerAsync(db, $"update identity.\"AspNetUsers\" set \"EmailConfirmed\" = false where \"Id\" = '{id}'");
        using var refused = await VerifyAsync(http, address);

        Assert.False(WritesIdentitysCookie(refused));
        Assert.Contains("can't sign in yet", await TextAsync(refused), StringComparison.Ordinal);
        Assert.Equal(1, await FailedCountAsync(app, id));
    }

    [Fact]
    public async Task A_password_alone_ends_the_count_it_signs_in_past_and_a_replica_checking_as_Identity_does_reads_each_count()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => m.Passwords().Passkeys(), identity: o => o.Identity = i => i.Lockout.MaxFailedAccessAttempts = 3);
        string id;
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var user = new IdentityUser { UserName = "ora" };
            Assert.True((await users.CreateAsync(user, "Correct-horse-5")).Succeeded);
            id = user.Id;
        }
        using var http = Client(app);

        using var wrong = await PasswordAtAsync(http, "ora", "Wrong-horse-1");
        var counted = await FailedCountAsync(app, id);
        // A replica before 0.20 checks a password through Identity's sign-in: the count this one wrote is its to read and add to.
        using (var scope = app.Services.CreateScope())
        {
            var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>();
            Assert.False((await signIn.CheckPasswordSignInAsync((await signIn.UserManager.FindByIdAsync(id))!, "Wrong-horse-2", lockoutOnFailure: true)).Succeeded);
        }
        var added = await FailedCountAsync(app, id);
        using var signed = await PasswordAtAsync(http, "ora", "Correct-horse-5");

        Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
        Assert.Equal((1, 2), (counted, added));
        Assert.Equal(("/", true), (signed.Headers.Location?.ToString(), WritesIdentitysCookie(signed)));
        Assert.Equal(0, await FailedCountAsync(app, id));
    }

    [Fact]
    public async Task An_account_that_cant_sign_in_is_told_its_password_isnt_right_and_nothing_is_counted_locked_or_not()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passwords(secondFactor: true)), identity: o => o.Identity = i => i.SignIn.RequireConfirmedEmail = true);
        string id;
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var user = new IdentityUser { UserName = "uma", Email = Address() };
            Assert.True((await users.CreateAsync(user, "Correct-horse-5")).Succeeded);
            id = user.Id;
        }
        using var http = Client(app);

        using var wrong = await PasswordAtAsync(http, "uma", "Wrong-horse-1");
        await OwnerAsync(db, $"update identity.\"AspNetUsers\" set \"LockoutEnd\" = now() + interval '1 hour' where \"Id\" = '{id}'");
        using var right = await PasswordAtAsync(http, "uma", "Correct-horse-5");

        Assert.Contains("That username or password isn't right.", await TextAsync(wrong), StringComparison.Ordinal);
        Assert.Contains("That username or password isn't right.", await TextAsync(right), StringComparison.Ordinal);
        Assert.Equal(0, await FailedCountAsync(app, id));
    }
}
