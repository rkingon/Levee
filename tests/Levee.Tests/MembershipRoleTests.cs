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
        Assert.Equal(new HashSet<string> { "read", "write", "admin" }, Declared().GrantsOf(requested));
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
        var held = new HeldRoles(roles.Set(["reader"]), roles.Set(["writer", "reader"]));

        Assert.Equal(["writer", "reader"], held.All.Select(r => r.ToString()));
        Assert.Equal(new HeldRoles(roles.Set(["reader"]), roles.Set(["reader", "writer"])), held);
        Assert.NotEqual(new HeldRoles(roles.Set(["reader", "writer"]), roles.Set(["reader"])), held);
        Assert.Equal([["reader"], ["reader", "writer"]], held.Bound);
        Assert.True(roles.Grants(held.All, "write"));
        Assert.False(roles.Grants(held.All, "admin"));
    }
}
