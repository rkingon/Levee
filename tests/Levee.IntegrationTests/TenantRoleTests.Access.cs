using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>What a caller may do here (<see cref="OperationContext.Access"/>), and a listing at a place hiding what it can't.</summary>
public sealed partial class TenantRoleTests
{
    private static async Task<HashSet<string>> NamesAsync(Dispatcher dispatcher, Principal caller, ListingPlace? place = null)
    {
        var listed = await dispatcher.ListedAsync(caller, dispatcher.Catalog.All, Ct, place);
        Assert.True(listed.IsSuccess, listed.Error?.Message);
        return [.. listed.Value.Select(o => o.Name)];
    }

    [Fact]
    public async Task A_member_is_told_what_their_roles_here_grant_and_a_listing_at_the_place_hides_the_rest()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (sol, dan) = (new Person("sol"), new Person("dan"));
        var role = (await dispatcher.SendAsync(new DefineRole(Solo, "Dispatcher", ["leads.assign", "leads.read"]), sol, Ct)).Value;
        await dispatcher.SendAsync(new GrantRoles(Solo, "dan", ["reader", role.ToString()]), sol, Ct);

        var access = await dispatcher.SendAsync(new MyAccess(Solo), dan, Ct);
        var here = await NamesAsync(dispatcher, dan, ListingPlace.InScope(Solo));
        var nowhere = await NamesAsync(dispatcher, dan);
        await dispatcher.SendAsync(new EditRole(Solo, role, "Dispatcher", ["leads.read"]), sol, Ct);
        var edited = await dispatcher.SendAsync(new MyAccess(Solo), dan, Ct);
        var relisted = await NamesAsync(dispatcher, dan, ListingPlace.InScope(Solo));
        var elsewhere = await dispatcher.ListedAsync(dan, dispatcher.Catalog.All, Ct, ListingPlace.InScope(Rocket));

