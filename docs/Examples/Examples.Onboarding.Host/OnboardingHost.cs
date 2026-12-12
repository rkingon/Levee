using Examples.Onboarding.Contracts;
using Levee;
using Levee.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Examples.Onboarding.Host;

public static class OnboardingHost
{
    // begin-snippet: host-part-mapping
    // The module's own routes, each request's caller as the Host makes every request's: a credential it refuses is a 401.
    public static IEndpointRouteBuilder MapOnboarding(this IEndpointRouteBuilder endpoints, Func<HttpContext, Principal?> caller)
    {
        var onboarding = endpoints.MapLeveeApi("/onboarding", caller);
        // Where a tenant's first sign-in lands: its checklist started.
        onboarding.MapPost("/{tenant}/checklists/{id:guid}", (string tenant, Guid id) => new StartChecklist(id, tenant, "Invite the team"));
        onboarding.MapGet("/{tenant}/checklists/{id:guid}", (string tenant, Guid id) => new ChecklistOf(id, tenant));
        return endpoints;
    }
    // end-snippet
}
