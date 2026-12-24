// fires: LEVEE254
// role: Web
using Examples.Contracts;
using Levee.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Examples.Wrong.Levee254;

internal sealed class AgentDriveForm : LeveePage<ConsentFormState>;

internal static class AgentDriveConsent
{
    public static void Map(IEndpointRouteBuilder app)
    {
        // begin-snippet: levee254-wrong
        // An owner's consent for an agent, finished by the members' callback: anyone its access word admits could finish one an owner began.
        app.MapLeveeConsent<AgentDriveForm>("/{tenant}/agents/{agent:guid}/drive/{connection:guid}",
            (string tenant, Guid agent, Guid connection) => new ConnectAgentDrive(tenant, agent, connection),
            "/connections/agent-drive/callback", callback => new ConsentDrive(callback));
        // end-snippet
    }
}
