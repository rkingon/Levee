namespace Levee.IntegrationTests;

/// <summary>A tenant's ending beside an account's ending that no sign-in serves: refused whole, whatever its handler catches.</summary>
public sealed partial class PartitionEndingTests
{
    [Fact]
    public async Task An_accounts_ending_no_sign_in_serves_refuses_the_tenants_ending_beside_it_even_caught()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);

        var closed = await DispatcherOf(host).SendAsync(new CloseWithAccount(Acme), new Person("ada"), Ct);

        Assert.Equal(ErrorKind.Internal, closed.Error?.Kind);
        Assert.Equal(0L, await ScalarAsync(db, $"select count(*) from levee_partition_ended where partition = '{Acme}'"));
        Assert.Equal(2L, await ScalarAsync(db, $"select count(*) from levee_membership where partition = '{Acme}'"));
    }
}
