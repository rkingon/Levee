using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;

[assembly: Levee.LeveeModuleHost("inbound")]

namespace Levee.AspNetCore;

[Brief("A vendor's webhook (a signed callback: an inbound text, a payment's event)",
    Shape = "app.MapLeveeWebhook<TSource>(\"/webhooks/<vendor>/{connection}\") in the Host: the body read once under its cap, verified with the connection's material, kept with its processing, then 2xx. Never 4xx for the payload's shape.",
    Index = "`MapLeveeWebhook<TSource>(\"/webhooks/<vendor>/{connection}\")` in the Host",
    Doc = "docs/inbound.md#You write")]
[Brief("One vendor source over connections kept in several tables (an organization's lines, a tenant's accounts)",
    Shape = "Each root named where the app composes, o.ConnectFrom<TRoot, TKey>(\"<your-root>\", ...) or o.PollFrom<TRoot>(\"<your-root>\", where); app.MapLeveeWebhook<TSource>(pattern, \"<your-root>\") per root; InboundDelivery.Root says which. Never a source per table.",
    Index = "`o.ConnectFrom<TRoot, TKey>(\"<root>\", ...)` per root, `MapLeveeWebhook<TSource>(pattern, \"<root>\")`",
    Doc = "docs/inbound.md#Several roots")]
public static class LeveeWebhookEndpointRouteBuilderExtensions
{
    /// <summary>
    /// A vendor's deliveries to <paramref name="pattern"/>, which names the connection (<c>{connection}</c>): each kept, its
    /// processing queued, before the vendor is answered, so what's answered 2xx is never lost. Its source is registered where
    /// the app composes (<c>AddLeveeInbound&lt;TSource, TRecord&gt;</c>).
    /// </summary>
    public static IEndpointConventionBuilder MapLeveeWebhook<TSource>(this IEndpointRouteBuilder endpoints, string pattern)
        where TSource : class =>
        Map<TSource>(endpoints, pattern, null);

    /// <summary>
    /// A vendor's deliveries for the connections of one of its source's several roots, the one named <paramref name="root"/>
    /// where the app composes (<c>o.ConnectFrom&lt;TRoot, TKey&gt;(root, ...)</c>): its <c>{connection}</c> is a row of that root
    /// alone, so a Guid another root's table holds too is never read from it. An existing route kept for the root it served is
    /// mapped again here, as it was, with that root's name.
    /// </summary>
    public static IEndpointConventionBuilder MapLeveeWebhook<TSource>(this IEndpointRouteBuilder endpoints, string pattern, string root)
        where TSource : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        return Map<TSource>(endpoints, pattern, root);
    }

    private static RouteHandlerBuilder Map<TSource>(IEndpointRouteBuilder endpoints, string pattern, string? root)
        where TSource : class
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        if (!pattern.Contains("{connection}", StringComparison.Ordinal))
        {
            throw new ArgumentException(WebhookChecks.NoConnection.Format(pattern, typeof(TSource).Name), nameof(pattern));
        }
        var acceptor = endpoints.ServiceProvider.GetService<IWebhookAcceptor>()
            ?? throw new InvalidOperationException(WebhookChecks.WebhookUncomposed.Format(typeof(TSource).Name));
        var source = acceptor.Find(typeof(TSource));
        if (!source.Webhook)
        {
            throw new InvalidOperationException(WebhookChecks.NotAWebhook.Format(typeof(TSource).Name));
        }
        var keyed = source.Options.Roots.Where(r => !r.Keyless).ToList();
        if ((keyed.Count > 0 || root is not null) && source.WebhookRoot(root) is null)
        {
            throw new InvalidOperationException(root is null
                ? WebhookChecks.RootUnnamed.Format(pattern, typeof(TSource).Name, string.Join(", ", keyed.Select(r => r.Name)))
                : WebhookChecks.RootUnknown.Format(pattern, typeof(TSource).Name, root, string.Join(", ", keyed.Select(r => r.Name))));
        }
        // Judged once every endpoint is mapped under its groups: a route the operations' POST ties with is ambiguous only then.
        endpoints.ServiceProvider.GetService<WebhookRoutesAtStart>()?.Add(endpoints.ServiceProvider,
            () => WebhookRoutes.Problem(endpoints.ServiceProvider.GetRequiredService<EndpointDataSource>()));
        DevWebhookReplay.Attach(endpoints);
        return endpoints.MapPost(pattern, async (string connection, HttpContext http) =>
        {
            ReadOnlyMemory<byte> body;
            try
            {
                body = await http.Request.LeveeRawBodyAsync(source.Options.MaxBytes, http.RequestAborted);
            }
            catch (BadHttpRequestException e)
            {
                return Results.StatusCode(e.StatusCode);
            }
            var envelope = new InboundEnvelope(body, http.Request.Method, new Uri(http.Request.GetEncodedUrl()),
                name => http.Request.Headers.TryGetValue(name, out var values) ? values.ToString() : null);
            // Set only by the dev replay's check, never by anything a request carries.
            if (http.Items.TryGetValue(typeof(DevReplayed), out var marked) && marked is DevReplayed replayed)
            {
                http.Response.Headers[DevReplay.WebhookAnswer] = typeof(TSource).Name;
                var scheme = "fixture";
                if (!replayed.Fixture)
                {
                    var signed = await acceptor.DevSignAsync(source, connection, envelope, root, http.RequestAborted);
                    if (signed is not { Envelope: { } envelopeSigned, Scheme: { } signedBy })
                    {
                        return Results.Json(new { message = signed.Refusal }, statusCode: StatusCodes.Status422UnprocessableEntity);
                    }
                    envelope = envelopeSigned;
                    scheme = signedBy;
                }
                http.Response.Headers[DevReplay.SignedAnswer] = scheme;
            }
            // Nothing of why: a vendor's retry is told only whether to retry.
            return await acceptor.AcceptAsync(source, connection, envelope, http.RequestAborted, root) switch
            {
                InboundAnswer.Accepted or InboundAnswer.Duplicate => Results.Ok(),
                InboundAnswer.Unknown or InboundAnswer.Unverified => Results.StatusCode(StatusCodes.Status401Unauthorized),
                _ => Results.StatusCode(StatusCodes.Status503ServiceUnavailable),
            };
        }).ExcludeFromDescription().WithMetadata(new WebhookRoute(typeof(TSource), root));
    }
}

