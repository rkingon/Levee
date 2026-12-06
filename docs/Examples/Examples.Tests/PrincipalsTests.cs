using Examples.Composition;
using Levee;

namespace Examples.Tests;

/// <summary>What the Host's principals declare of who they are, which a drain's filter reads.</summary>
public sealed class PrincipalsTests
{
    [Fact]
    public void An_operator_is_the_platforms_own_staff_and_a_member_a_customer()
    {
        Assert.Equal(SubjectKind.Operator, new Operator("ops-1").Kind);
        Assert.Equal(SubjectKind.User, new Member("ada", "acme").Kind);
    }
}
