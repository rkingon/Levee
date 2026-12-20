using System.Net;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>
/// A sign-in by its code alone, on the provider's page and at a first-party client's grant: the account's count of wrong tries
/// ended only once nothing else refuses the sign-in, and never refused for a wrong guess counted while the code was spent.
/// </summary>
public sealed partial class IdentityHostTests
{
    private const string SignInCodes = "select 1 from identity.levee_sign_in_codes where purpose = 'email:sign-in' for update";

    private static Task FailedOnceAsync(Database db, string id) =>
        OwnerAsync(db, $"update identity.\"AspNetUsers\" set \"AccessFailedCount\" = 1 where \"Id\" = '{id}'");

    [Fact]
    public async Task A_right_code_the_account_cant_sign_in_past_ends_no_count()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes, identity: o => o.Identity = i => i.SignIn.RequireConfirmedPhoneNumber = true);
        var address = Address();
        var id = await PersonAsync(db, address);
        await FailedOnceAsync(db, id);
        using var http = Client(app);

        using var sent = await SendCodeAsync(http, address);
        using var refused = await VerifyAsync(http, address);

        Assert.False(WritesIdentitysCookie(refused));
        Assert.Contains("can't sign in yet", await TextAsync(refused), StringComparison.Ordinal);
        Assert.Equal(1, await FailedCountAsync(app, id));
    }

    [Fact]
    public async Task A_right_code_signs_in_and_ends_the_count_whatever_wrong_guess_was_counted_as_it_was_spent()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        var address = Address();
        var id = await PersonAsync(db, address);
        using var http = Client(app);
        using var sent = await SendCodeAsync(http, address);
        var code = Outbox.Last(address);

        // Another browser's wrong guess, counted as this code is spent: the account's concurrency stamp moves under the page.
        using var verified = await MeanwhileAsync(db, SignInCodes, () => VerifyAsync(http, address, code), () => OwnerAsync(db, $"""
            update identity."AspNetUsers" set "AccessFailedCount" = "AccessFailedCount" + 1, "ConcurrencyStamp" = gen_random_uuid()::text where "Id" = '{id}'
            """));

        Assert.Equal(HttpStatusCode.Redirect, verified.StatusCode);
        Assert.True(WritesIdentitysCookie(verified));
        Assert.Equal(0, await FailedCountAsync(app, id));
    }

    /// <summary>
    /// The confirmation Identity's options require, of the address the code wasn't sent to, withdrawn as the page spends the
    /// code, the account's security stamp as it was: the phone <c>RequireConfirmedPhoneNumber</c> asks, or the email Identity's
    /// own account confirmation (<c>RequireConfirmedAccount</c>) is.
    /// </summary>
    [Theory]
    [InlineData("email")]
    [InlineData("sms")]
    public async Task A_right_code_for_an_account_that_lost_a_required_confirmation_as_it_was_spent_signs_no_one_in_and_ends_no_count(string via)
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Seeded, identity: o => o.Identity = i =>
        {
            i.SignIn.RequireConfirmedPhoneNumber = via == "email";
            i.SignIn.RequireConfirmedAccount = via == "sms";
        });
        var (email, phone) = (Address(), Levee.Identity.Addresses.Classify(Phone())!.Value.Address);
        var id = await PersonAsync(db, email);
        await OwnerAsync(db, $"update identity.\"AspNetUsers\" set \"PhoneNumber\" = '{phone}', \"PhoneNumberConfirmed\" = true where \"Id\" = '{id}'");
        await FailedOnceAsync(db, id);
        var (address, withdrawn) = via == "email" ? (email, "PhoneNumberConfirmed") : (phone, "EmailConfirmed");
        using var http = Client(app);
        using var sent = await PostAsync(http, "Identity/Account/Code", "Send", ("Via", via), ("Address", address), ("ReturnUrl", "/"));
        var code = Outbox.Last(address);

        using var refused = await MeanwhileAsync(db, $"select 1 from identity.levee_sign_in_codes where purpose = '{via}:sign-in' for update",
            () => VerifyAsync(http, address, code), () => OwnerAsync(db, $"update identity.\"AspNetUsers\" set \"{withdrawn}\" = false where \"Id\" = '{id}'"));

        Assert.False(WritesIdentitysCookie(refused));
        Assert.Equal(1, await FailedCountAsync(app, id));
    }

    [Fact]
    public async Task A_right_code_for_an_account_with_no_security_stamp_signs_no_one_in_and_ends_no_count()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        var address = Address();
        var id = await PersonAsync(db, address);
        await OwnerAsync(db, $"update identity.\"AspNetUsers\" set \"SecurityStamp\" = null, \"AccessFailedCount\" = 1 where \"Id\" = '{id}'");
        using var http = Client(app);

        using var sent = await SendCodeAsync(http, address);
        using var refused = await VerifyAsync(http, address);

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains("didn't sign you in", await TextAsync(refused), StringComparison.Ordinal);
        Assert.False(WritesIdentitysCookie(refused));
        Assert.Equal(1, await FailedCountAsync(app, id));
    }

    /// <summary>An app's own account confirmation, derived from Identity's, taking a confirmed phone: judged as the app says.</summary>
    private sealed class PhoneConfirms : Microsoft.AspNetCore.Identity.DefaultUserConfirmation<Microsoft.AspNetCore.Identity.IdentityUser>
    {
        public override async Task<bool> IsConfirmedAsync(Microsoft.AspNetCore.Identity.UserManager<Microsoft.AspNetCore.Identity.IdentityUser> manager,
            Microsoft.AspNetCore.Identity.IdentityUser user) => await manager.IsPhoneNumberConfirmedAsync(user);
    }

    [Fact]
    public async Task A_right_text_code_signs_in_an_account_an_apps_own_confirmation_takes_without_a_confirmed_email()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Seeded, identity: o => o.Identity = i => i.SignIn.RequireConfirmedAccount = true,
            services: s => s.AddScoped<Microsoft.AspNetCore.Identity.IUserConfirmation<Microsoft.AspNetCore.Identity.IdentityUser>, PhoneConfirms>());
        var phone = Levee.Identity.Addresses.Classify(Phone())!.Value.Address;
        var id = await PersonAsync(db, Address());
        await OwnerAsync(db, $"update identity.\"AspNetUsers\" set \"EmailConfirmed\" = false, \"PhoneNumber\" = '{phone}', \"PhoneNumberConfirmed\" = true where \"Id\" = '{id}'");
        await FailedOnceAsync(db, id);
        using var http = Client(app);

        using var sent = await PostAsync(http, "Identity/Account/Code", "Send", ("Via", "sms"), ("Address", phone), ("ReturnUrl", "/"));
        using var verified = await VerifyAsync(http, phone);

        Assert.True(WritesIdentitysCookie(verified));
        Assert.Equal(0, await FailedCountAsync(app, id));
    }

    [Fact]
    public async Task A_first_party_grant_the_apps_decision_refuses_ends_no_count_and_one_it_admits_does()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => { Codes(m); Decided(m); });
        using var api = Client(app);
        var address = Address();
        await CodeSignInAsync(Client(app), address);
        var id = (await FirstPartyHolderAsync(app, address))!.Id;
        await FailedOnceAsync(db, id);

        Staffing.RefusedClients["first"] = true;
        (HttpStatusCode, string) refused;
        int afterRefused;
        try
        {
            var (session, verification) = await FirstVerifiedAsync(api, address);
            var (status, refusal) = await FirstGrantAsync(api, verification, session);
            refused = (status, Error(refusal));
            afterRefused = await FailedCountAsync(app, id);
        }
        finally
        {
            Staffing.RefusedClients.TryRemove("first", out _);
        }
        var (admittedSession, admittedVerification) = await FirstVerifiedAsync(api, address);
        var (admitted, _) = await FirstGrantAsync(api, admittedVerification, admittedSession);

        Assert.Equal((HttpStatusCode.BadRequest, "access_denied"), refused);
        Assert.Equal(1, afterRefused);
        Assert.Equal(HttpStatusCode.OK, admitted);
        Assert.Equal(0, await FailedCountAsync(app, id));
    }
}
