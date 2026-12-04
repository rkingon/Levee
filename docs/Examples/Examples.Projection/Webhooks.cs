using System.Text;
using Examples.Contracts;
using Levee;
using Levee.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;

namespace Examples.Projection;

// The vendor's payload, as it sends it: a retry carries the same id, so it's the same note.
public sealed record InboundNote(Guid Id, string Text);

public static class Webhooks
{
    private const int MaxBytes = 64 * 1024;

    // begin-snippet: webhook-route
    // A vendor's webhook: its caller is the connection whose signature the delegate verified, over the bytes LeveeBody binds.
    public static RouteGroupBuilder MapNotesWebhook(this IEndpointRouteBuilder endpoints, Func<HttpContext, ValueTask<Principal?>> caller)
    {
        var hooks = endpoints.MapLeveeApi("/webhooks", caller, document: "webhooks");
        hooks.MapPost("/{connection}/tenants/{tenant}/notes", (string tenant, LeveeBody<InboundNote> note) => new CreateNote(note.Value.Id, tenant, note.Value.Text));
        return hooks;
    }
    // end-snippet

    // begin-snippet: webhook-hand-written
    // A vendor that posts a form and wants 204: hand-written, so its body over the cap is this route's to answer.
    public static IEndpointRouteBuilder MapNotesFormWebhook(this IEndpointRouteBuilder endpoints, Func<HttpContext, ValueTask<Principal?>> caller)
    {
        endpoints.MapPost("/webhooks/{connection}/tenants/{tenant}/forms", async (string tenant, HttpContext http, Dispatcher dispatcher) =>
        {
            Principal? connection;
            ReadOnlyMemory<byte> body;
            try
            {
                connection = await caller(http);
                body = await http.Request.LeveeRawBodyAsync(MaxBytes, http.RequestAborted); // the bytes the delegate verified, kept
            }
            catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                return Results.Problem(e.Message, statusCode: e.StatusCode);
            }
            if (connection is null)
            {
                return LeveeProblems.Result(Error.Unauthenticated("The webhook's signature didn't verify."), http);
            }
            var form = QueryHelpers.ParseQuery(Encoding.UTF8.GetString(body.Span));
            if (!Guid.TryParse(form["id"], out var id) || form["text"] is not [{ } text])
            {
                return LeveeProblems.Result(Error.Validation(LeveeErrors.InvalidInput, "Send the note's id and text."), http);
            }
            var created = await dispatcher.SendAsync(new CreateNote(id, tenant, text), connection, http.RequestAborted);
            return created.IsSuccess ? Results.NoContent() : LeveeProblems.Result(created.Error, http);
        });
        return endpoints;
    }
    // end-snippet
}
