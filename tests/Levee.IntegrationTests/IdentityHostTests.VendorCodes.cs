using System.Collections.Concurrent;
using System.Net;
using Levee.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A code the app's vendor makes and checks: its own form and reference, judged with nothing of sign-in's held; only the vendor's
/// word that it's wrong a guess at the account; and whatever became of it, the same answer to whoever typed it.
/// </summary>
public sealed partial class IdentityHostTests
{
    private const string NotConfirmed = "That code wasn't confirmed.";

    private static void VendorCodes(SignInMethods m) =>
        m.EmailCodes(ask => new AskVendorCode(ask.Id, ask.Address), tried => new CheckVendorCode(tried.Address, tried.Reference, tried.Code));

    private static Task<HttpResponseMessage> EnterAsync(HttpClient http, string code, string? flow = null) => flow is null
        ? PostAsync(http, "Identity/Account/Code", "Verify", ("Code", code))
        : PostAsync(http, "Identity/Account/Code", "Verify", ("Code", code), (CodeFlow.Field, flow));

    private static SignInCodeStore CodeStore(NpgsqlDataSource identity) =>
        new(identity, new EphemeralDataProtectionProvider(), TimeProvider.System, NullLogger<SignInCodeStore>.Instance);

    private static async Task<IssuedCode> VendorIssuedAsync(SignInCodeStore store, string address, CodePurpose purpose = CodePurpose.SignIn) =>
        (await store.IssueAsync(CodeChannel.Email, address, purpose, null, 50, 50, Ct, vendors: true)).Code!;

    private static Task<Redeemed> JudgedAsync(SignInCodeStore store, IssuedCode issued, SignInCodeVerdict? verdict, CodePurpose purpose = CodePurpose.SignIn,
        Func<Task>? meanwhile = null) =>
        store.RedeemAsync(issued.Challenge, CodeChannel.Email, issued.Address, purpose, async _ =>
        {
            await (meanwhile?.Invoke() ?? Task.CompletedTask);
            return verdict;
        }, () => Task.FromResult(true), null, null, Ct);

    /// <summary>An account holding the address, made by a code its vendor checked.</summary>
    private static async Task<string> VendorHeldAsync(Microsoft.AspNetCore.Builder.WebApplication app)
    {
        using var http = Client(app);
        var address = Address();
        using var sent = await SendCodeAsync(http, address);
        using var entered = await EnterAsync(http, CodeVendor.Last(address).Code);
        Assert.Equal(HttpStatusCode.Redirect, entered.StatusCode);
        return address;
    }

