using System.Net;
using System.Text.Json.Serialization;
using Examples.Application;
using Levee;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Adapters;

[Provider("acme_chat", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmeChatApi(ProviderClient<AcmeChatApi> acme)
{
    // begin-snippet: provider-stream
    // A model's tokens, read as they arrive: a whole answer would wait out the model.
    [ProviderAction("replies.stream", Acts.Reads)]
    public Task<Result<ProviderStream<AcmeDelta>>> ReplyAsync(AcmePrompt prompt, CancellationToken ct) =>
        acme.StreamAsync<AcmeDelta>(ProviderRequest.Post("replies", prompt), ct);
    // end-snippet

    // begin-snippet: provider-stream-events
    // An error Acme sends mid-answer is its break, and its last word ends the answer even with the connection left open.
    [ProviderAction("messages.stream", Acts.Reads)]
    public Task<Result<ProviderStream<AcmeDelta>>> MessagesAsync(AcmePrompt prompt, CancellationToken ct) =>
        acme.StreamAsync(ProviderRequest.Post("messages", prompt), reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Events<AcmeDelta>(e => e.Name switch
            {
                "delta" => e.Read<AcmeDelta>(),
                "error" => e.BrokeOff("Acme's model is overloaded"),
                "stop" => e.End(),
                _ => e.Skip(),
            }, endsWithEvent: true),
            _ => reply.Unexpected(),
        }, ct);
    // end-snippet
}

internal sealed record AcmePrompt(string Text);

internal sealed record AcmeDelta(string Text);

// begin-snippet: provider-standin-stream
// A stream answered as its frames: a bare one is an event's data, a named one is written as the vendor names it.
[StandIn(typeof(AcmeChatApi))]
internal sealed class AcmeChatStandIn : IAcmeChatApiStandIn
{
    public StandInAnswer Reply(StandInRequest request) => StandInAnswer.Events("""{"text":"Hello"}""", """{"text":", world"}""");

    public StandInAnswer Messages(StandInRequest request) =>
        StandInAnswer.Events("event: delta\ndata: {\"text\":\"Hello\"}", "event: stop\ndata: {}");
}
// end-snippet

// begin-snippet: provider-stream-adapter
// Mapped outside the read, so the stream the action answered is the one its reader lets go of.
[Adapter]
internal sealed class AcmeReplies(AcmeChatApi acme) : IReplies
{
    public async Task<Result<IAsyncEnumerable<string>>> ReplyAsync(string prompt, CancellationToken ct) =>
        (await acme.ReplyAsync(new AcmePrompt(prompt), ct)).Map(stream => stream.Select(delta => delta.Text));
}
// end-snippet

internal static class AcmeChatSetup
{
    [AdapterSetup]
    internal static void AddAcmeChat(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeProvider<AcmeChatApi>(http => http.BaseAddress = new Uri(configuration["AcmeChat:Url"] ?? "https://chat.acme.example/"));
}
