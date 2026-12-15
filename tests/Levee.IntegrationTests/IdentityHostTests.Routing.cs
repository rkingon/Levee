using System.Collections.Concurrent;
using System.Net;
using System.Web;
using Levee.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// An address routed to its sign-in method: the app's read asked wherever a code would be issued or redeemed, only none
/// letting one be; a routed address sent to its provider from stock Login; a routed address no way in when one is removed.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static void Routed(SignInMethods m) => Supplied(m.RoutesAddresses(address => new RouteSignInAddress(address)));

    private static Task<long> CodesToAsync(Database db, string address) =>
        CountAsync(db, $"select count(*) from identity.levee_sign_in_codes where address = '{address}'");

    private static async Task<(int Attempts, bool Spent)> CodeRowAsync(Database db, string address)
    {
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("select attempts, consumed_at is not null from identity.levee_sign_in_codes where address = @a order by created_at desc limit 1", owner);
        command.Parameters.AddWithValue("a", address);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        return (reader.GetInt32(0), reader.GetBoolean(1));
    }

    [Fact]
    public async Task Stock_login_sends_a_routed_address_to_its_provider_and_keeps_every_method_for_another()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys) = (Provider(), SchemeName(), Keys());
        Supply(name, provider);
        await using var app = await HostAsync(db, m => Routed(m.Passkeys().Passwords()), services: Reaching(keys, provider));
        var (held, unknown, open) = (Address(), Address(), Address());
        using (var first = Client(app))
        {
            await SendCodeAsync(first, held);
            await VerifyAsync(first, held);
        }
        RoutedAddresses.Schemes[held] = name;
        RoutedAddresses.Schemes[unknown] = name;
        using var http = Client(app);

        var login = await http.GetStringAsync("Identity/Account/Login", Ct);
        using var heldSent = await SendCodeAsync(http, held.ToUpperInvariant(), "/somewhere");
        using var unknownSent = await SendCodeAsync(http, unknown, "https://elsewhere.test/");
        using var openSent = await SendCodeAsync(http, open);
        using var back = await CalledBackAsync(http, provider.Approve(unknownSent, Guid.NewGuid().ToString("N")));
        using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await back.Content.ReadAsStringAsync(Ct))));
        using var other = Client(app);
        using var returning = await SendCodeAsync(other, held, "/somewhere");
        using var returned = await CalledBackAsync(other, provider.Approve(returning, Guid.NewGuid().ToString("N")));
        using var madeThere = await PostAsync(other, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await returned.Content.ReadAsStringAsync(Ct))));

        Assert.Contains("Sign in with a passkey", login, StringComparison.Ordinal);
        Assert.Contains("Email me a code", login, StringComparison.Ordinal);
        Assert.Contains("name=\"Password\"", login, StringComparison.Ordinal);
        // An address with an account and one without go the same way: where it's routed says nothing of who's signed up.
        foreach (var sent in new[] { heldSent, unknownSent })
        {
            Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
            Assert.StartsWith(provider.Authority + "authorize", sent.Headers.Location!.AbsoluteUri, StringComparison.Ordinal);
            Assert.Equal($"https://localhost/signin-external/{name}", HttpUtility.ParseQueryString(sent.Headers.Location!.Query)["redirect_uri"]);
        }
        Assert.Equal(1L, await CodesToAsync(db, held));
        Assert.Equal(0L, await CodesToAsync(db, unknown));
        Assert.Equal("/Identity/Account/Code", openSent.Headers.Location?.ToString().Split('?')[0]);
        Assert.Equal(1L, await CodesToAsync(db, open));
        Assert.Equal("/", made.Headers.Location?.ToString());
        Assert.Equal("/somewhere", madeThere.Headers.Location?.ToString());
    }

    [Fact]
    public async Task A_route_that_fails_or_names_a_scheme_not_offered_issues_no_code()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Routed);
        var (failing, unoffered) = (Address(), Address());
        RoutedAddresses.Failing[failing] = true;
        RoutedAddresses.Schemes[unoffered] = SchemeName();
        using var http = Client(app);

        using var failed = await SendCodeAsync(http, failing, "/somewhere");
        using var nowhere = await SendCodeAsync(http, unoffered);
        var page = await TextAsync(failed);

        Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
        Assert.Contains("Signing in with this address isn't possible just now.", page, StringComparison.Ordinal);
        Assert.Contains("href=\"/Identity/Account/Login?returnUrl=%2Fsomewhere\"", page, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, nowhere.StatusCode);
        Assert.Equal(0L, await CodesToAsync(db, failing));
        Assert.Equal(0L, await CodesToAsync(db, unoffered));
        Assert.Equal("", Outbox.Last(failing));
        Assert.Equal("", Outbox.Last(unoffered));
    }

    [Fact]
    public async Task A_code_sent_before_its_address_was_routed_signs_no_one_in_and_one_whose_route_is_unread_waits()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys) = (Provider(), SchemeName(), Keys());
        Supply(name, provider);
        await using var app = await HostAsync(db, Routed, services: Reaching(keys, provider));
        var (routed, waiting) = (Address(), Address());
        using var late = Client(app);
        using var patient = Client(app);
        await SendCodeAsync(late, routed);
        await SendCodeAsync(patient, waiting);

        RoutedAddresses.Schemes[routed] = name;
        using var refused = await VerifyAsync(late, routed);
        RoutedAddresses.Failing[waiting] = true;
        using var unread = await VerifyAsync(patient, waiting);
        var unreadRow = await CodeRowAsync(db, waiting);
        RoutedAddresses.Failing.TryRemove(waiting, out _);
        using var signedIn = await VerifyAsync(patient, waiting);

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains($"This address signs in with Single sign-on {name} now.", await TextAsync(refused), StringComparison.Ordinal);
        Assert.Equal((0, false), await CodeRowAsync(db, routed));
        Assert.Equal(0L, await CountAsync(db, $"""select count(*) from identity."AspNetUsers" where "NormalizedEmail" = upper('{routed}')"""));
        Assert.Equal(HttpStatusCode.OK, unread.StatusCode);
        Assert.Contains("That code can't be checked just now.", await TextAsync(unread), StringComparison.Ordinal);
        Assert.Equal((0, false), unreadRow);
        Assert.Equal("/", signedIn.Headers.Location?.ToString());
    }

    [Fact]
    public async Task Registering_a_routed_address_makes_nothing_and_goes_to_its_provider()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys) = (Provider(), SchemeName(), Keys());
        Supply(name, provider);
        await using var app = await HostAsync(db, m => Routed(m.Passwords()), services: Reaching(keys, provider));
        var address = Address();
        RoutedAddresses.Schemes[address] = name;
        var users = await CountAsync(db, """select count(*) from identity."AspNetUsers" """);
        using var http = Client(app);

        using var registered = await PostAsync(http, "Identity/Account/Register", "Password", ("Name", address), ("Password", "Correct-horse-7"), ("ReturnUrl", "/"));

        Assert.StartsWith(provider.Authority + "authorize", registered.Headers.Location!.AbsoluteUri, StringComparison.Ordinal);
        Assert.Equal(users, await CountAsync(db, """select count(*) from identity."AspNetUsers" """));
        Assert.Equal(0L, await CountAsync(db, "select count(*) from identity.levee_registrations"));
        Assert.Equal(0L, await CodesToAsync(db, address));
    }

    [Fact]
    public async Task A_passwords_second_code_goes_to_an_unrouted_address_and_a_routed_one_to_its_provider()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys, subject) = (Provider(), SchemeName(), Keys(), Guid.NewGuid().ToString("N"));
        Supply(name, provider);
        await using var app = await HostAsync(db, m => Routed(m.Passwords(secondFactor: true).SmsCodes(code => new SendTextCode(code.Address, code.Code))),
            services: Reaching(keys, provider));
        var (address, phone, inFlight) = (Address(), "+1555" + Random.Shared.Next(1_000_000, 9_999_999), Address());
        foreach (var registering in new[] { address, inFlight })
        {
            using var http = Client(app);
            await PostAsync(http, "Identity/Account/Register", "Password", ("Name", registering), ("Password", "Correct-horse-7"), ("ReturnUrl", "/"));
            await VerifyAsync(http, registering);
        }
        using var pending = Client(app);
        using var issued = await PostAsync(pending, "Identity/Account/Login", "Password", ("Name", inFlight), ("Password", "Correct-horse-7"));
        RoutedAddresses.Schemes[inFlight] = name;
        using var routedLater = await VerifyAsync(pending, inFlight);

        RoutedAddresses.Schemes[address] = name;
        using var browser = Client(app);
        var codes = await CodesToAsync(db, address);
        using var challenged = await PostAsync(browser, "Identity/Account/Login", "Password", ("Name", address), ("Password", "Correct-horse-7"));
        using var callback = await browser.GetAsync(provider.Approve(challenged, subject), Ct);
        var holder = await HolderOfAsync(app, name, subject);
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var user = (await users.FindByEmailAsync(address))!;
            await users.SetPhoneNumberAsync(user, phone);
            user.PhoneNumberConfirmed = true;
            await users.UpdateAsync(user);
        }
        using var texting = Client(app);
        using var texted = await PostAsync(texting, "Identity/Account/Login", "Password", ("Name", address), ("Password", "Correct-horse-7"));
        using var signedIn = await VerifyAsync(texting, phone);

        Assert.Equal(HttpStatusCode.OK, routedLater.StatusCode);
        Assert.Contains($"signs in with Single sign-on {name} now", await TextAsync(routedLater), StringComparison.Ordinal);
        Assert.Equal((0, false), await CodeRowAsync(db, inFlight));
        Assert.StartsWith(provider.Authority + "authorize", challenged.Headers.Location!.AbsoluteUri, StringComparison.Ordinal);
        Assert.Equal(codes, await CodesToAsync(db, address));
        // The provider's login is what signs in: the password's account isn't carried to it.
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Contains("ExternalLogin", callback.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Null(holder);
        Assert.Equal("/Identity/Account/Code", texted.Headers.Location?.ToString().Split('?')[0]);
        Assert.Equal(codes, await CodesToAsync(db, address));
        Assert.Equal("/", signedIn.Headers.Location?.ToString());
    }

    [Fact]
    public async Task A_routed_address_is_no_way_in_when_a_login_is_removed_even_routed_while_the_removal_waits()
    {
        var db = await DatabaseAsync();
        var (key, address) = (Guid.NewGuid().ToString("N"), Address());
        Action<IServiceCollection> services = TestProviderAdded;
        await using var app = await HostAsync(db, m => Routed(m.Passwords(secondFactor: true)), services: services);
        using var http = ExternalClient(app, key, "Ada");
        await SendCodeAsync(http, address);
        await VerifyAsync(http, address);
        using var added = await PostAsync(http, "Identity/Account/Logins", "Add", ("Provider", "Test"));
        using var back = await http.GetAsync(added.Headers.Location!.ToString().TrimStart('/'), Ct);
        var account = (await HolderOfAsync(app, key))!;
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            await users.AddPasswordAsync((await users.FindByIdAsync(account))!, "Correct-horse-7");
        }
        // The password moved the account's stamp: signed in again, as the person would be.
        await SendCodeAsync(http, address);
        await VerifyAsync(http, address);

        // The account's lock held elsewhere while its address is routed: the removal waiting on it reads the route after.
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var transaction = await owner.BeginTransactionAsync(Ct);
        await using (var lockIt = new NpgsqlCommand($"select pg_advisory_xact_lock(hashtextextended('levee_ways_in:' || '{account}', 0))", owner, transaction))
        {
            await lockIt.ExecuteNonQueryAsync(Ct);
        }
        var removing = PostAsync(http, "Identity/Account/Logins", "Remove", ("Provider", "Test"), ("Key", key));
        await WaitingOnAdvisoryLockAsync(db);
        RoutedAddresses.Schemes[address] = "Test";
        await transaction.CommitAsync(Ct);
        using var kept = await removing;
        RoutedAddresses.Schemes.TryRemove(address, out _);
        RoutedAddresses.Failing[address] = true;
        using var unread = await PostAsync(http, "Identity/Account/Logins", "Remove", ("Provider", "Test"), ("Key", key));
        var stillHeld = await HolderOfAsync(app, key);
        // A password with no second factor is a way in of its own, whatever the address's route.
        await using var plain = await HostAsync(db, m => Routed(m.Passwords()), services: services);
        using var plainHttp = ExternalClient(plain, key, "Ada");
        RoutedAddresses.Failing.TryRemove(address, out _);
        await SendCodeAsync(plainHttp, address);
        await VerifyAsync(plainHttp, address);
        RoutedAddresses.Schemes[address] = "Test";
        using var removed = await PostAsync(plainHttp, "Identity/Account/Logins", "Remove", ("Provider", "Test"), ("Key", key));

        Assert.Contains("the only way you have to sign in", await TextAsync(kept), StringComparison.Ordinal);
        Assert.Contains("the only way you have to sign in", await TextAsync(unread), StringComparison.Ordinal);
        Assert.Equal(account, stillHeld);
        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        Assert.Null(await HolderOfAsync(plain, key));
    }

    [Fact]
    public async Task A_route_is_held_to_an_unscoped_or_platform_read_beside_a_code_and_an_external_login()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys, address) = (Provider(), SchemeName(), Keys(), Address());
        Supply(name, provider);
        RoutedAddresses.Schemes[address] = name;

        await using var platform = await HostAsync(db, m => Supplied(m.RoutesAddresses(a => new RouteSignInAddressEverywhere(a))), services: Reaching(keys, provider));
        using var http = Client(platform);
        using var sent = await SendCodeAsync(http, address);
        var written = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, m => Supplied(m.RoutesAddresses(a => new RouteSignInAddressWritten(a)))));
        var alone = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, m => Codes(m.RoutesAddresses(a => new RouteSignInAddress(a)))));

        Assert.StartsWith(provider.Authority + "authorize", sent.Headers.Location!.AbsoluteUri, StringComparison.Ordinal);
        Assert.Contains("RouteSignInAddressWritten, named by o.SignIn.RoutesAddresses, isn't declared as sign-in sends it", written.Message, StringComparison.Ordinal);
        Assert.Contains("routes an address by RouteSignInAddress, and the Host declares no code to send it or no external login", alone.Message, StringComparison.Ordinal);
    }
}

