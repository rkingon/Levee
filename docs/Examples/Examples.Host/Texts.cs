using System.Text.Json;
using Examples.Contracts;
using Levee;
using Examples.Projection;
using Levee.AspNetCore;
using Oxbow;

namespace Examples.Host;

// begin-snippet: parent-principal
// An organization's vendor connection, as its webhook's signature proves it: the organization is where the Host keeps the
// connection, never what the request says.
public sealed record TextConnection(string Subject, string Organization) : Principal(Subject), IParentScopedPrincipal
{
    string IParentScopedPrincipal.ParentKey => Organization;
}
// end-snippet

/// <summary>An inbound text, as the vendor's webhook sends it.</summary>
public sealed record InboundText(string EventId, string Line, string Phone, string Keyword, string Body);

// begin-snippet: parent-webhook-route
internal static class TextWebhook
{
    // An organization's connections, and the secret each was given: kept where the app composes, never read from the request.
    internal interface ITextConnections
    {
        ValueTask<(string Organization, byte[] Secret)?> FindAsync(string connection, CancellationToken ct);
    }

    // The connection whose signature verified, over the raw bytes the route reads after it; null answers 401.
    public static async ValueTask<TextConnection?> CallerAsync(HttpContext http, string connection) =>
        await http.RequestServices.GetRequiredService<ITextConnections>().FindAsync(connection, http.RequestAborted) is ({ } organization, { } secret)
        && await WebhookCallers.SignedAsync(http, secret)
            ? new TextConnection($"connection/{connection}", organization)
            : null;

    public static IEndpointRouteBuilder MapTextsWebhook(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/webhooks/{connection}/texts", async Task<IResult> (string connection, HttpContext http, Dispatcher dispatcher) =>
        {
            TextConnection? caller;
            try
            {
                caller = await CallerAsync(http, connection);
            }
            catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                return Results.Problem(e.Message, statusCode: e.StatusCode);
            }
            if (caller is null)
            {
                return LeveeProblems.Result(Error.Unauthenticated("The webhook's signature didn't verify."), http);
            }
            var body = await http.Request.LeveeRawBodyAsync(64 * 1024, http.RequestAborted);
            return JsonSerializer.Deserialize<InboundText>(body.Span, JsonSerializerOptions.Web) is { } text
                ? await DeliverAsync(dispatcher, caller, connection, text, http.RequestAborted)
                : LeveeProblems.Result(Error.Validation(LeveeErrors.InvalidInput, "Send the inbound text."), http);
        });
        return endpoints;
    }

    // Sent where the routing read says, then once more where the conversation began if it began elsewhere since: the claims
    // of the write that was refused rolled back with it. Acknowledged only once a write committed or answered a duplicate,
    // so the vendor redelivers anything else, and a redelivery is a duplicate wherever it's routed.
    public static async Task<IResult> DeliverAsync(Dispatcher dispatcher, TextConnection caller, string connection, InboundText text, CancellationToken ct)
    {
        var routed = await dispatcher.SendAsync(new RouteText(text.Line, text.Phone, text.Keyword), caller, ct);
        if (!routed.IsSuccess || routed.Value.Project is not { } project)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        var received = await dispatcher.SendAsync(Receive(project), caller, ct);
        if (received.Error is { Code: "routing.elsewhere", Fields: { } held } && held["project"] is [var elsewhere])
        {
            received = await dispatcher.SendAsync(Receive(elsewhere), caller, ct);
        }
        return received.IsSuccess ? Results.Ok() : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        ReceiveText Receive(string to) => new(to, connection, text.EventId, text.Line, text.Phone, text.Body);
    }
}
// end-snippet

internal static class TextsInbox
{
    // begin-snippet: inbound-registration
    // The vendor's texts, kept before they're answered, then processed as the organization's connection. Connect reads the
    // connection once as a delivery is accepted, and again as it's processed: one moved to another organization since is
    // another namespace, so its deliveries aren't processed there.
    public static IOxbowBuilder AddTextsInbox(this IOxbowBuilder oxbow)
    {
        oxbow.AddArgsEncryption(_ => { }); // seals what a delivery keeps, over the key ring every node shares
        oxbow.Services.AddLeveeInbound<TextsInbound, VendorText>("texts", o => o.Connect = async (services, connection, ct) =>
            await services.GetRequiredService<TextWebhook.ITextConnections>().FindAsync(connection, ct) is ({ } organization, { } secret)
                ? new InboundConnection(new TextConnection($"connection/{connection}", organization),
                    InboundBinding.UnderParent($"{connection}@{organization}", organization), new InboundMaterial(secret))
                : null);
        return oxbow;
    }
    // end-snippet
}