    [Fact]
    public async Task A_code_its_vendor_made_signs_in_once_by_the_reference_it_answered_and_Levee_keeps_no_code()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, VendorCodes);
        using var http = Client(app);
        var address = Address();

        using var sent = await SendCodeAsync(http, address);
        var page = await http.GetStringAsync(At(sent).PathAndQuery.TrimStart('/'), Ct);
        var vendors = CodeVendor.Last(address);
        using var entered = await EnterAsync(http, $" {vendors.Code} ");
        using var other = Client(app);
        using var elsewhere = await EnterAsync(other, vendors.Code, FlowOf(sent));

        Assert.DoesNotContain("[0-9]", page, StringComparison.Ordinal);
        Assert.True(WritesIdentitysCookie(entered));
        Assert.Equal((vendors.Reference, vendors.Code), Assert.Single(CodeVendor.Checks[address]));
        Assert.False(WritesIdentitysCookie(elsewhere));
        Assert.Equal((1, true), await CodeRowAsync(db, address));
        Assert.Equal(1L, await CountAsync(db,
            $"select count(*) from identity.levee_sign_in_codes where address = '{address}' and reference = '{vendors.Reference}' and hash = ''::bytea"));
    }

    [Fact]
    public async Task Whatever_became_of_a_vendors_code_is_answered_the_same_and_only_a_wrong_one_is_a_guess_at_the_account()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, VendorCodes);

        async Task<(string Said, int Failed)> TriedAsync(Action<string> arrange, string? code = null)
        {
            var address = await VendorHeldAsync(app);
            arrange(address);
            using var http = Client(app);
            using var sent = await SendCodeAsync(http, address);
            Assert.Equal("/Identity/Account/Code", At(sent).AbsolutePath);
            using var entered = await EnterAsync(http, code ?? CodeVendor.Last(address).Code);
            Assert.Equal(HttpStatusCode.OK, entered.StatusCode);
            Assert.False(WritesIdentitysCookie(entered));
            var said = await TextAsync(entered);
            return (said.Contains(NotConfirmed, StringComparison.Ordinal) ? NotConfirmed : said, (await FirstPartyHolderAsync(app, address))!.AccessFailedCount);
        }

        var wrong = await TriedAsync(_ => { }, "not-it");
        var unasked = await TriedAsync(_ => { }, new string('1', 33));
        var expired = await TriedAsync(a => CodeVendor.Verdicts[a] = SignInCodeVerdict.Expired);
        var unreachable = await TriedAsync(a => CodeVendor.Unreachable[a] = true);
        var threw = await TriedAsync(a => CodeVendor.Checking[a] = () => throw new InvalidOperationException("The vendor's client threw."));
        var timedOut = await TriedAsync(a => CodeVendor.Checking[a] = () => throw new OperationCanceledException());
        var unsent = await TriedAsync(a => CodeVendor.Refusing[a] = true);
        var unreferenced = await TriedAsync(a => CodeVendor.Answering[a] = " ");
        var overlong = await TriedAsync(a => CodeVendor.Answering[a] = new string('r', 513));

        Assert.Equal((NotConfirmed, 1), wrong);
        Assert.All([unasked, expired, unreachable, threw, timedOut, unsent, unreferenced, overlong], t => Assert.Equal((NotConfirmed, 0), t));
    }

    [Fact]
    public async Task An_address_at_its_hours_codes_has_its_vendor_asked_for_none_and_says_nothing_of_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => { VendorCodes(m); m.CodesPerAddressPerHour = 1; });
        var address = Address();
        using var first = Client(app);
        using var second = Client(app);

        using var sent = await SendCodeAsync(first, address);
        using var capped = await SendCodeAsync(second, address);
        using var entered = await EnterAsync(second, CodeVendor.Last(address).Code);

        Assert.Equal("/Identity/Account/Code", At(capped).AbsolutePath);
        Assert.Single(CodeVendor.Sent[address]);
        Assert.Contains(NotConfirmed, await TextAsync(entered), StringComparison.Ordinal);
        Assert.False(CodeVendor.Checks.ContainsKey(address));
    }

    [Fact]
    public async Task A_reference_its_vendor_answers_twice_is_the_last_browsers_alone()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, VendorCodes);
        var address = Address();
        CodeVendor.Reusing[address] = true;
        using var first = Client(app);
        using var second = Client(app);

        using var sent = await SendCodeAsync(first, address);
        using var again = await SendCodeAsync(second, address);
        using var superseded = await EnterAsync(first, CodeVendor.Last(address).Code);
        using var entered = await EnterAsync(second, CodeVendor.Last(address).Code);

        Assert.False(WritesIdentitysCookie(superseded));
        Assert.True(WritesIdentitysCookie(entered));
        Assert.Equal(1L, await CountAsync(db, $"select count(*) from identity.levee_sign_in_codes where address = '{address}' and reference is not null"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_reference_kept_out_of_order_stays_the_newest_challenges_and_one_spent_is_no_ones_again(bool secondFactor)
    {
        var later = secondFactor ? CodePurpose.SecondFactor : CodePurpose.SignIn;
        var db = await DatabaseAsync();
        await using var identity = IdentityRole(db);
        var store = CodeStore(identity);
        var address = Address();
        var reference = Guid.NewGuid().ToString("N");

        var first = await VendorIssuedAsync(store, address);
        var second = await VendorIssuedAsync(store, address, later);
        var newest = await store.AttachAsync(second.Challenge, address, reference, Ct);
        var late = await store.AttachAsync(first.Challenge, address, reference, Ct);
        var spent = await JudgedAsync(store, second, SignInCodeVerdict.Right, later);
        var third = await VendorIssuedAsync(store, address);
        var reused = await store.AttachAsync(third.Challenge, address, reference, Ct);

        Assert.Equal((true, false, Redeemed.Yes, false), (newest, late, spent, reused));
        Assert.Equal(Redeemed.Unjudged, await JudgedAsync(store, third, SignInCodeVerdict.Right));
    }

    [Fact]
    public async Task A_superseded_sends_late_reference_takes_it_off_no_live_challenge()
    {
        var db = await DatabaseAsync();
        await using var identity = IdentityRole(db);
        var store = CodeStore(identity);
        var address = Address();

        var second = await VendorIssuedAsync(store, address, CodePurpose.SecondFactor);
        await store.AttachAsync(second.Challenge, address, "pending", Ct);
        var superseded = await VendorIssuedAsync(store, address);
        var newest = await VendorIssuedAsync(store, address);
        await store.AttachAsync(newest.Challenge, address, "fresh", Ct);
        var late = await store.AttachAsync(superseded.Challenge, address, "pending", Ct);

        Assert.False(late);
        Assert.Equal(Redeemed.Yes, await JudgedAsync(store, second, SignInCodeVerdict.Right, CodePurpose.SecondFactor));
    }

    [Fact]
    public async Task A_wrong_try_answered_after_the_right_one_signed_in_counts_against_no_one()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, VendorCodes);
        var address = await VendorHeldAsync(app);
        using var http = Client(app);
        using var sent = await SendCodeAsync(http, address);
        var token = await FormTokenAsync(http, "Identity/Account/Login");
        var gate = new Outbox.Gate();
        var asked = 0;
        CodeVendor.Checking[address] = () =>
        {
            if (Interlocked.Increment(ref asked) > 1)
            {
                return Task.CompletedTask;
            }
            gate.Entered.TrySetResult();
            return gate.Released.Task;
        };

        var trying = Task.Run(() => PostTokenAsync(http, token, "Identity/Account/Code", "Verify", ("Code", "not-it")), Ct);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        using var right = await PostTokenAsync(http, token, "Identity/Account/Code", "Verify", ("Code", CodeVendor.Last(address).Code));
        gate.Released.SetResult();
        using var wrong = await trying;

        Assert.True(WritesIdentitysCookie(right));
        Assert.False(WritesIdentitysCookie(wrong));
        Assert.Equal(0, (await FirstPartyHolderAsync(app, address))!.AccessFailedCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_wrong_try_answered_after_its_reference_signed_in_from_a_newer_request_counts_against_no_one(bool firstParty)
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, VendorCodes);
        var address = await VendorHeldAsync(app);
        CodeVendor.Reusing[address] = true;
        using var older = Client(app);
        using var newer = Client(app);
        // The vendor's own reference, unspent: the account's was spent as it was made.
        CodeVendor.Sent[address].Enqueue(($"VE{Guid.NewGuid():N}", "K7-fresh"));
        Func<Task> trying;
        if (firstParty)
        {
            var session = (await FirstSendAsync(older, address)).Body.GetProperty("auth_session").GetString()!;
            trying = () => FirstVerifyAsync(older, session, "not-it");
        }
        else
        {
            using var sent = await SendCodeAsync(older, address);
            var token = await FormTokenAsync(older, "Identity/Account/Login");
            trying = () => PostTokenAsync(older, token, "Identity/Account/Code", "Verify", ("Code", "not-it"));
        }
        var gate = new Outbox.Gate();
        CodeVendor.Checking[address] = () =>
        {
            gate.Entered.TrySetResult();
            return gate.Released.Task;
        };

        var wrong = Task.Run(trying, Ct);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        CodeVendor.Checking.TryRemove(address, out _);
        using var again = await SendCodeAsync(newer, address);
        using var right = await EnterAsync(newer, CodeVendor.Last(address).Code);
        gate.Released.SetResult();
        await wrong;

        Assert.True(WritesIdentitysCookie(right));
        Assert.Equal(0, (await FirstPartyHolderAsync(app, address))!.AccessFailedCount);
    }

    [Fact]
    public async Task A_vendor_that_never_answers_a_check_is_given_up_on_and_its_try_is_no_ones_guess()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await HostAsync(db, VendorCodes, services: s =>
        {
            s.AddSingleton<TimeProvider>(clock);
            NoHostedSweep(s);
        });
        var address = await VendorHeldAsync(app);
        using var http = Client(app);
        using var sent = await SendCodeAsync(http, address);
        var gate = new Outbox.Gate();
        CodeVendor.Checking[address] = () =>
        {
            gate.Entered.TrySetResult();
            return gate.Released.Task;
        };

        var trying = Task.Run(() => EnterAsync(http, CodeVendor.Last(address).Code), Ct);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        clock.Advance(TimeSpan.FromSeconds(31));
        using var given = await trying.WaitAsync(TimeSpan.FromSeconds(20), Ct);

        Assert.Contains(NotConfirmed, await TextAsync(given), StringComparison.Ordinal);
        Assert.Equal(0, (await FirstPartyHolderAsync(app, address))!.AccessFailedCount);
        Assert.Equal((1, false), await CodeRowAsync(db, address));
    }

    [Fact]
    public async Task A_phone_signs_in_by_its_vendors_code_beside_Levees_emailed_ones()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m =>
        {
            Codes(m);
            m.SmsCodes(ask => new AskVendorCode(ask.Id, ask.Address), tried => new CheckVendorCode(tried.Address, tried.Reference, tried.Code));
        });
        using var http = Client(app);
        using var emailing = Client(app);
        var (phone, email) = (Phone(), Address());

        using var texted = await PostAsync(http, "Identity/Account/Code", "Send", ("Via", "sms"), ("Address", phone), ("ReturnUrl", "/"));
        using var byPhone = await EnterAsync(http, CodeVendor.Last(phone).Code);
        using var emailed = await SendCodeAsync(emailing, email);
        using var byEmail = await VerifyAsync(emailing, email);

        Assert.True(WritesIdentitysCookie(byPhone));
        Assert.True(WritesIdentitysCookie(byEmail));
    }

    [Fact]
    public async Task A_right_code_is_spent_once_and_never_once_superseded_or_moved_while_its_vendor_was_asked()
    {
        var db = await DatabaseAsync();
        await using var identity = IdentityRole(db);
        var store = CodeStore(identity);
        async Task<IssuedCode> AttachedAsync(string address, string? reference = null)
        {
            var issued = await VendorIssuedAsync(store, address);
            Assert.True(await store.AttachAsync(issued.Challenge, address, reference ?? Guid.NewGuid().ToString("N"), Ct));
            return issued;
        }

        var superseded = await AttachedAsync(Address());
        var afterNewer = await JudgedAsync(store, superseded, SignInCodeVerdict.Right, meanwhile: () => VendorIssuedAsync(store, superseded.Address));
        var shared = Guid.NewGuid().ToString("N");
        var moved = await AttachedAsync(Address(), shared);
        var afterMove = await JudgedAsync(store, moved, SignInCodeVerdict.Right, meanwhile: () => AttachedAsync(moved.Address, shared));
        var twice = await AttachedAsync(Address());
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = 0;
        Task BothAskedAsync()
        {
            if (Interlocked.Increment(ref asked) == 2)
            {
                both.SetResult();
            }
            return both.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        }
        var tries = await Task.WhenAll(JudgedAsync(store, twice, SignInCodeVerdict.Right, meanwhile: BothAskedAsync),
            JudgedAsync(store, twice, SignInCodeVerdict.Right, meanwhile: BothAskedAsync));

        Assert.Equal((Redeemed.NoLiveCode, Redeemed.NoLiveCode), (afterNewer, afterMove));
        Assert.Equal([Redeemed.NoLiveCode, Redeemed.Yes], tries.Order());
    }

    [Fact]
    public async Task A_vendor_is_asked_about_five_tries_at_a_code_and_no_more()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, VendorCodes);
        using var http = Client(app);
        var address = Address();
        using var sent = await SendCodeAsync(http, address);

        for (var i = 0; i < SignInCodeStore.Attempts; i++)
        {
            using var wrong = await EnterAsync(http, "not-it");
        }
        using var right = await EnterAsync(http, CodeVendor.Last(address).Code);

        Assert.False(WritesIdentitysCookie(right));
        Assert.Equal(SignInCodeStore.Attempts, CodeVendor.Checks[address].Count);
    }

    [Fact]
    public async Task A_try_its_browser_gave_up_on_is_judged_and_counted_all_the_same()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, VendorCodes);
        var address = await VendorHeldAsync(app);
        using var http = Client(app);
        using var sent = await SendCodeAsync(http, address);
        var token = await FormTokenAsync(http, "Identity/Account/Login");
        var gate = new Outbox.Gate();
        CodeVendor.Checking[address] = () =>
        {
            gate.Entered.TrySetResult();
            return gate.Released.Task;
        };
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, "Identity/Account/Code?handler=Verify")
        {
            Content = new FormUrlEncodedContent([KeyValuePair.Create("Code", "not-it"), KeyValuePair.Create("__RequestVerificationToken", token)]),
        };
        request.Headers.Add("Origin", "https://localhost");

        var trying = http.SendAsync(request, gone.Token);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        await gone.CancelAsync();
        // Let go before it's awaited: the test server ends a request given up on only once the Host has.
        gate.Released.SetResult();
        await Record.ExceptionAsync(() => trying);

        var failed = 0;
        for (var i = 0; i < 100 && failed == 0; i++)
        {
            await Task.Delay(50, Ct);
            failed = (await FirstPartyHolderAsync(app, address))!.AccessFailedCount;
        }
        Assert.Equal(1, failed);
    }

    [Fact]
    public async Task An_address_routed_while_its_vendor_was_asked_signs_no_one_in_by_its_code()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys) = (Provider(), SchemeName(), Keys());
        Supply(name, provider);
        await using var app = await HostAsync(db, m =>
        {
            Routed(m);
            VendorCodes(m);
        }, services: Reaching(keys, provider));
        using var http = Client(app);
        var address = Address();
        using var sent = await SendCodeAsync(http, address);
        CodeVendor.Checking[address] = () =>
        {
            RoutedAddresses.Schemes[address] = name;
            return Task.CompletedTask;
        };

        using var entered = await EnterAsync(http, CodeVendor.Last(address).Code);

        Assert.False(WritesIdentitysCookie(entered));
        Assert.Contains("Sign in again to go there.", await TextAsync(entered), StringComparison.Ordinal);
        Assert.Equal((1, false), await CodeRowAsync(db, address));

        var unread = Address();
        using var second = Client(app);
        using var unreadSent = await SendCodeAsync(second, unread);
        CodeVendor.Checking[unread] = () =>
        {
            RoutedAddresses.Failing[unread] = true;
            return Task.CompletedTask;
        };
        using var waiting = await EnterAsync(second, CodeVendor.Last(unread).Code);
        Assert.Contains("isn't possible just now", await TextAsync(waiting), StringComparison.Ordinal);

        var first = Address();
        var (_, challenge) = await FirstSendAsync(http, first);
        CodeVendor.Checking[first] = () =>
        {
            RoutedAddresses.Schemes[first] = name;
            return Task.CompletedTask;
        };
        var (_, body) = await FirstVerifyAsync(http, challenge.GetProperty("auth_session").GetString()!, CodeVendor.Last(first).Code);
        Assert.Equal("redirect_to_web", Error(body));
    }

    [Fact]
    public async Task A_vendors_second_factor_is_bound_to_the_account_its_password_proved_and_a_wrong_one_locks_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => VendorCodes(m.Passwords(secondFactor: true)),
            identity: o => o.Identity = i => i.Lockout.MaxFailedAccessAttempts = 1);
        var (right, rightAddress) = await SecondFactoredAsync(app, "ria");
        var (moved, movedAddress) = await SecondFactoredAsync(app, "mo");
        var (locked, _) = await SecondFactoredAsync(app, "lou");

        using var signing = Client(app);
        using var asked = await PasswordAtAsync(signing, "ria", "Correct-horse-5");
        using var entered = await EnterAsync(signing, CodeVendor.Last(rightAddress).Code);
        using var moving = Client(app);
        using var movingAsked = await PasswordAtAsync(moving, "mo", "Correct-horse-5");
        CodeVendor.Checking[movedAddress] = () => MoveStampAsync(app, moved);
        using var afterMove = await EnterAsync(moving, CodeVendor.Last(movedAddress).Code);
        using var guessing = Client(app);
        using var guessingAsked = await PasswordAtAsync(guessing, "lou", "Correct-horse-5");
        using var wrong = await EnterAsync(guessing, "not-it");

        Assert.NotNull(await FindAsync(app, right));
        Assert.True(WritesIdentitysCookie(entered));
        Assert.False(WritesIdentitysCookie(afterMove));
        Assert.Contains("start signing in again", await TextAsync(afterMove), StringComparison.Ordinal);
        Assert.Equal("/Identity/Account/Lockout", At(wrong).AbsolutePath);
        Assert.True((await FindAsync(app, locked))!.LockoutEnd > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Registering_with_a_password_is_finished_by_its_vendors_code()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => VendorCodes(m.Passwords()));
        using var http = Client(app);
        var address = Address();

        using var registered = await PostAsync(http, "Identity/Account/Register", "Password", ("Name", address), ("Password", "Correct-horse-5"), ("ReturnUrl", "/"));
        var before = await FirstPartyHolderAsync(app, address);
        using var entered = await EnterAsync(http, CodeVendor.Last(address).Code);

        Assert.Equal("/Identity/Account/Code", At(registered).AbsolutePath);
        Assert.Null(before);
        Assert.Equal(HttpStatusCode.Redirect, entered.StatusCode);
        Assert.True((await FirstPartyHolderAsync(app, address))!.EmailConfirmed);
    }

    [Fact]
    public async Task A_first_party_sign_in_by_a_vendors_code_holds_nothing_while_its_vendor_is_asked()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => { VendorCodes(m); Decided(m); });
        using var api = Client(app);
        var address = Address();
        var open = -1L;
        CodeVendor.Checking[address] = async () => open = await CountAsync(db,
            $"select count(*) from pg_stat_activity where datname = '{db.Name}' and usename = 'identity' and state <> 'idle'");

        var (_, challenge) = await FirstSendAsync(api, address);
        var session = challenge.GetProperty("auth_session").GetString()!;
        var (wrong, wrongBody) = await FirstVerifyAsync(api, session, "not-it");
        var (verified, proof) = await FirstVerifyAsync(api, session, CodeVendor.Last(address).Code);
        var (granted, _) = await FirstGrantAsync(api, proof.GetProperty("verification").GetString()!, session);

        Assert.Equal(0L, open);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_code"), (wrong, Error(wrongBody)));
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (verified, granted));
        Assert.Equal((2, true), await CodeRowAsync(db, address));
    }

    [Fact]
    public async Task A_first_party_client_is_told_a_vendors_code_is_wrong_whatever_became_of_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, VendorCodes);
        using var api = Client(app);

        async Task<string> TriedAsync(Action<string> arrange)
        {
            var address = await VendorHeldAsync(app);
            arrange(address);
            var (sent, challenge) = await FirstSendAsync(api, address);
            Assert.Equal(HttpStatusCode.OK, sent);
            var (status, body) = await FirstVerifyAsync(api, challenge.GetProperty("auth_session").GetString()!, CodeVendor.Last(address).Code);
            return $"{(int)status} {body} {(await FirstPartyHolderAsync(app, address))!.AccessFailedCount}";
        }

        var unsent = await TriedAsync(a => CodeVendor.Refusing[a] = true);
        var unreachable = await TriedAsync(a => CodeVendor.Unreachable[a] = true);
        var expired = await TriedAsync(a => CodeVendor.Verdicts[a] = SignInCodeVerdict.Expired);
        var wrong = await TriedAsync(a => CodeVendor.Verdicts[a] = SignInCodeVerdict.Wrong);

        Assert.Contains("invalid_code", unsent, StringComparison.Ordinal);
        Assert.EndsWith(" 0", unsent, StringComparison.Ordinal);
        Assert.Equal((unsent, unsent), (unreachable, expired));
        // Counted against the account, and nothing in the answer says so.
        Assert.Equal(unsent[..^1] + "1", wrong);
    }

    [Fact]
    public async Task A_code_issued_before_its_channel_changed_who_checks_it_signs_no_one_in()
    {
        var db = await DatabaseAsync();
        await using var identity = IdentityRole(db);
        var store = CodeStore(identity);
        var levees = (await store.IssueAsync(CodeChannel.Email, Address(), CodePurpose.SignIn, null, 5, 5, Ct)).Code!;
        var vendors = await VendorIssuedAsync(store, Address());
        await store.AttachAsync(vendors.Challenge, vendors.Address, "reference", Ct);

        var byVendor = await JudgedAsync(store, levees, SignInCodeVerdict.Right);
        var byLevee = await store.RedeemAsync(vendors.Challenge, CodeChannel.Email, vendors.Address, CodePurpose.SignIn, "000000", Ct);

        Assert.Equal((Redeemed.NoLiveCode, Redeemed.NoLiveCode), (byVendor, byLevee));
    }

    [Fact]
    public async Task A_vendors_code_declared_wrong_refuses_the_Hosts_start()
    {
        var db = await DatabaseAsync();
        (Action<SignInMethods> Declared, string Said)[] wrong =
        [
            (m => m.EmailCodes(ask => new AskVendorCode(ask.Id, ask.Address), tried => new CheckVendorCodeOpenly(tried.Reference, tried.Code)), "[Secret]"),
            (m => m.EmailCodes(ask => new AskVendorCode(ask.Id, ask.Address), tried => new CheckVendorCode(tried.Address, tried.Reference, "")), "doesn't carry the code"),
            (m => m.EmailCodes(ask => new AskVendorCode(ask.Id, ask.Address), tried => new CheckVendorCode(tried.Address, "", tried.Code)), "doesn't carry the vendor's reference"),
            (m => m.EmailCodes(ask => new AskVendorCode(ask.Id, ask.Address), tried => new CheckVendorCodePublicly(tried.Code)), "internal operation"),
            (m => m.EmailCodes(ask => new AnonymousPing(), tried => new CheckVendorCode(tried.Address, tried.Reference, tried.Code)), "internal operation"),
        ];

        foreach (var (declared, said) in wrong)
        {
            var refused = Assert.IsType<InvalidOperationException>(await Record.ExceptionAsync(() => HostAsync(db, declared)));
            Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);
            Assert.Contains(said, refused.Message, StringComparison.Ordinal);
        }
    }
}

