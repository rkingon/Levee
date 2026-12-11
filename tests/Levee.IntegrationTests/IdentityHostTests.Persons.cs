using System.Net;
using System.Web;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A person the Tool makes holding a confirmed address, who signs in as anyone does, by a code to it: one person however the
/// address is written, however many Tools run at once, and never an address a guest's sign-in is confirming for itself.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>Guests, and a code by email or by text.</summary>
    private static void Seeded(SignInMethods m)
    {
        Guests(m);
        m.SmsCodes(code => new SendTextCode(code.Address, code.Code));
    }

    private static string Phone() => $"+1555{Random.Shared.Next(1_000_000, 9_999_999)}";

    private static Task<string> PersonAsync(Database db, string address)
    {
        var owner = NpgsqlDataSource.Create(db.Owner);
        return Using(owner, LeveeIdentitySetup.PersonAsync(owner, address, Ct));

        static async Task<string> Using(NpgsqlDataSource owner, Task<string> made)
        {
            await using (owner)
            {
                return await made;
            }
        }
    }

    /// <summary>Signs in by a code sent <paramref name="via"/> to <paramref name="address"/>, from an authorization, answering the subject.</summary>
    private static async Task<string> CodeSubjectAsync(HttpClient http, string via, string address)
    {
        var authorization = Authorization.New();
        using var first = await http.GetAsync(authorization.Url, Ct);
        var back = HttpUtility.ParseQueryString(At(first).Query)["ReturnUrl"]!;
        using var sent = await PostAsync(http, "Identity/Account/Code", "Send", ("Via", via), ("Address", address), ("ReturnUrl", back));
        using var verified = await VerifyAsync(http, Levee.Identity.Addresses.Classify(address)!.Value.Address);
        Assert.Equal(back, verified.Headers.Location?.ToString());
        using var coded = await http.GetAsync(back.TrimStart('/'), Ct);
        var tokens = await RedeemAsync(http, authorization, coded);
        return (await SendAsync(http, "identity.whoami", new { }, Access(tokens))).Body.GetProperty("subject").GetString()!;
    }

    /// <summary>A guest started on a browser of its own, its subject.</summary>
    private async Task<string> NewGuestAsync(WebApplication app)
    {
        using var http = Client(app);
        return (await SendAsync(http, "identity.whoami", new { }, Access(await GuestAsync(http)))).Body.GetProperty("subject").GetString()!;
    }

    private static async Task<GuestRow?> DecideAsync(WebApplication app, string guest, CodeChannel channel, string address)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<GuestStore>().DecideAsync(guest, guest, Accounts.Proof(channel, address), Ct);
    }

    /// <summary>Waits until a session other than <paramref name="holder"/>'s waits on a lock it holds.</summary>
    private static async Task BlockedOnAsync(Database db, NpgsqlConnection holder, int waiting = 1)
    {
        await using var watcher = new NpgsqlConnection(db.Owner);
        await watcher.OpenAsync(Ct);
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(10));
        await using var blocked = new NpgsqlCommand("select count(*) from pg_stat_activity where $1 = any(pg_blocking_pids(pid))", watcher)
        {
            Parameters = { new() { Value = holder.ProcessID } },
        };
        while ((long)(await blocked.ExecuteScalarAsync(patience.Token))! < waiting)
        {
            await Task.Delay(25, patience.Token);
        }
    }

    /// <summary>Waits until <paramref name="waiting"/> sessions wait on an address's claim.</summary>
    private static async Task ClaimWaitedOnAsync(Database db, int waiting = 1)
    {
        await using var watcher = new NpgsqlConnection(db.Owner);
        await watcher.OpenAsync(Ct);
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(10));
        await using var blocked = new NpgsqlCommand("select count(*) from pg_locks where locktype = 'advisory' and not granted", watcher);
        while ((long)(await blocked.ExecuteScalarAsync(patience.Token))! < waiting)
        {
            await Task.Delay(25, patience.Token);
        }
    }

    /// <summary>The address's claim, held by the test on a connection of its own until it commits.</summary>
    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> ClaimAsync(Database db, CodeChannel channel, string key)
    {
        var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using var claim = new NpgsqlCommand("select pg_advisory_xact_lock(hashtextextended($1, 0))", connection, transaction)
        {
            Parameters = { new() { Value = AddressClaim.Lock(channel, key) } },
        };
        await claim.ExecuteNonQueryAsync(Ct);
        return (connection, transaction);
    }

    [Fact]
    public async Task A_person_the_Tool_makes_signs_in_by_a_code_as_one_person_however_the_address_is_written()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Seeded);
        var phone = Phone();
        var email = $"Eve.{Guid.NewGuid():N}@Example.test";

        var seeded = await PersonAsync(db, $"{phone[..2]} ({phone[2..5]}) {phone[5..8]}-{phone[8..]}");
        var again = await PersonAsync(db, phone);
        var mailbox = await PersonAsync(db, email);
        var mailboxAgain = await PersonAsync(db, email.ToLowerInvariant());
        using var byText = Client(app);
        using var byEmail = Client(app);

        Assert.Equal(seeded, again);
        Assert.Equal(mailbox, mailboxAgain);
        Assert.Equal(seeded, await CodeSubjectAsync(byText, "sms", phone));
        Assert.Equal(mailbox, await CodeSubjectAsync(byEmail, "email", email));
        var person = (await FindAsync(app, mailbox))!;
        Assert.Equal((email.ToLowerInvariant(), true), (person.Email, person.EmailConfirmed));
        Assert.Equal(1L, await CountAsync(db, $"""select count(*) from identity."AspNetUsers" where "PhoneNumber" = '{phone}' and "PhoneNumberConfirmed" """));
    }

    [Fact]
    public async Task A_persona_is_an_address_of_a_code_method_and_signs_in_only_by_one_the_Host_declares()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        var phone = Phone();

        var made = await PersonAsync(db, phone);
        var notOne = await Assert.ThrowsAsync<ArgumentException>(() => PersonAsync(db, $"+call{phone[1..]}"));
        var misplaced = await Assert.ThrowsAsync<ArgumentException>(() => PersonAsync(db, $"(-{phone})"));
        using var http = Client(app);
        using var undeclared = await PostAsync(http, "Identity/Account/Code", "Send", ("Via", "sms"), ("Address", phone), ("ReturnUrl", "/"));

        Assert.NotEmpty(made);
        Assert.StartsWith("The Tool asked LeveeIdentitySetup.PersonAsync for the person holding an address that's neither", notOne.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: ", misplaced.Message, StringComparison.Ordinal);
        // A Host with no text codes has no way in by one: the persona waits for the Host that declares them.
        Assert.Equal(HttpStatusCode.NotFound, undeclared.StatusCode);
    }

    [Fact]
    public async Task Tools_racing_for_one_address_make_one_person()
    {
        var db = await DatabaseAsync();
        var phone = Phone();

        var made = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => PersonAsync(db, i % 2 == 0 ? phone : $"{phone[..2]} {phone[2..]}")));

        Assert.Single(made.Distinct());
        Assert.Equal(1L, await CountAsync(db, $"""select count(*) from identity."AspNetUsers" where "PhoneNumber" = '{phone}'"""));
    }

    [Fact]
    public async Task An_address_a_guest_is_confirming_is_refused_the_Tool_until_its_the_guests()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Seeded);
        var guest = await NewGuestAsync(app);
        var phone = Phone();
        var decided = await DecideAsync(app, guest, CodeChannel.Sms, phone);

        var reserved = await Assert.ThrowsAsync<InvalidOperationException>(() => PersonAsync(db, phone));
        using (var scope = app.Services.CreateScope())
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<Accounts>().ResumeAsync(decided!, (await FindAsync(app, guest))!, Ct));
        }
        var after = await PersonAsync(db, phone);

        Assert.StartsWith("The Tool asked LeveeIdentitySetup.PersonAsync for the person holding an address a guest's sign-in is confirming", reserved.Message, StringComparison.Ordinal);
        Assert.Equal(guest, after);
    }

    [Fact]
    public async Task A_guests_decision_taken_while_the_Tool_waits_on_the_address_is_what_the_Tool_finds()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Seeded);
        var guest = await NewGuestAsync(app);
        var phone = Phone();
        var (connection, transaction) = await ClaimAsync(db, CodeChannel.Sms, phone);
        await using (connection)
        {
            var tool = PersonAsync(db, phone);
            await BlockedOnAsync(db, connection);
            // A decision another Host made meanwhile, under the claim the Tool waits on.
            await using (var decide = new NpgsqlCommand(
                $"update identity.levee_guests set member = subject, proof = 'sms:{phone}', decided_at = now() where subject = '{guest}'", connection, transaction))
            {
                await decide.ExecuteNonQueryAsync(Ct);
            }
            await transaction.CommitAsync(Ct);

            var reserved = await Assert.ThrowsAsync<InvalidOperationException>(() => tool);
            Assert.Contains("a guest's sign-in is confirming", reserved.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_guests_decision_holds_the_address_through_its_write_and_finds_a_person_made_while_it_waited()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Seeded);
        var (first, second) = (await NewGuestAsync(app), await NewGuestAsync(app));
        var (phone, other) = (Phone(), Phone());

        // The decision waits on its own guest's row while it holds the address: the Tool waits behind it, and finds it decided.
        await using (var row = new NpgsqlConnection(db.Owner))
        {
            await row.OpenAsync(Ct);
            await using var held = await row.BeginTransactionAsync(Ct);
            await using (var hold = new NpgsqlCommand($"select 1 from identity.levee_guests where subject = '{first}' for update", row, held))
            {
                await hold.ExecuteNonQueryAsync(Ct);
            }
            var deciding = DecideAsync(app, first, CodeChannel.Sms, phone);
            await BlockedOnAsync(db, row);
            var tool = PersonAsync(db, phone);
            await ClaimWaitedOnAsync(db);
            Assert.False(tool.IsCompleted, "The Tool didn't wait on the decision's claim.");
            await held.RollbackAsync(Ct);
            Assert.NotNull(await deciding);
            await Assert.ThrowsAsync<InvalidOperationException>(() => tool);
        }

        // The converse: a person confirmed while the decision waits on the claim is who the address names, so it isn't decided.
        var (connection, transaction) = await ClaimAsync(db, CodeChannel.Sms, other);
        await using (connection)
        {
            var deciding = DecideAsync(app, second, CodeChannel.Sms, other);
            await BlockedOnAsync(db, connection);
            await using (var confirm = new NpgsqlCommand(
                $"""update identity."AspNetUsers" set "PhoneNumber" = '{other}', "PhoneNumberConfirmed" = true where "Id" = '{first}'""", connection, transaction))
            {
                await confirm.ExecuteNonQueryAsync(Ct);
            }
            await transaction.CommitAsync(Ct);

            Assert.Null(await deciding);
        }
    }

    [Fact]
    public async Task Two_spellings_of_one_mailbox_are_one_claim()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Seeded);
        var guest = await NewGuestAsync(app);
        var local = Guid.NewGuid().ToString("N")[..8];
        var (final, medial) = ($"{local}ς@example.test", $"{local}σ@example.test");

        Assert.Equal(Levee.Addresses.Email(final), final);
        Assert.Equal(Levee.Addresses.Email(medial), medial);
        Assert.NotEqual(Accounts.Proof(CodeChannel.Email, final), Accounts.Proof(CodeChannel.Email, medial));
        Assert.NotNull(await DecideAsync(app, guest, CodeChannel.Email, final));

        var reserved = await Assert.ThrowsAsync<InvalidOperationException>(() => PersonAsync(db, medial));
        Assert.Contains("a guest's sign-in is confirming", reserved.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_registration_whose_address_another_confirmed_while_its_code_waited_signs_into_that_person_and_goes()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passwords()));
        var address = Address();
        var other = await PersonAsync(db, Address());
        using var http = Client(app);
        using var registered = await PostAsync(http, "Identity/Account/Register", "Password", ("Name", address), ("Password", "Correct-horse-7"), ("ReturnUrl", "/"));
        var registering = (string)(await OwnerScalarAsync(db, "select subject from identity.levee_registrations order by started_at desc limit 1"))!;

        // The code's page finds no holder, then waits on the claim while another account confirms the address.
        var (connection, transaction) = await ClaimAsync(db, CodeChannel.Email, address.ToUpperInvariant());
        HttpResponseMessage verified;
        await using (connection)
        {
            var verifying = VerifyAsync(http, address);
            await ClaimWaitedOnAsync(db);
            await using (var confirm = new NpgsqlCommand($"""
                update identity."AspNetUsers" set "Email" = '{address}', "NormalizedEmail" = upper('{address}'), "EmailConfirmed" = true where "Id" = '{other}'
                """, connection, transaction))
            {
                await confirm.ExecuteNonQueryAsync(Ct);
            }
            await transaction.CommitAsync(Ct);
            verified = await verifying;
        }
        var authorization = Authorization.New();
        using var back = await http.GetAsync(authorization.Url, Ct);
        var signedIn = (await SendAsync(http, "identity.whoami", new { }, Access(await RedeemAsync(http, authorization, back)))).Body.GetProperty("subject").GetString();

        Assert.Equal("/", verified.Headers.Location?.ToString());
        Assert.Equal(other, signedIn);
        Assert.Null(await FindAsync(app, registering));
        verified.Dispose();
    }

    [Fact]
    public async Task A_persona_is_the_mailbox_written_never_another_spelling_an_account_holds()
    {
        var db = await DatabaseAsync();
        var local = Guid.NewGuid().ToString("N")[..8];

        var final = await PersonAsync(db, $"{local}ς@example.test");
        var medial = await Assert.ThrowsAsync<InvalidOperationException>(() => PersonAsync(db, $"{local}σ@example.test"));

        Assert.NotEmpty(final);
        Assert.StartsWith("The Tool asked LeveeIdentitySetup.PersonAsync for the person holding an email another account holds spelled otherwise", medial.Message, StringComparison.Ordinal);
    }

    /// <summary>What the Code page says when the address it proved can't sign in here, as the page encodes it.</summary>
    private const string NotHere = "This address can&#x27;t sign you in here.";

    /// <summary>A pair of mailboxes Identity normalizes alike, which a mail server may deliver to two people: <c>ς</c> and <c>σ</c>.</summary>
    private static (string Final, string Medial) Confusable()
    {
        var local = Guid.NewGuid().ToString("N")[..8];
        return ($"{local}ς@example.test", $"{local}σ@example.test");
    }

    private static string WrongCode(string address) => Outbox.Last(address) == "000000" ? "111111" : "000000";

    [Fact]
    public async Task A_code_to_a_mailbox_another_account_holds_spelled_otherwise_signs_into_no_one_and_its_guest_stays()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Seeded);
        var (final, medial) = Confusable();
        var holder = await PersonAsync(db, medial);
        using var http = Client(app);
        var guest = (await SendAsync(http, "identity.whoami", new { }, Access(await GuestAsync(http)))).Body.GetProperty("subject").GetString()!;
        var authorization = Authorization.New();
        using var first = await http.GetAsync(authorization.Url, Ct);
        var back = HttpUtility.ParseQueryString(At(first).Query)["ReturnUrl"]!;

        using var sent = await SendCodeAsync(http, final, back);
        using var wrong = await VerifyAsync(http, final, WrongCode(final));
        using var refused = await VerifyAsync(http, final);
        var page = await refused.Content.ReadAsStringAsync(Ct);

        // Until the code proves the mailbox it answers as an address with no account: a wrong code counts towards no one's lockout.
        Assert.Contains("That code isn&#x27;t right.", await wrong.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(0, (await FindAsync(app, holder))!.AccessFailedCount);
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains(NotHere, page, StringComparison.Ordinal);
        // The way back to sign-in, carrying the authorization; never another code to the same address.
        Assert.Contains($"href=\"/Identity/Account/Login?returnUrl={Uri.EscapeDataString(back)}\"", page.Replace("&amp;", "&", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("handler=Send", page, StringComparison.Ordinal);
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(guest, StringComparison.Ordinal));
        Assert.Equal(true, await OwnerScalarAsync(db, $"select member is null from identity.levee_guests where subject = '{guest}'"));
        Assert.Equal(0L, await CountAsync(db, $"""select count(*) from identity."AspNetUsers" where "Email" = '{final}'"""));
        // Still the guest at the provider: its next authorization asks no one to sign in.
        var again = Authorization.New("&levee_guest=1");
        using var guestBack = await http.GetAsync(again.Url, Ct);
        Assert.Equal(guest, (await SendAsync(http, "identity.whoami", new { }, Access(await RedeemAsync(http, again, guestBack)))).Body.GetProperty("subject").GetString());
    }

    [Fact]
    public async Task A_claim_that_finds_the_mailbox_held_spelled_otherwise_meanwhile_signs_into_no_one()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Seeded);
        var (final, medial) = Confusable();
        var other = await PersonAsync(db, Address());
        using var http = Client(app);
        using var sent = await SendCodeAsync(http, final);

        // The page finds no holder, then waits on the claim while another account confirms the other spelling.
        var (connection, transaction) = await ClaimAsync(db, CodeChannel.Email, final.ToUpperInvariant());
        HttpResponseMessage verified;
        await using (connection)
        {
            var verifying = VerifyAsync(http, final);
            await BlockedOnAsync(db, connection);
            await using (var confirm = new NpgsqlCommand("""
                update identity."AspNetUsers" set "Email" = $1, "NormalizedEmail" = $2, "EmailConfirmed" = true where "Id" = $3
                """, connection, transaction)
            {
                Parameters = { new() { Value = medial }, new() { Value = medial.ToUpperInvariant() }, new() { Value = other } },
            })
            {
                await confirm.ExecuteNonQueryAsync(Ct);
            }
            await transaction.CommitAsync(Ct);
            verified = await verifying;
        }
        using (verified)
        {
            Assert.Equal(final.ToUpperInvariant(), medial.ToUpperInvariant());
            Assert.Null(verified.Headers.Location);
            Assert.Contains(NotHere, await verified.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
            Assert.Equal(0L, await CountAsync(db, $"""select count(*) from identity."AspNetUsers" where "Email" = '{final}'"""));
        }
    }

    [Fact]
    public async Task A_mailbox_written_in_another_case_is_one_mailbox_and_signs_into_its_account()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Seeded);
        var local = Guid.NewGuid().ToString("N")[..8];
        var seeded = await PersonAsync(db, $"Eve.{local}@Example.test");
        // An account another writer stored as it was typed: sign-in keeps an email lower-cased, and compares the held one so too.
        var mixed = await PersonAsync(db, Address());
        var typed = $"Mixed.{local}@Example.test";
        await OwnerAsync(db, $"""
            update identity."AspNetUsers" set "Email" = '{typed}', "NormalizedEmail" = '{typed.ToUpperInvariant()}', "EmailConfirmed" = true where "Id" = '{mixed}'
            """);
        using var upper = Client(app);
        using var lower = Client(app);

        Assert.Equal(seeded, await CodeSubjectAsync(upper, "email", $"EVE.{local.ToUpperInvariant()}@EXAMPLE.TEST"));
        Assert.Equal(mixed, await CodeSubjectAsync(lower, "email", typed.ToLowerInvariant()));
    }

    [Fact]
    public async Task A_registration_by_a_mailbox_another_account_holds_spelled_otherwise_goes_and_the_holder_stays()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passwords()));
        var (final, medial) = Confusable();
        var holder = await PersonAsync(db, medial);
        using var http = Client(app);
        using var registered = await PostAsync(http, "Identity/Account/Register", "Password", ("Name", final), ("Password", "Correct-horse-7"), ("ReturnUrl", "/"));
        var registering = (string)(await OwnerScalarAsync(db, "select subject from identity.levee_registrations order by started_at desc limit 1"))!;

        using var refused = await VerifyAsync(http, final);

        Assert.Contains(NotHere, await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Null(await FindAsync(app, registering));
        Assert.Equal((medial, true), ((await FindAsync(app, holder))!.Email, (await FindAsync(app, holder))!.EmailConfirmed));
    }
}