/// <summary>
/// A webhook's route against the operations' <c>POST {name}</c>, as routing would choose between them: tied, a delivery's POST
/// matches both and its request is refused as ambiguous.
/// </summary>
internal static class WebhookRoutes
{
    public static string? Problem(EndpointDataSource data)
    {
        var routes = data.Endpoints.OfType<RouteEndpoint>().Where(Matched).ToList();
        var operations = routes.Where(e => e.Metadata.GetMetadata<OperationsSend>() is not null).ToList();
        foreach (var webhook in routes)
        {
            if (webhook.Metadata.GetMetadata<WebhookRoute>() is { } route && operations.FirstOrDefault(o => Tie(webhook, o)) is { } met)
            {
                return WebhookChecks.OperationsTie.Format(Pattern(webhook), route.Source.Name, Pattern(met));
            }
        }
        return null;
    }

    // A POST is what both take; an endpoint routing never matches ties with none.
    private static bool Matched(RouteEndpoint e) =>
        e.Metadata.GetMetadata<ISuppressMatchingMetadata>()?.SuppressMatching != true
        && (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is not { Count: > 0 } methods || methods.Contains(HttpMethods.Post, StringComparer.OrdinalIgnoreCase));

    // Routing's own order: its order, then its hosts (one restricted is chosen before one that isn't), then each segment's
    // precedence; tied where every one of them is, and some request matches both.
    private static bool Tie(RouteEndpoint a, RouteEndpoint b) =>
        a.Order == b.Order
        && Hosts(a, b)
        && a.RoutePattern.PathSegments.Count == b.RoutePattern.PathSegments.Count
        && a.RoutePattern.PathSegments.Zip(b.RoutePattern.PathSegments).All(s => Same(s.First, s.Second));

    // Both answer any host, or a host both name (a wildcard compared as written).
    private static bool Hosts(Endpoint a, Endpoint b) =>
        (a.Metadata.GetMetadata<IHostMetadata>()?.Hosts ?? [], b.Metadata.GetMetadata<IHostMetadata>()?.Hosts ?? []) switch
        {
            ({ Count: 0 }, { Count: 0 }) => true,
            ({ Count: > 0 } x, { Count: > 0 } y) => x.Intersect(y, StringComparer.OrdinalIgnoreCase).Any(),
            _ => false,
        };