/// <summary>A vendor that makes codes in a form of its own and judges them, and what each address's tests have it do.</summary>
internal static class CodeVendor
{
    public static readonly ConcurrentDictionary<string, ConcurrentQueue<(string Reference, string Code)>> Sent = new();

    public static readonly ConcurrentDictionary<string, ConcurrentQueue<(string Reference, string Code)>> Checks = new();

    /// <summary>Addresses whose pending code it sends again, under the reference it has.</summary>
    public static readonly ConcurrentDictionary<string, bool> Reusing = new();

    public static readonly ConcurrentDictionary<string, bool> Refusing = new();

    public static readonly ConcurrentDictionary<string, bool> Unreachable = new();

    public static readonly ConcurrentDictionary<string, string> Answering = new();

    public static readonly ConcurrentDictionary<string, SignInCodeVerdict> Verdicts = new();

    /// <summary>What happens while it's asked about an address's code.</summary>
    public static readonly ConcurrentDictionary<string, Func<Task>> Checking = new();

    public static (string Reference, string Code) Last(string address) => Sent[address].Last();
}

[Operation("identity.ask_vendor_code", "sign-in", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent,
    Errors = ["probe.refused"])]
public sealed record AskVendorCode(Guid Id, [property: Personal] string To) : IOperation<string>;

