using Examples.Composition;
using Levee;
using Levee.Testing;

namespace Examples.Tests;

/// <summary>What the guide's policy lists to each caller: what some scope grants them, and nothing else.</summary>
public sealed class AccessPolicyTests
{
    private static readonly IAccessPolicy Policy = new AccessPolicy();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static OperationDescriptor Operation(string access) =>
        AccessRequests.For(access, new AnonymousPrincipal(), new WorkScope(null, ReadOnly: true)).Operation;

    [Theory]
    [InlineData("member", true)]
    [InlineData("platform-admin", false)]
    [InlineData("anyone", true)]
    public async Task A_member_is_shown_what_their_tenant_grants_them(string access, bool listed) =>
        Assert.Equal(listed, await Policy.ListsAsync(new Member("ada", "acme"), Operation(access), Ct));

    [Theory]
    [InlineData("member", false)]
    [InlineData("platform-admin", true)]
    public async Task An_operator_is_shown_the_platforms_operations(string access, bool listed) =>
        Assert.Equal(listed, await Policy.ListsAsync(new Operator("ops-1"), Operation(access), Ct));

    [Fact]
    public async Task An_anonymous_caller_is_shown_only_what_anyone_may_call()
    {
        Assert.True(await Policy.ListsAsync(new AnonymousPrincipal(), Operation("anyone"), Ct));
        Assert.False(await Policy.ListsAsync(new AnonymousPrincipal(), Operation("member"), Ct));
    }
}
