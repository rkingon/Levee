using Levee.Identity;

namespace Levee.IntegrationTests;

/// <summary>A client-credentials token's caller claim and the claim that binds it, from what the client is bound to.</summary>
public sealed class ClientCallerTests
{
    [Fact]
    public void A_scopes_client_names_its_scope_a_parents_its_parent_and_the_platforms_neither()
    {
        Assert.Equal([(LeveeClaims.Caller, "client"), (LeveeClaims.Scope, "acme:live")],
            ClientCaller.Bound(ClientBinding.Of("acme:live", null)).Claims);
        Assert.Equal([(LeveeClaims.Caller, "parent_client"), (LeveeClaims.Parent, "acme")],
            ClientCaller.Bound(ClientBinding.Of(null, "acme")).Claims);
        Assert.Equal([(LeveeClaims.Caller, "platform")], ClientCaller.Platform.Claims);
    }
}
