using Examples.Contracts;
using Levee;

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
