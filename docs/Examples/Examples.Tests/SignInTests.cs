using System.Net;
using System.Text.Json;
using Examples.Composition;
using Examples.Contracts;
using Levee;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Examples.Tests;

/// <summary>
/// What sign-in sends as the system: a code's email, a guest's work kept for the member it became, an organization's member
/// provisioned at their first sign-in, and who signs into which web.
/// </summary>
[Collection(PipelineFixture.Name)]
public sealed class SignInTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SystemPrincipal SignIn = new("levee.identity");

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    [Fact]
    public async Task A_code_is_emailed_and_its_send_is_refused_to_anyone_else()
    {
        pipeline.Mail.Answers(HttpStatusCode.Accepted);
        var expires = DateTimeOffset.UtcNow.AddMinutes(10);
        var key = $"sign-in:ada@example.test:{expires.ToUnixTimeMilliseconds()}";

        var sent = await Dispatcher.SendAsync(new SendSignInEmail("ada@example.test", "123456", expires, key), SignIn, Ct);
        var byPerson = await Dispatcher.SendAsync(new SendSignInEmail("ada@example.test", "123456", expires, key), new Person($"ada-{Guid.NewGuid():N}"), Ct);

        Assert.True(sent.IsSuccess, sent.Error?.Message);
        // To the address the code was asked for, not the platform's account alone.
        var mail = Assert.Single(pipeline.Mail.Sent, s => s.SendId == key);
        Assert.Equal("ada@example.test", JsonDocument.Parse(mail.Body).RootElement.GetProperty("to").GetString());
        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (byPerson.Error!.Kind, byPerson.Error.Code));
    }

    [Fact]
    public async Task A_tenants_provider_is_read_by_its_schemes_name_as_sign_in_alone()
    {
        var found = await Dispatcher.SendAsync(new ReadSignOnProvider("sso-0193"), SignIn, Ct);
        var none = await Dispatcher.SendAsync(new ReadSignOnProvider("sso-gone"), SignIn, Ct);
        var byPerson = await Dispatcher.SendAsync(new ReadSignOnProvider("sso-0193"), new Person($"ada-{Guid.NewGuid():N}"), Ct);

        Assert.Equal(new SignOnProvider("sso-0193", "Acme", "https://login.acme.example/", "levee-app"), found.Value);
        Assert.True(none.IsSuccess, none.Error?.Message);
        Assert.Null(none.Value);
        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (byPerson.Error!.Kind, byPerson.Error.Code));
    }

    [Fact]
    public async Task An_address_at_a_verified_domain_is_routed_to_its_tenants_provider_as_sign_in_alone()
    {
        var routed = await Dispatcher.SendAsync(new RouteSignInAddress("kim@acme.example"), SignIn, Ct);
        var open = await Dispatcher.SendAsync(new RouteSignInAddress("kim@elsewhere.example"), SignIn, Ct);
        var phone = await Dispatcher.SendAsync(new RouteSignInAddress("+15550100100"), SignIn, Ct);
        var byPerson = await Dispatcher.SendAsync(new RouteSignInAddress("kim@acme.example"), new Person($"ada-{Guid.NewGuid():N}"), Ct);

        Assert.Equal("sso-0193", routed.Value);
        Assert.True(open.IsSuccess, open.Error?.Message);
        Assert.Null(open.Value);
        Assert.Null(phone.Value);
        // Every tenant's domains are the platform's to read: a person, a member of some, is refused before the policy asks.
        Assert.Equal((ErrorKind.Forbidden, "scope.member"), (byPerson.Error!.Kind, byPerson.Error.Code));
    }

    [Fact]
    public async Task A_tenants_provider_vouches_for_its_verified_domain_alone_asked_by_sign_in_alone()
    {
        var verified = await Dispatcher.SendAsync(new SignOnVouches("sso-0193", "ACME.example"), SignIn, Ct);
        var outside = await Dispatcher.SendAsync(new SignOnVouches("sso-0193", "evil.example"), SignIn, Ct);
        var noTenant = await Dispatcher.SendAsync(new SignOnVouches("sso-gone", "acme.example"), SignIn, Ct);
        var byPerson = await Dispatcher.SendAsync(new SignOnVouches("sso-0193", "acme.example"), new Person($"ada-{Guid.NewGuid():N}"), Ct);

        Assert.True(verified.Value);
        Assert.False(outside.Value);
        Assert.False(noTenant.Value);
        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (byPerson.Error!.Kind, byPerson.Error.Code));
    }

    [Fact]
    public async Task A_guests_work_becomes_its_members()
    {
        var guest = new Guest($"guest-{Guid.NewGuid():N}", "");
        var partition = guest.Subject;
        var member = new Person($"ada-{Guid.NewGuid():N}");

        var kept = await Dispatcher.SendAsync(new KeepGuestWork(partition, member.Subject), SignIn, Ct);
        var byGuest = await Dispatcher.SendAsync(new KeepGuestWork(partition, member.Subject), guest with { ScopeKey = partition }, Ct);
        var theirs = await Dispatcher.SendAsync(new MyTenants(), member, Ct);

        Assert.True(kept.IsSuccess, kept.Error?.Message);
        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (byGuest.Error!.Kind, byGuest.Error.Code));
        Assert.Equal([new MyTenant(partition, "owner")], theirs.Value);
    }

    [Fact]
    public async Task A_first_sign_in_by_an_organizations_provider_makes_its_member_only_at_a_domain_it_verified()
    {
        var organization = $"org-{Guid.NewGuid():N}";
        var (person, outsider) = (new Person($"kim-{Guid.NewGuid():N}"), new Person($"eve-{Guid.NewGuid():N}"));
        var founded = await Dispatcher.SendAsync(new KeepGuestWork(organization, $"owner-{Guid.NewGuid():N}"), SignIn, Ct);

        var provisioned = await Dispatcher.SendAsync(new ProvisionSignOnMember(organization, person.Subject, "sso-0193", "acme.example"), SignIn, Ct);
        var outside = await Dispatcher.SendAsync(new ProvisionSignOnMember(organization, outsider.Subject, "sso-0193", "evil.example"), SignIn, Ct);
        var byPerson = await Dispatcher.SendAsync(new ProvisionSignOnMember(organization, person.Subject, "sso-0193", "acme.example"), person, Ct);
        var theirs = await Dispatcher.SendAsync(new MyTenants(), person, Ct);
        var outsiders = await Dispatcher.SendAsync(new MyTenants(), outsider, Ct);

        Assert.True(founded.IsSuccess, founded.Error?.Message);
        Assert.True(provisioned.IsSuccess, provisioned.Error?.Message);
        Outcomes.Failed(outside, ErrorKind.Forbidden, "sign_on.outside_domains");
        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (byPerson.Error!.Kind, byPerson.Error.Code));
        Assert.Equal([new MyTenant(organization, "member")], theirs.Value);
        Assert.Empty(outsiders.Value);
    }

    [Fact]
    public async Task Admin_is_the_operators_alone_and_the_portal_its_members_and_guests()
    {
        var (operator_, member) = ($"ops-{Guid.NewGuid():N}", $"ada-{Guid.NewGuid():N}");
        await using (var owner = new NpgsqlConnection(pipeline.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var seed = new NpgsqlCommand($"""
                begin;
                select set_config('levee.platform', 'on', true);
                insert into operators ("Id", "Subject", "AddedAt") values (gen_random_uuid(), '{operator_}', now());
                commit;
                """, owner);
            await seed.ExecuteNonQueryAsync(Ct);
        }

        var answers = new List<SignInAs>();
        foreach (var (subject, client, guest, thirdParty) in new[]
        {
            (operator_, "admin", false, false), (member, "admin", false, false), (member, "portal", false, false), (operator_, "portal", false, false),
            (member, "portal", true, false), (member, "admin", true, false), (member, "https://connector.example/client", false, true),
        })
        {
            answers.Add((await Dispatcher.SendAsync(new DecideSignIn(subject, client, guest, thirdParty), SignIn, Ct)).Value);
        }
        var byPerson = await Dispatcher.SendAsync(new DecideSignIn(member, "admin", false, false), new Person(member), Ct);

        Assert.Equal([SignInAs.Staff, SignInAs.Refused, SignInAs.Person, SignInAs.Refused, SignInAs.Guest, SignInAs.Refused, SignInAs.Person], answers);
        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (byPerson.Error!.Kind, byPerson.Error.Code));
    }

    [Fact]
    public async Task A_sign_out_is_told_by_sign_in_alone()
    {
        var subject = $"ada-{Guid.NewGuid():N}";

        var told = await Dispatcher.SendAsync(new SignedOut(subject, "session"), SignIn, Ct);
        var byPerson = await Dispatcher.SendAsync(new SignedOut(subject, "session"), new Person(subject), Ct);

        Assert.True(told.IsSuccess, told.Error?.Message);
        Outcomes.Failed(byPerson, ErrorKind.Forbidden, "access.denied");
    }

    [Fact]
    public async Task Staff_are_granted_by_the_platforms_staff_alone()
    {
        var staff = new Staff($"ops-{Guid.NewGuid():N}", "session");
        await using (var owner = new NpgsqlConnection(pipeline.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var seed = new NpgsqlCommand($"""
                begin;
                select set_config('levee.platform', 'on', true);
                insert into operators ("Id", "Subject", "AddedAt") values (gen_random_uuid(), '{staff.Subject}', now());
                commit;
                """, owner);
            await seed.ExecuteNonQueryAsync(Ct);
        }

        var byAddress = await Dispatcher.SendAsync(new GrantStaff($"kim-{Guid.NewGuid():N}@corp.example"), staff, Ct);
        var byDomain = await Dispatcher.SendAsync(new GrantStaffDomain($"{Guid.NewGuid():N}.corp.example"), staff, Ct);
        var notADomain = await Dispatcher.SendAsync(new GrantStaffDomain("corp"), staff, Ct);
        var byPerson = await Dispatcher.SendAsync(new GrantStaff("lee@corp.example"), new Person($"ada-{Guid.NewGuid():N}"), Ct);

        Assert.True(byAddress.IsSuccess, byAddress.Error?.Message);
        Assert.NotEqual(byAddress.Value.Grant, byDomain.Value.Grant);
        Outcomes.Failed(notADomain, ErrorKind.Validation, LeveeErrors.InvalidInput);
        // A member reaches no platform operation, refused before the policy is asked.
        Outcomes.Failed(byPerson, ErrorKind.Forbidden, LeveeErrors.NotAMember);
    }
}
