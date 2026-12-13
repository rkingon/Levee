using System.Net;
using System.Text.Json.Serialization;
using Levee;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Adapters;

[Provider("acme_post", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Sandbox)]
internal sealed class AcmePostApi(ProviderClient<AcmePostApi> acme)
{
    // begin-snippet: provider-once
    // Acme Post holds a letter to no key: Levee's marker does. A run that finds an earlier send may have landed reads the
    // letter back by its reference instead, which Acme documents as complete: none found is none sent.
    [ProviderAction("letters.send", Acts.Once)]
    public Task<Result<AcmeLetter>> SendAsync(AcmeLetterRequest letter, [SendId] string sendId, CancellationToken ct) =>
        acme.SendAsync<AcmeLetter>(ProviderRequest.Post("letters", letter).WithIdempotencyKey(sendId), c => FindAsync(sendId, c), ct);

    [ProviderAction("letters.find", Acts.Reads)]
    public Task<Result<Landing<AcmeLetter>>> FindAsync([SendId] string reference, CancellationToken ct) =>
        acme.SendAsync<Landing<AcmeLetter>>(ProviderRequest.Get($"letters/by-reference/{Uri.EscapeDataString(reference)}"), reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Read<AcmeLetter>().Map(letter => Landing.Of(letter)),
            HttpStatusCode.NotFound => Landing<AcmeLetter>.Absent,
            // Acme says the letter is still being made: whether it landed can't be told yet.
            HttpStatusCode.Accepted => Landing<AcmeLetter>.Unknown,
            _ => reply.Unexpected(),
        }, ct);
    // end-snippet
}

internal sealed record AcmeLetterRequest(string To, string Text, string Reference);

internal sealed record AcmeLetter(string Id);

internal static class AcmePostSetup
{
    [AdapterSetup]
    internal static void AddAcmePost(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeProvider<AcmePostApi>(http => http.BaseAddress = new Uri(configuration["AcmePost:Url"] ?? "https://post.acme.example/"));
}
