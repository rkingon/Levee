using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Routing;

namespace Levee.AspNetCore;

[Brief("Whether a Host is up and ready for traffic (an orchestrator's probes, a load balancer's health check)",
    Shape = "app.MapLeveeHealth().AllowAnonymous() in the Host: GET /health/live answers while the process does, GET /health/ready runs every health check (Levee's, each role the Host connects as, Oxbow's queue, sign-in's store and sweep; and the app's own, AddHealthChecks().AddCheck<T>(...)). Never a hand-mapped MapHealthChecks, nor a check that reads the app's rows.",
    Index = "`app.MapLeveeHealth().AllowAnonymous()` in the Host",
    Doc = "docs/deploying.md#A Host's health")]
public static class LeveeHealthEndpointRouteBuilderExtensions
{
    /// <summary>
    /// <c>GET {prefix}/live</c> runs no check: it answers while the process does, so a database that's down never restarts every
    /// replica. <c>GET {prefix}/ready</c> runs every check ASP.NET's health checks hold: Levee's (each role the Host connects as,
    /// the queue it works, sign-in's store and sweep) and the app's own. Each answers its status alone (<c>Healthy</c>,
    /// <c>Degraded</c>, both 200; <c>Unhealthy</c>, 503), never cached and naming no check: what failed, and why, is logged.
    /// It sets no authorization: an orchestrator's probe carries no credential, so the Host says <c>.AllowAnonymous()</c>.
    /// </summary>
    public static RouteGroupBuilder MapLeveeHealth(this IEndpointRouteBuilder endpoints, string prefix = "/health")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var group = endpoints.MapGroup(prefix);
        group.MapHealthChecks("/live", new HealthCheckOptions { Predicate = _ => false });
        // Its own options, never the app's global ones: a predicate there could leave Levee's checks out, a writer name them.
        group.MapHealthChecks("/ready", new HealthCheckOptions());
        return group;
    }
}
