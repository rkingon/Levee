using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.AspNetCore;

[Brief("A vendor's webhook (a signed callback: an inbound text, a payment's event)",
    Shape = "app.MapLeveeWebhook<TSource>(\"/webhooks/<vendor>/{connection}\") in the Host: the body read once under its cap, the signature verified with the connection's material, the delivery kept with its processing, then 2xx; a duplicate 2xx too, an unknown connection or bad signature 401, a body over the cap 413, the inbox or connection store unavailable 503. Never 4xx for the payload's shape.",
    Index = "`MapLeveeWebhook<TSource>(\"/webhooks/<vendor>/{connection}\")` in the Host",
    Doc = "docs/inbound.md")]
public static class LeveeWebhookEndpointRouteBuilderExtensions
{
    /// <summary>
    /// A vendor's deliveries to <paramref name="pattern"/>, which names the connection (<c>{connection}</c>): each kept, its
    /// processing queued, before the vendor is answered, so what's answered 2xx is never lost. Its source is registered where
    /// the app composes (<c>AddLeveeInbound&lt;TSource, TRecord&gt;</c>).
    /// </summary>
    public static IEndpointConventionBuilder MapLeveeWebhook<TSource>(this IEndpointRouteBuilder endpoints, string pattern)
        where TSource : class
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        if (!pattern.Contains("{connection}", StringComparison.Ordinal))
        {
            throw new ArgumentException(WebhookChecks.NoConnection.Format(pattern, typeof(TSource).Name), nameof(pattern));
        }
        var acceptor = endpoints.ServiceProvider.GetService<InboundAcceptor>()
            ?? throw new InvalidOperationException(InboundChecks.NotRegistered.Format(typeof(TSource).Name));
        var source = acceptor.Find(typeof(TSource));
        if (!source.Webhook)
        {
            throw new InvalidOperationException(InboundChecks.NotAWebhook.Format(typeof(TSource).Name));
        }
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
            // Nothing of why: a vendor's retry is told only whether to retry.
            return await acceptor.AcceptAsync(source, connection, envelope, http.RequestAborted) switch
            {
                InboundAnswer.Accepted or InboundAnswer.Duplicate => Results.Ok(),
                InboundAnswer.Unknown or InboundAnswer.Unverified => Results.StatusCode(StatusCodes.Status401Unauthorized),
                _ => Results.StatusCode(StatusCodes.Status503ServiceUnavailable),
            };
        }).ExcludeFromDescription();
    }
}

internal static class WebhookChecks
{
    public static readonly RunTimeCheck NoConnection = new("Inbound",
        "The webhook {0} for {1} names no {{connection}}: a delivery is verified and kept as the connection its route names. "
        + "Fix: name it in the route, /webhooks/<vendor>/{{connection}}.");
}
