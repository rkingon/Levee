// fires: LEVEE043
// role: Adapter
using Microsoft.AspNetCore.Identity;

namespace Examples.Wrong.Levee043;

// begin-snippet: levee043-wrong
// An invite that makes the user and tags their tenant: a second answer to who belongs where, beside the scope's.
internal sealed class IdentityTeamInvites(UserManager<IdentityUser> users)
{
    public async Task InviteAsync(string email, string tenant, CancellationToken ct)
    {
        var user = new IdentityUser { UserName = email, Email = email };
        await users.CreateAsync(user);
        await users.AddClaimAsync(user, new System.Security.Claims.Claim("tenant", tenant));
    }
}
// end-snippet
