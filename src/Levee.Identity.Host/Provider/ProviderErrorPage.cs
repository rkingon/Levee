using System.Diagnostics;
using Levee.Web;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using OpenIddict.Server;
using static OpenIddict.Server.AspNetCore.OpenIddictServerAspNetCoreHandlers;

namespace Levee.Identity;

/// <summary>
/// An error at the authorization or end-session endpoint that can't go back to the client (its client id or its redirect
/// isn't one registered), answered to a browser on a page of the provider's, with the status OpenIddict gave it, rather than
/// OpenIddict's plain text. Each error that can go back still does, before this; the token endpoint's stay JSON.
/// </summary>
internal sealed class ProviderErrorPage<TContext> : IOpenIddictServerHandler<TContext> where TContext : OpenIddictServerEvents.BaseRequestContext
{
    // A view of the area's rather than a routed page: there's nothing to show at an address of its own.
    private const string View = "/Areas/Identity/Pages/Account/ProviderError.cshtml";

    public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor.CreateBuilder<TContext>()
        .UseSingletonHandler<ProviderErrorPage<TContext>>()
        .SetOrder(ProcessLocalErrorResponse<TContext>.Descriptor.Order - 500)
        .SetType(OpenIddictServerHandlerType.Custom)
        .Build();

    public async ValueTask HandleAsync(TContext context)
    {
        if (context.Transaction.GetHttpRequest()?.HttpContext is not { } http || context.Transaction.Response is not { Error: { Length: > 0 } error } response
            || !http.Request.GetTypedHeaders().Accept.Any(a => a.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) && a.Quality is not 0))
        {
            return;
        }
        // Never echoed: the client's state goes back to the client alone.
        response.State = null;
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        var traceId = Activity.Current?.Id ?? http.TraceIdentifier;
        if (http.RequestServices.GetRequiredService<LeveeIdentityOptions>().Pages.Of(nameof(LeveeIdentityPageComponents.ProviderError)) is { } own)
        {
            await LeveePages.RenderAsync(http, own, new ProviderErrorState(error, response.ErrorDescription, traceId), http.Response.StatusCode);
            context.HandleRequest();
            return;
        }
        // In ViewData, not a model of Levee's: an app's own view at the same path reads them as the default does.
        var data = new ViewDataDictionary(http.RequestServices.GetRequiredService<IModelMetadataProvider>(), new ModelStateDictionary())
        {
            ["Error"] = error,
            ["Description"] = response.ErrorDescription,
            ["TraceId"] = traceId,
        };
        var page = new ViewResult { ViewName = View, StatusCode = http.Response.StatusCode, ViewData = data };
        var route = new RouteData();
        route.Values["area"] = SignInPages.Area;
        await http.RequestServices.GetRequiredService<IActionResultExecutor<ViewResult>>().ExecuteAsync(new ActionContext(http, route, new ActionDescriptor()), page);
        context.HandleRequest();
    }
}