        Assert.Equal(["leads.assign", "leads.read", "member.read"], access.Value);
        Assert.Superset(new HashSet<string> { "tenant_roles.leads", "tenant_roles.assign", "tenant_roles.members", "tenant_roles.my_access" }, here);
        Assert.Empty(here.Intersect(["tenant_roles.export", "tenant_roles.define", "tenant_roles.grant", "tenant_roles.invite"]));
        // No membership here decides a joining write, an organization's level's or the platform's: left to the policy.
        Assert.Superset(new HashSet<string> { "tenant_roles.accept", "tenant_roles.org_list", "tenant_roles.platform_list" }, here);
        // Naming no place, a person is listed what the policy lists, as before.
        Assert.Superset(new HashSet<string> { "tenant_roles.export", "tenant_roles.define", "tenant_roles.assign" }, nowhere);
        Assert.Equal(["leads.read", "member.read"], edited.Value);
        Assert.DoesNotContain("tenant_roles.assign", relisted);
        Assert.Equal(LeveeErrors.NotAMember, elsewhere.Error?.Code);
    }

    [Fact]
    public async Task A_delegate_is_told_and_listed_what_its_member_holds_here_and_consented_to_alone()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var sol = new Person("sol");
        var role = (await dispatcher.SendAsync(new DefineRole(Solo, "Dispatcher", ["leads.assign", "leads.read"]), sol, Ct)).Value;
        await dispatcher.SendAsync(new GrantRoles(Solo, "dan", ["reader", role.ToString()]), sol, Ct);
        var connector = new MappedConnector("dan", Solo, "client", new HashSet<string>(["member.read", "leads.read", "leads.export"]));
        var reader = new MappedConnector("mia", Solo, "client", new HashSet<string>(["member.read", "leads.read", "leads.export"]));

        var access = await dispatcher.SendAsync(new MyAccess(Solo), connector, Ct);
        var own = await NamesAsync(dispatcher, connector);
        var named = await NamesAsync(dispatcher, connector, ListingPlace.InScope(Solo));
        var theirs = await NamesAsync(dispatcher, reader);
        var otherMode = await dispatcher.ListedAsync(connector, dispatcher.Catalog.All, Ct, ListingPlace.InScope($"{Solo}:live"));

        // Its member's roles here, held to what the member consented to: neither alone.
        Assert.Equal(["leads.read", "member.read"], access.Value);
        Assert.Superset(new HashSet<string> { "tenant_roles.leads", "tenant_roles.members", "tenant_roles.my_access" }, own);
        Assert.Empty(own.Intersect(["tenant_roles.assign", "tenant_roles.export"]));
        Assert.Equal(own, named);
        // Another member's delegate with the same consent is listed by that member's roles: mia manages, and reads leads.
        Assert.Contains("tenant_roles.leads", theirs);
        Assert.DoesNotContain("tenant_roles.export", theirs);
        Assert.Equal(LeveeErrors.ScopeViolation, otherMode.Error?.Code);
    }

    [Fact]
    public async Task An_organizations_role_is_told_at_its_level_and_every_partition_under_it_and_lists_by_that_level()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (ada, eve) = (new Person("ada"), new Person("eve"));
        var regional = (await dispatcher.SendAsync(new DefineOrgRole(Acme, "Regional", ["leads.read", "member.read"]), ada, Ct)).Value;
        await dispatcher.SendAsync(new GrantOrgRoles(Acme, "eve", [regional.ToString()]), ada, Ct);

        var atDealer = await dispatcher.SendAsync(new MyAccess(Rocket), eve, Ct);
        var atOrganization = await dispatcher.SendAsync(new MyOrgAccess(Acme), eve, Ct);
        var dealer = await NamesAsync(dispatcher, eve, ListingPlace.InScope(Rocket));
        var organization = await NamesAsync(dispatcher, eve, ListingPlace.AtParent(Acme));
        var held = await NamesAsync(dispatcher, new HeldMember("hal", Acme), ListingPlace.AtParent(Acme));
        var heldElsewhere = await dispatcher.ListedAsync(new HeldMember("hal", Acme), dispatcher.Catalog.All, Ct, ListingPlace.AtParent("globex"));
        var heldToNone = await dispatcher.ListedAsync(new HeldMember("ada", null!), dispatcher.Catalog.All, Ct, ListingPlace.AtParent(Acme));
        var heldAtADealer = await dispatcher.ListedAsync(new HeldMember("hal", Acme), dispatcher.Catalog.All, Ct, ListingPlace.InScope(Rocket));

        Assert.Equal(["leads.read", "member.read"], atDealer.Value);
        Assert.Equal(["leads.read", "member.read"], atOrganization.Value);
        Assert.Contains("tenant_roles.leads", dealer);
        Assert.Empty(dealer.Intersect(["tenant_roles.assign", "tenant_roles.export", "tenant_roles.define"]));
        Assert.Superset(new HashSet<string> { "tenant_roles.org_list", "tenant_roles.my_org_access" }, organization);
        Assert.Empty(organization.Intersect(["tenant_roles.org_define", "tenant_roles.org_grant"]));
        // A partition's operation runs at no organization's level, so it's left to the policy there.
        Assert.Contains("tenant_roles.assign", organization);
        // Held to acme by its credential, it reads there by that hold, a member or not, and is listed nowhere else.
        Assert.Contains("tenant_roles.org_define", held);
        Assert.Equal([LeveeErrors.ScopeViolation, LeveeErrors.ScopeViolation, LeveeErrors.ScopeViolation],
            new[] { heldElsewhere.Error, heldToNone.Error, heldAtADealer.Error }.Select(e => e?.Code));
    }

    [Fact]
    public async Task A_word_taken_off_what_a_tenant_may_hand_out_is_gone_from_what_a_member_is_told()
    {
        var db = await DatabaseAsync();
        Guid role;
        using (var host = Build(db))
        {
            var dispatcher = host.Services.GetRequiredService<Dispatcher>();
            var sol = new Person("sol");
            role = (await dispatcher.SendAsync(new DefineRole(Solo, "Dispatcher", ["leads.assign", "leads.read"]), sol, Ct)).Value;
            await dispatcher.SendAsync(new GrantRoles(Solo, "dan", ["reader", role.ToString()]), sol, Ct);
        }
        using var narrowed = Build(db, ["leads.read", "leads.export", "member.read"]);
        var narrowedDispatcher = narrowed.Services.GetRequiredService<Dispatcher>();
        var dan = new Person("dan");

        var access = await narrowedDispatcher.SendAsync(new MyAccess(Solo), dan, Ct);
        var listed = await NamesAsync(narrowedDispatcher, dan, ListingPlace.InScope(Solo));

        Assert.Equal(["leads.read", "member.read"], access.Value);
        Assert.DoesNotContain("tenant_roles.assign", listed);
    }

    [Fact]
    public async Task A_key_is_told_its_own_words_and_names_no_place_to_be_listed_at()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var key = new Integration("solo-key", $"{Solo}:live", new HashSet<string>(["member.read", "leads.read"]));

        var access = await dispatcher.SendAsync(new MyAccess($"{Solo}:live"), key, Ct);
        var named = await dispatcher.ListedAsync(key, dispatcher.Catalog.All, Ct, ListingPlace.InScope($"{Solo}:live"));

        Assert.Equal(["leads.read", "member.read"], access.Value);
        Assert.Equal(LeveeErrors.ScopeViolation, named.Error?.Code);
    }
}
