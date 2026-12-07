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
    // Each server-sent event's data read as the vendor's record, as it arrives.
    [ProviderAction("replies.stream", Acts.Reads)]
    public Task<Result<ProviderStream<AcmeDelta>>> ReplyAsync(AcmePrompt prompt, CancellationToken ct) =>
        acme.StreamAsync<AcmeDelta>(ProviderRequest.Post("replies", prompt), ct);
    // end-snippet

    // begin-snippet: provider-stream-events
    // Events named by what they carry, a vendor's error among them, and a last word that ends the answer.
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

// begin-snippet: provider-stream-adapter
// The vendor's events mapped into the port's own values as they're read; the stream's end is its reader's.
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