/// <summary>Where the tests' app routes an address: the scheme's name, none, or a read that fails.</summary>
public static class RoutedAddresses
{
    public static readonly ConcurrentDictionary<string, string> Schemes = new();

    public static readonly ConcurrentDictionary<string, bool> Failing = new();

    /// <summary>Addresses whose route is read once its gate is let go.</summary>
    internal static readonly ConcurrentDictionary<string, Outbox.Gate> Gated = new();

    public static Result<string?> Answer(string address) => Failing.ContainsKey(address)
        ? Error.Unavailable("probe.unrouted", "The route's table didn't answer.")
        : Schemes.GetValueOrDefault(address);
}

[Operation("identity.route_address", "sign-in", Internal = true, Unscoped = true, Errors = ["probe.unrouted"])]
public sealed record RouteSignInAddress([property: Personal] string Address) : IOperation<string?>;

internal sealed class RouteSignInAddressHandler : IOperationHandler<RouteSignInAddress, string?>
{
    public async Task<Result<string?>> HandleAsync(RouteSignInAddress operation, OperationContext context, CancellationToken ct)
    {
        if (RoutedAddresses.Gated.TryRemove(operation.Address, out var gate))
        {
            gate.Entered.SetResult();
            await gate.Released.Task;
        }
        return RoutedAddresses.Answer(operation.Address);
    }
}

/// <summary>A route read across every tenant's verified domains, as a platform read.</summary>
[Operation("identity.route_address_everywhere", "sign-in", Internal = true, Platform = true, Errors = ["probe.unrouted"])]
public sealed record RouteSignInAddressEverywhere([property: Personal] string Address) : IOperation<string?>;

internal sealed class RouteSignInAddressEverywhereHandler : IOperationHandler<RouteSignInAddressEverywhere, string?>
{
    public Task<Result<string?>> HandleAsync(RouteSignInAddressEverywhere operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(RoutedAddresses.Answer(operation.Address));
}

/// <summary>A route that writes: refused as the Host starts.</summary>
[Operation("identity.route_address_written", "sign-in", Internal = true, Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RouteSignInAddressWritten([property: Personal] string Address) : IOperation<string?>;

internal sealed class RouteSignInAddressWrittenHandler : IOperationHandler<RouteSignInAddressWritten, string?>
{
    public Task<Result<string?>> HandleAsync(RouteSignInAddressWritten operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string?>>((string?)null);
}
