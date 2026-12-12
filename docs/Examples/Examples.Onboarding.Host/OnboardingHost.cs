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
    // The module's own pages and callbacks, each request's caller as the Host makes every request's.
    public static IEndpointRouteBuilder MapOnboarding(this IEndpointRouteBuilder endpoints, Func<HttpContext, Principal?> caller)
    {
        // Where a tenant's first sign-in lands: its checklist started, then shown.
        endpoints.MapPost("/onboarding/{tenant}/checklists/{id:guid}", async (string tenant, Guid id, HttpContext http, Dispatcher dispatcher) =>
        {
            if (caller(http) is not { } principal)
            {
                return Results.Unauthorized();
            }
            var started = await dispatcher.SendAsync(new StartChecklist(id, tenant, "Invite the team"), principal, http.RequestAborted);
            return started.IsSuccess ? Results.Redirect($"/onboarding/{tenant}/checklists/{id}") : LeveeProblems.Result(started.Error, http);
        });
        endpoints.MapGet("/onboarding/{tenant}/checklists/{id:guid}", async (string tenant, Guid id, HttpContext http, Dispatcher dispatcher) =>
        {
            if (caller(http) is not { } principal)
            {
                return Results.Unauthorized();
            }
            var checklist = await dispatcher.SendAsync(new ChecklistOf(id, tenant), principal, http.RequestAborted);
            return checklist.IsSuccess ? Results.Ok(checklist.Value) : LeveeProblems.Result(checklist.Error, http);
        });
        return endpoints;
    }
    // end-snippet
}
