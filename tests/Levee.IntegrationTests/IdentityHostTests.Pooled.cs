namespace Levee.IntegrationTests;

/// <summary>
/// The identity login behind a pooler in transaction mode: sign-in's sweep and a consent's turn hold a session lock across
/// what they run on one connection, so the login is refused there and reaches Postgres itself.
/// </summary>
public sealed partial class IdentityHostTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_identity_login_declared_a_transaction_pool_is_refused_at_start(bool thirdParty)
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ThirdPartyHostAsync(db, thirdParty: thirdParty, settings: new Dictionary<string, string?> { ["Postgres:Logins:identity:PoolMode"] = "Transaction" }));

        Assert.Contains("Sign-in's data source is the identity login's, which Postgres:Logins:identity:PoolMode declares a pooler in transaction mode", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: reach Postgres itself for the identity login", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_identity_login_in_session_mode_starts()
    {
        var db = await DatabaseAsync();

        await using var app = await ThirdPartyHostAsync(db, settings: new Dictionary<string, string?> { ["Postgres:Logins:identity:PoolMode"] = "Session" });
    }
}
