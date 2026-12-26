namespace Levee.Tests;

/// <summary>A member's roles as a set: written as names, kept each once, equal by what they hold, shown as declared.</summary>
public sealed class MembershipRoleTests
{
    private static MembershipRoles Declared() => new MembershipRoles()
        .Role("owner", "read", "write", "admin")
        .Role("writer", "read", "write")
        .Role("reader", "read");

    /// <summary>A role of a kind no store keeps: derived outside Levee, through the copy constructor a record can't close.</summary>
    private sealed record Foreign : MembershipRole
    {
        public Foreign()
            : base(new DeclaredRole("foreign"))
        {
        }
    }

    [Fact]
    public void A_declared_role_is_its_name_and_equal_to_another_of_that_name_whatever_spells_it()
    {
        MembershipRole named = "owner";

        Assert.Equal(new DeclaredRole("owner"), named);
        Assert.Equal("owner", named.ToString());
        Assert.NotEqual<MembershipRole>(new DeclaredRole("Owner"), named);
        Assert.Throws<ArgumentException>(() => (MembershipRole)" ");
    }

    [Fact]
    public void A_requested_set_is_copied_each_role_once_and_shown_as_declared_the_top_first()
    {
        var asked = new List<MembershipRole> { "reader", "owner", "reader" };

        var requested = Declared().Requested(asked, "roles");
        asked.Add("writer");

        Assert.Equal(["owner", "reader"], requested.Select(r => r.ToString()));
        Assert.Equal(["owner", "reader"], requested.DeclaredNames);
        Assert.Equal(new HashSet<string> { "read", "write", "admin" }, Declared().Held(new PinnedRoles(requested.DeclaredNames, [], null, [], [])).Access);
    }

    [Fact]
    public void A_requested_set_holds_at_least_one_role_none_null_and_none_of_a_kind_Levee_doesnt_know()
    {
        var roles = Declared();

        Assert.StartsWith("A membership holds at least one role: revoke it to take every role away.",
            Assert.Throws<ArgumentException>(() => roles.Requested([], "roles")).Message, StringComparison.Ordinal);
        Assert.StartsWith("A role set holds no null.", Assert.Throws<ArgumentException>(() => roles.Requested([null!], "roles")).Message, StringComparison.Ordinal);
        Assert.StartsWith("A role set holds a Foreign, a kind of role Levee doesn't know",
            Assert.Throws<ArgumentException>(() => roles.Requested(["owner", new Foreign()], "roles")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_sets_holding_the_same_roles_are_equal_however_they_were_read_and_a_stored_role_no_longer_declared_is_shown_last()
    {
        var roles = Declared();
        var read = roles.Set(["reader", "retired", "owner"]);
        var again = roles.Set(["owner", "retired", "reader"]);

        Assert.Equal(read, again);
        Assert.Equal(read.GetHashCode(), again.GetHashCode());
        Assert.Equal(["owner", "reader", "retired"], read.Select(r => r.ToString()));
        Assert.Equal("retired", roles.Undeclared(read));
        Assert.NotEqual(read, roles.Set(["owner"]));
    }

    [Fact]
    public void What_a_member_holds_is_their_own_and_their_parents_together_kept_apart_and_bound_by_their_names_in_one_order()
    {
        var roles = Declared();
        var held = roles.Held(new PinnedRoles(["reader"], [], ["writer", "reader"], [], []));

        Assert.Equal(["writer", "reader"], held.All.Select(r => r.ToString()));
        Assert.Equal(roles.Held(new PinnedRoles(["reader"], [], ["reader", "writer"], [], [])), held);
        Assert.NotEqual(roles.Held(new PinnedRoles(["reader", "writer"], [], ["reader"], [], [])), held);
        Assert.Equal([["reader"], [], ["reader", "writer"], [], ["read", "write"]], held.Bound);
        Assert.Contains("write", held.Access);
        Assert.DoesNotContain("admin", held.Access);
    }

    [Fact]
    public void A_tenant_role_is_its_id_beside_the_declared_ones_shown_after_them_and_never_the_empty_id()
    {
        var roles = Declared();
        var id = Guid.Parse("0194d0a2-0000-7000-8000-000000000001");

        var requested = roles.Requested([new TenantRole(id), "reader", new TenantRole(id)], "roles");

        Assert.Equal(["reader", id.ToString()], requested.Select(r => r.ToString()));
        Assert.Equal([id], requested.TenantIds);
        Assert.Equal(["reader"], requested.DeclaredNames);
        Assert.Equal(new TenantRole(id), roles.Set([], [id]).Single());
        Assert.NotEqual<MembershipRole>(new DeclaredRole(id.ToString()), new TenantRole(id));
        Assert.Throws<ArgumentException>(() => new TenantRole(Guid.Empty));
    }

    [Fact]
    public void A_tenant_roles_words_grant_while_the_app_lets_a_tenant_hand_them_out_and_another_word_under_the_same_id_is_another_view()
    {
        var roles = Declared().Assignable("leads.assign", "leads.read");
        var id = Guid.Parse("0194d0a2-0000-7000-8000-000000000002");

        var held = roles.Held(new PinnedRoles([], [id], null, [], ["leads.assign", "leads.export"]));
        var edited = roles.Held(new PinnedRoles([], [id], null, [], ["leads.read"]));

        Assert.Equal(new HashSet<string> { "leads.assign" }, held.Access);
        Assert.NotEqual(held, edited);
        Assert.Equal(held, roles.Held(new PinnedRoles([], [id], null, [], ["leads.export", "leads.assign"])));
        Assert.Equal([[], [id.ToString()], [], [], ["leads.assign"]], held.Bound);
    }

    [Fact]
    public void Assignable_names_words_none_blank_and_none_of_Levees_own()
    {
        Assert.Throws<ArgumentException>(() => Declared().Assignable());
        Assert.Throws<ArgumentException>(() => Declared().Assignable("leads.read", " "));
        Assert.StartsWith("'levee.directory.read' is the access of Levee's own administration",
            Assert.Throws<ArgumentException>(() => Declared().Assignable("levee.directory.read")).Message, StringComparison.Ordinal);
        Assert.Equal(new HashSet<string> { "a", "b" }, Declared().Assignable("a").Assignable("b", "a").AssignableAccess);
    }
}