    private static bool Same(RoutePatternPathSegment a, RoutePatternPathSegment b) =>
        a.Parts.Count == b.Parts.Count && a.Parts.Zip(b.Parts).All(p => p switch
        {
            (RoutePatternLiteralPart x, RoutePatternLiteralPart y) => string.Equals(x.Content, y.Content, StringComparison.OrdinalIgnoreCase),
            (RoutePatternSeparatorPart x, RoutePatternSeparatorPart y) => x.Content == y.Content,
            (RoutePatternParameterPart x, RoutePatternParameterPart y) => x.IsOptional == y.IsOptional && x.IsCatchAll == y.IsCatchAll && Overlap(x, y),
            _ => false,
        });

    // Precedence counts a parameter as constrained or not, never by which constraint: two constrained ones tie unless their
    // values can't meet, as a number, a Guid and a bool can't.
    private static bool Overlap(RoutePatternParameterPart a, RoutePatternParameterPart b) =>
        (a.ParameterPolicies.Count, b.ParameterPolicies.Count) switch
        {
            (0, 0) => true,
            (0, _) or (_, 0) => false,
            _ => Kind(a) is not { } x || Kind(b) is not { } y || x == y,
        };

    private static string? Kind(RoutePatternParameterPart part) => part.ParameterPolicies is [{ Content: { } only }]
        ? only switch
        {
            "int" or "long" => "number",
            "guid" => "guid",
            "bool" => "bool",
            _ => null,
        }
        : null;

    private static string Pattern(RouteEndpoint e) => e.RoutePattern.RawText ?? e.DisplayName ?? "";
}

internal static class WebhookChecks
{
    public static readonly RunTimeCheck NoConnection = new("Inbound",
        "The webhook {0} for {1} names no {{connection}}: a delivery is verified and kept as the connection its route names. "
        + "Fix: name it in the route, /webhooks/<vendor>/{{connection}}.");

    public static readonly RunTimeCheck RootUnnamed = new("Inbound",
        "The webhook {0} for {1} names no root, and its source takes webhooks for several ({2}): a connection's Guid may be a row of more than one. "
        + "Fix: map one route per root, app.MapLeveeWebhook<{1}>(\"/webhooks/<vendor>/<your-root>/{{connection}}\", \"<your-root>\"), keeping an existing route as it was for the root it served.");

    public static readonly RunTimeCheck RootUnknown = new("Inbound",
        "The webhook {0} for {1} names the root {2}, which isn't one its source takes webhooks for ({3}). "
        + "Fix: name a root the source connects from with a key, o.ConnectFrom<<YourRoot>, <YourWebhookKey>>(\"{2}\", [r => r.<YourKeySlot>], k => k.<YourSecret>), or map the route to one of {3}.");

    public static readonly StartupCheck OperationsTie = new("Inbound",
        "The webhook {0} for {1} ties with the operations' {2}: a POST matches both alike (the same segments, order and hosts), so routing "
        + "would refuse a delivery as ambiguous. Fix: map the webhook apart from the operations, "
        + "app.MapLeveeWebhook<{1}>(\"/webhooks/<vendor>/{{connection}}\"), or move the operations, "
        + "builder.Services.AddLeveeOperations(builder.Configuration, o => o.Paths.Operations = \"/<your-path>\").");

    public static readonly RunTimeCheck NotAWebhook = new("Inbound",
        "{0} is mapped as a webhook, but its source takes none: it polls a vendor with no webhook (PollFrom), or verifies nothing. "
        + "Fix: drop MapLeveeWebhook<{0}>, since its connections are polled; or connect it from its root's webhook key, o.ConnectFrom<<YourRoot>, <YourWebhookKey>>(...).");

    public static readonly RunTimeCheck WebhookUncomposed = new("Inbound",
        "{0} is mapped as a webhook, and the app doesn't compose Levee's inbound module, so nothing would keep its deliveries. "
        + "Fix: reference the Levee.Inbound package from the project that declares the app's context, <PackageReference Include=\"Levee.Inbound\" />, "
        + "and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants.");
}
