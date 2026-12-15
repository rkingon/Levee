using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Routing;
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
        HostPaths.CheckedOnceStarted(endpoints, nameof(MapLeveeWebhook));
        var named = typeof(TSource).Name;
        var rooted = root is null ? "" : $", \"{root}\"";
        var route = new LeveeRoute($"moved by app.MapLeveeWebhook<{named}>(\"/webhooks/<vendor>/{{connection}}\"{rooted})",
            (path, theirs) => WebhookChecks.Taken.Format(path, named, theirs, rooted))
        {
            // A row's connection is its key as written; the app's own Connect may take any.
            Takes = source.Options.Connect is null
                ? new Dictionary<string, Func<string, bool>> { ["connection"] = c => Guid.TryParseExact(c, "D", out _) }
                : new Dictionary<string, Func<string, bool>>(),
        };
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
        }).ExcludeFromDescription().WithMetadata(new WebhookRoute(typeof(TSource), root), route);
    }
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

    public static readonly StartupCheck Taken = new("Inbound",
        "The webhook {0} for {1} answers what {2} answers too, so one of them would never run, or neither would (an ambiguous match). "
        + "Fix: map the webhook at a route of its own, app.MapLeveeWebhook<{1}>(\"/webhooks/<vendor>/{{connection}}\"{3}), or move the other.");

    public static readonly RunTimeCheck NotAWebhook = new("Inbound",
        "{0} is mapped as a webhook, but its source takes none: it polls a vendor with no webhook (PollFrom), or verifies nothing. "
        + "Fix: drop MapLeveeWebhook<{0}>, since its connections are polled; or connect it from its root's webhook key, o.ConnectFrom<<YourRoot>, <YourWebhookKey>>(...).");

    public static readonly RunTimeCheck WebhookUncomposed = new("Inbound",
        "{0} is mapped as a webhook, and the app doesn't compose Levee's inbound module, so nothing would keep its deliveries. "
        + "Fix: reference the Levee.Inbound package from the project that declares the app's context, <PackageReference Include=\"Levee.Inbound\" />, "
        + "and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants.");
}
