using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Levee.IntegrationTests;

/// <summary>
/// A person's own verified addresses, typed and saying how each is held, and who holds an address confirmed: the platform's
/// own caller's to ask, never by an address only vouched for.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static async Task ConfirmAsync(WebApplication app, string subject, string? email = null, string? phone = null)
    {
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var user = (await users.FindByIdAsync(subject))!;
        if (email is not null)
        {
            (user.Email, user.EmailConfirmed) = (email, true);
            user.NormalizedEmail = users.NormalizeEmail(email);
        }
        if (phone is not null)
        {
            (user.PhoneNumber, user.PhoneNumberConfirmed) = (phone, true);
        }
        Assert.True((await users.UpdateAsync(user)).Succeeded);
    }

    /// <summary>A send its handler refused, answered as a bug is, and what the refusal said in the log.</summary>
    private static async Task<string> RefusedAsync<T>(Logs logs, Func<Task<Result<T>>> send)
    {
        logs.Entries.Clear();
        var result = await send();
        Assert.Equal(ErrorKind.Internal, result.Error?.Kind);
        var refused = logs.Entries.Select(e => e.Exception).OfType<InvalidOperationException>().First();
        Assert.Contains("Fix: ", refused.Message, StringComparison.Ordinal);
        return refused.Message;
    }

    [Fact]
    public async Task A_person_reads_their_own_addresses_each_saying_how_its_held()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Vouching, services: TestProviderAdded);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var (shared, own) = (Address(), Address());
        var ada = await NewAccountAsync(app, Guid.NewGuid().ToString("N"), $"Ada|{shared}|true");
        var bo = await NewAccountAsync(app, Guid.NewGuid().ToString("N"), $"Bo|{shared.ToUpperInvariant()}|true");
        var cy = await NewAccountAsync(app, Guid.NewGuid().ToString("N"), $"Cy|{own}|true");
        var phone = $"+1555{Random.Shared.Next(1_000_000, 9_999_999)}";
        await ConfirmAsync(app, ada, phone: phone);
        await ConfirmAsync(app, cy, email: own);

        var adas = await dispatcher.SendAsync(new MyAddresses(), new Person(ada), Ct);
        var bos = await dispatcher.SendAsync(new MyAddresses(), new Person(bo), Ct);
        var cys = await dispatcher.SendAsync(new MyAddresses(), new Person(cy), Ct);
        var platform = new SystemPrincipal("platform-admin");
        var byVouched = await dispatcher.SendAsync(new AddressHolderOf(shared), platform, Ct);
        var byPhone = await dispatcher.SendAsync(new AddressHolderOf($"+1 (555) {phone[5..8]}-{phone[8..]}"), platform, Ct);
        var byEmail = await dispatcher.SendAsync(new AddressHolderOf(own.ToUpperInvariant()), platform, Ct);
        var byText = await dispatcher.SendAsync(new AddressHolderOf($"+call{phone[1..]}"), platform, Ct);

        Assert.Equal([new(phone, AddressKind.Phone, AddressVerification.Confirmed), new(shared, AddressKind.Email, AddressVerification.Vouched)], adas.Value);
        // A provider's word two people share is each one's, said as vouched.
        Assert.Equal([new HeldAddress(shared, AddressKind.Email, AddressVerification.Vouched)], bos.Value);
        // Confirmed on the account, and vouched too: once, as confirmed.
        Assert.Equal([new HeldAddress(own, AddressKind.Email, AddressVerification.Confirmed)], cys.Value);
        Assert.Null(byVouched.Value.Subject);
        Assert.Equal(ada, byPhone.Value.Subject);
        Assert.Equal(cy, byEmail.Value.Subject);
        Assert.Null(byText.Value.Subject);
        // What an invitation is matched against is as it was.
        Assert.Equal([Addresses.Canonical(phone)!, Addresses.Canonical(shared)!], await VerifiedOfAsync(app, ada));
    }

    [Fact]
    public async Task A_persons_addresses_are_read_by_them_alone_and_never_kept()
    {
        var db = await DatabaseAsync();
        var logs = new Logs();
        await using var app = await HostAsync(db, Codes, services: s => s.AddSingleton<ILoggerProvider>(logs));
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        using var http = Client(app);
        var address = Address();
        var subject = (await SendAsync(http, "identity.whoami", new { }, Access(await CodeSignInAsync(http, address)))).Body.GetProperty("subject").GetString()!;
        var person = new Person(subject);

        var mine = await dispatcher.SendAsync(new MyAddresses(), person, Ct);
        var notAPerson = await RefusedAsync(logs, () => dispatcher.SendAsync(new MyAddresses(), new StaffMember(subject, "s"), Ct));
        var kept = await RefusedAsync(logs, () => dispatcher.SendAsync(new MyAddressesKept(), person, Ct));
        var sentFromKept = await RefusedAsync(logs, () => dispatcher.SendAsync(new MyAddressesShared(), person, Ct));
        logs.Entries.Clear();
        var streamed = await dispatcher.SendAsync(new StreamedShared(), person, Ct);
        var streamedRefusal = logs.Entries.Select(e => e.Exception).OfType<InvalidOperationException>().First().Message;

        Assert.Equal([new HeldAddress(address, AddressKind.Email, AddressVerification.Confirmed)], mine.Value);
        Assert.StartsWith("addresses.mine asked ICallerAddresses for its caller's addresses as StaffMember, which isn't a person", notAPerson, StringComparison.Ordinal);
        Assert.StartsWith("addresses.mine_kept called ICallerAddresses.MineAsync in a [Cached] read (addresses.mine_kept)", kept, StringComparison.Ordinal);
        Assert.StartsWith("addresses.mine called ICallerAddresses.MineAsync in a [Cached] read (addresses.mine_shared)", sentFromKept, StringComparison.Ordinal);
        // Sent from a stream the kept read reads: part of it all the same.
        Assert.Equal(-1, streamed.Value);
        Assert.StartsWith("addresses.mine called ICallerAddresses.MineAsync in a [Cached] read (addresses.streamed_shared)", streamedRefusal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_a_kept_reads_admissions_send_reads_no_address_its_streams_included()
    {
        var db = await DatabaseAsync();
        var logs = new Logs();
        var admission = new ReadsMineAsItAdmits();
        await using var app = await HostAsync(db, Codes, services: s => s.AddSingleton<ILoggerProvider>(logs).AddScoped<IAdmission>(sp =>
        {
            admission.Dispatcher = sp.GetRequiredService<Dispatcher>();
            return admission;
        }));
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        using var http = Client(app);
        var subject = (await SendAsync(http, "identity.whoami", new { }, Access(await CodeSignInAsync(http, Address())))).Body.GetProperty("subject").GetString()!;
        var person = new Person(subject);

        await dispatcher.SendAsync(new AdmittedRead(), person, Ct);
        logs.Entries.Clear();
        await dispatcher.SendAsync(new AdmittedKeptRead(), person, Ct);
        var refusal = logs.Entries.Select(e => e.Exception).OfType<InvalidOperationException>().First().Message;
        await dispatcher.SendAsync(new OpensAdmitted(), person, Ct);
        logs.Entries.Clear();
        await dispatcher.SendAsync(new OpensAdmittedKept(), person, Ct);
        var opened = logs.Entries.Select(e => e.Exception).OfType<InvalidOperationException>().First().Message;

        Assert.Equal([1, -1, 1, -1], admission.Read);
        Assert.StartsWith("addresses.mine called ICallerAddresses.MineAsync in a [Cached] read (addresses.admitted_kept)", refusal, StringComparison.Ordinal);
        // A stream's admission, the stream opened by a kept read: part of it all the same.
        Assert.StartsWith("addresses.mine called ICallerAddresses.MineAsync in a [Cached] read (addresses.opens_admitted_kept)", opened, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Host_that_replaces_Identitys_normalizer_doesnt_start()
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, Codes,
            services: s => s.Replace(ServiceDescriptor.Scoped<ILookupNormalizer, LowerNormalizer>())));

        Assert.StartsWith("The Host replaces Identity's ILookupNormalizer with LowerNormalizer", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: ", refused.Message, StringComparison.Ordinal);
    }

    private sealed class LowerNormalizer : ILookupNormalizer
    {
        public string? NormalizeName(string? name) => name?.ToLowerInvariant();

        public string? NormalizeEmail(string? email) => email?.ToLowerInvariant();
    }

    [Fact]
    public async Task Who_holds_an_address_is_the_platforms_own_caller_to_ask_whatever_the_policy_grants()
    {
        var db = await DatabaseAsync();
        var logs = new Logs();
        await using var app = await HostAsync(db, Codes, services: s => s.Replace(ServiceDescriptor.Singleton<IAccessPolicy, GrantingEverything>()).AddSingleton<ILoggerProvider>(logs));
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        using var http = Client(app);
        var address = Address();
        var subject = (await SendAsync(http, "identity.whoami", new { }, Access(await CodeSignInAsync(http, address)))).Body.GetProperty("subject").GetString()!;
        var lookup = new AddressHolderOf(address);

        Principal[] platform = [new SystemPrincipal("platform-admin"), new JobPrincipal("platform-admin", System: true), new StaffMember("staff-1", "s"),
            new Backoffice("backoffice", new HashSet<string>(["staff-admin"]))];
        Principal[] others = [new Outsider("someone"), new Outsider("ops-1", Operator: true), new JobPrincipal(subject, System: false),
            new JobPrincipal("platform-admin", System: true, Scope: "acme")];
        List<string?> found = [];
        foreach (var caller in platform)
        {
            found.Add((await dispatcher.SendAsync(lookup, caller, Ct)).Value.Subject);
        }
        List<string> refused = [];
        foreach (var caller in others)
        {
            refused.Add(await RefusedAsync(logs, () => dispatcher.SendAsync(lookup, caller, Ct)));
        }
        var listed = await RefusedAsync(logs, () => dispatcher.SendAsync(new ListedAddressHolderOf(address), new SystemPrincipal("platform-admin"), Ct));
        var overHttp = await SendAsync(http, "addresses.holder", new { address }, null);

        Assert.All(found, f => Assert.Equal(subject, f));
        Assert.All(refused, r => Assert.StartsWith("addresses.holder asked IAddressHolders who holds an address as ", r, StringComparison.Ordinal));
        Assert.StartsWith("addresses.holder_listed asked IAddressHolders who holds an address from an operation not declared Platform = true, Internal = true", listed, StringComparison.Ordinal);
        // Internal: no client of the catalog's reaches it.
        Assert.Equal(System.Net.HttpStatusCode.NotFound, overHttp.Status);
    }

    [Fact]
    public async Task Who_holds_a_mailbox_is_never_an_account_holding_it_spelled_otherwise()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var (final, medial) = Confusable();
        var holder = await PersonAsync(db, medial);

        var asWritten = (await dispatcher.SendAsync(new AddressHolderOf(medial), new SystemPrincipal("platform-admin"), Ct)).Value.Subject;
        var otherwise = (await dispatcher.SendAsync(new AddressHolderOf(final), new SystemPrincipal("platform-admin"), Ct)).Value.Subject;

        Assert.Equal(holder, asWritten);
        // Sign-in signs no one into it by a code to the other spelling, so neither is it who holds that one.
        Assert.Null(otherwise);
    }
}