internal sealed class AskVendorCodeHandler : IOperationHandler<AskVendorCode, string>
{
    public Task<Result<string>> HandleAsync(AskVendorCode operation, OperationContext context, CancellationToken ct)
    {
        if (CodeVendor.Refusing.ContainsKey(operation.To))
        {
            return Task.FromResult<Result<string>>(Error.Unavailable("probe.refused", "The vendor refused it."));
        }
        var sent = CodeVendor.Sent.GetOrAdd(operation.To, _ => new());
        var code = CodeVendor.Reusing.ContainsKey(operation.To) && !sent.IsEmpty ? sent.Last() : ("VE" + operation.Id.ToString("N"), "K7-" + Guid.NewGuid().ToString("N")[..6]);
        sent.Enqueue(code);
        return Task.FromResult<Result<string>>(CodeVendor.Answering.GetValueOrDefault(operation.To, code.Item1));
    }
}

[Operation("identity.check_vendor_code", "sign-in", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent,
    Errors = ["probe.refused"])]
public sealed record CheckVendorCode([property: Personal] string To, string Reference, [property: Secret] string Code) : IOperation<SignInCodeVerdict>;

internal sealed class CheckVendorCodeHandler : IOperationHandler<CheckVendorCode, SignInCodeVerdict>
{
    public async Task<Result<SignInCodeVerdict>> HandleAsync(CheckVendorCode operation, OperationContext context, CancellationToken ct)
    {
        CodeVendor.Checks.GetOrAdd(operation.To, _ => new()).Enqueue((operation.Reference, operation.Code));
        if (CodeVendor.Checking.TryGetValue(operation.To, out var checking))
        {
            await checking().WaitAsync(ct);
        }
        if (CodeVendor.Unreachable.ContainsKey(operation.To))
        {
            return Error.Unavailable("probe.refused", "The vendor didn't answer.");
        }
        return CodeVendor.Verdicts.TryGetValue(operation.To, out var verdict) ? verdict
            : CodeVendor.Sent[operation.To].Contains((operation.Reference, operation.Code)) ? SignInCodeVerdict.Right : SignInCodeVerdict.Wrong;
    }
}

/// <summary>A check whose code a job's stored input would keep whole: refused as the Host starts.</summary>
[Operation("identity.check_vendor_code_openly", "sign-in", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record CheckVendorCodeOpenly(string Reference, [property: Personal] string Code) : IOperation<SignInCodeVerdict>;

internal sealed class CheckVendorCodeOpenlyHandler : IOperationHandler<CheckVendorCodeOpenly, SignInCodeVerdict>
{
    public Task<Result<SignInCodeVerdict>> HandleAsync(CheckVendorCodeOpenly operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<SignInCodeVerdict>>(SignInCodeVerdict.Right);
}

/// <summary>A check anyone could send: refused as the Host starts.</summary>
[Operation("identity.check_vendor_code_publicly", "anyone", Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record CheckVendorCodePublicly([property: Secret] string Code) : IOperation<SignInCodeVerdict>;

internal sealed class CheckVendorCodePubliclyHandler : IOperationHandler<CheckVendorCodePublicly, SignInCodeVerdict>
{
    public Task<Result<SignInCodeVerdict>> HandleAsync(CheckVendorCodePublicly operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<SignInCodeVerdict>>(SignInCodeVerdict.Right);
}
