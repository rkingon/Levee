using System.Net;
using System.Text.Json.Serialization;
using Levee;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Adapters;

// begin-snippet: provider-form
// RFC 6749's client-credentials exchange: a form, sent to the token endpoint's origin by a typed client of its own.
[Provider("acme_auth", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmeAuthApi(ProviderClient<AcmeAuthApi> auth)
{
    // Sent again, it issues another token and changes nothing else at Acme.
    [ProviderAction("token", Acts.Reads)]
    public Task<Result<AcmeToken>> TokenAsync(AcmeClient client, CancellationToken ct) =>
        auth.SendAsync(ProviderRequest.PostForm("oauth/token", new AcmeTokenRequest("client_credentials", client.Id, client.Secret)), reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Read<AcmeToken>(),
            HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized => Error.Unavailable("acme.client_refused", "Acme refused the connection's client id or secret."),
            _ => reply.Unexpected(),
        }, ct);
}

internal sealed record AcmeTokenRequest(string GrantType, string ClientId, string ClientSecret);

internal sealed record AcmeToken(string AccessToken, int ExpiresIn);
// end-snippet

/// <summary>A connection's OAuth client, as the app keeps it: its id and secret rotate together.</summary>
internal sealed record AcmeClient(string Id, string Secret);

/// <summary>A connection the app chose for this call (a tenant's own, the platform's): its id, and the token it authenticates with.</summary>
internal sealed record AcmeConnection(string Id, string Token);

[Provider("acme_lookups", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmeLookupsApi(ProviderClient<AcmeLookupsApi> acme)
{
    // begin-snippet: provider-connection
    // Authenticated per call, by the connection the app chose: its record names the connection, never its token.
    [ProviderAction("prices.lookup", Acts.Reads, Billed = true)]
    public Task<Result<AcmePrice>> LookupAsync(string zip3, AcmeConnection connection, CancellationToken ct) =>
        acme.SendAsync<AcmePrice>(ProviderRequest.Get($"lookups/{Uri.EscapeDataString(zip3)}")
            .WithHeader("Authorization", $"Bearer {connection.Token}")
            .WithConnection(connection.Id), ct);
    // end-snippet
}

internal static class AcmeAuthSetup
{
    // begin-snippet: provider-form-setup
    // The token endpoint is an origin of its own, so a provider of its own.
    [AdapterSetup]
    internal static void AddAcmeAuth(IServiceCollection services, IConfiguration configuration)
    {
        services.AddLeveeProvider<AcmeAuthApi>(http => http.BaseAddress = new Uri(configuration["AcmeAuth:Url"] ?? "https://auth.acme.example/"));
        services.AddLeveeProvider<AcmeLookupsApi>(http => http.BaseAddress = new Uri(configuration["AcmeLookups:Url"] ?? "https://api.acme.example/"));
    }
    // end-snippet
}
