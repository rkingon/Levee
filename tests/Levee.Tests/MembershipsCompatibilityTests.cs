namespace Levee.Tests;

/// <summary>An app's own <see cref="IMemberships"/>, written before a release added a call, still compiles, and says what to do when asked it.</summary>
public sealed class MembershipsCompatibilityTests
{
    private sealed class OwnMemberships : IMemberships
    {
        public Task<IReadOnlyList<PartitionMember>> ListAsync(CancellationToken ct) => throw new NotImplementedException();

        public Task GrantAsync(string subject, IReadOnlyCollection<MembershipRole> roles, CancellationToken ct) => throw new NotImplementedException();

        public Task<bool> RevokeAsync(string subject, CancellationToken ct) => throw new NotImplementedException();

        public Task<IReadOnlyList<Membership>> MineAsync(CancellationToken ct) => throw new NotImplementedException();

        public Task FoundParentAsync(string parent, string subject, CancellationToken ct) => throw new NotImplementedException();

        public Task<IReadOnlyList<PartitionMember>> ListAsync(string parent, CancellationToken ct) => throw new NotImplementedException();

        public Task<Result<Unit>> GrantAsync(string parent, string subject, IReadOnlyCollection<MembershipRole> roles, CancellationToken ct) => throw new NotImplementedException();

        public Task<bool> RevokeAsync(string parent, string subject, CancellationToken ct) => throw new NotImplementedException();
    }

    [Fact]
    public async Task An_apps_own_memberships_from_before_the_ending_refuse_it_with_the_fix()
    {
        IMemberships memberships = new OwnMemberships();

        var refused = await Assert.ThrowsAsync<NotSupportedException>(() => memberships.EndParentAsync("acme", TestContext.Current.CancellationToken));

        Assert.Equal(MembershipChecks.Unimplemented.Format(nameof(OwnMemberships), nameof(IMemberships.EndParentAsync)), refused.Message);
    }
}
