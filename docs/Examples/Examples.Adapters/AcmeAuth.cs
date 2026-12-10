using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Serialization;
using Levee;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Adapters;

// begin-snippet: provider-form
// RFC 7523's JWT bearer grant, which Levee doesn't make: a form, sent to the token endpoint's origin by a typed
// client of its own.
[Provider("acme_auth", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmeAuthApi(ProviderClient<AcmeAuthApi> auth)
{
    // Sent again, it issues another token and changes nothing else at Acme.
    [ProviderAction("token", Acts.Reads)]
    public Task<Result<AcmeToken>> TokenAsync(string assertion, CancellationToken ct) =>
        auth.SendAsync(ProviderRequest.PostForm("oauth/token", new AcmeAssertionGrant("urn:ietf:params:oauth:grant-type:jwt-bearer", assertion)), reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Read<AcmeToken>(),
            // An assertion refused is refused next time too: never transient, so no retry sends it again.
            HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized => reply.CredentialRefused("Acme refused the assertion"),
            _ => reply.Unexpected(),
        }, ct);
}

internal sealed record AcmeAssertionGrant(string GrantType, string Assertion);

internal sealed record AcmeToken(string AccessToken, int ExpiresIn);
// end-snippet

[Provider("acme_lookups", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmeLookupsApi(ProviderClient<AcmeLookupsApi> acme)
{
    // begin-snippet: provider-connection
    // Authenticated per call, by the connection the app chose: the credential goes to the wire alone, and the billed
    // send's record names its connection.
    [ProviderAction("prices.lookup", Acts.Reads, Billed = true)]
    public Task<Result<AcmeRate>> LookupAsync(string zip3, ProviderCredential credential, CancellationToken ct) =>
        acme.SendAsync<AcmeRate>(ProviderRequest.Get($"lookups/{Uri.EscapeDataString(zip3)}").WithCredential(credential), ct);
    // end-snippet

    // begin-snippet: provider-path-credential
    // A key the vendor reads from the URL's path alone: the path names where it goes, ProviderCredential.Path fills it.
    [ProviderAction("areas.find", Acts.Reads, Billed = true)]
    public Task<Result<AcmeArea?>> AreaAsync(string zip, ProviderCredential key, CancellationToken ct) =>
        acme.SendAsync(ProviderRequest.Get($"{ProviderCredential.InPath}/areas/{Uri.EscapeDataString(zip)}").WithCredential(key), reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Read<AcmeArea>().Map<AcmeArea?>(area => area),
            HttpStatusCode.NotFound => Result<AcmeArea?>.Success(null),
            // A key Acme doesn't know: no retry helps until the connection's key is fixed.
            HttpStatusCode.Unauthorized => reply.CredentialRefused("Acme doesn't know the connection's key"),
            _ => reply.Unexpected(),
        }, ct);
    // end-snippet

    [ProviderAction("feeds.page", Acts.Reads)]
    public Task<Result<Examples.Contracts.AcmeFeedPage>> FeedAsync(string feed, string? after, ProviderCredential credential, CancellationToken ct) =>
        acme.SendAsync<Examples.Contracts.AcmeFeedPage>(ProviderRequest.Get(after is null
            ? $"feeds/{Uri.EscapeDataString(feed)}"
            : $"feeds/{Uri.EscapeDataString(feed)}?after={Uri.EscapeDataString(after)}").WithCredential(credential), ct);

    [ProviderAction("messages.statuses", Acts.Reads)]
    public Task<Result<Examples.Contracts.AcmeStatuses>> StatusesAsync(string acmeId, string? since, ProviderCredential credential, CancellationToken ct) =>
        acme.SendAsync<Examples.Contracts.AcmeStatuses>(ProviderRequest.Get(since is null
            ? $"messages/{Uri.EscapeDataString(acmeId)}/statuses"
            : $"messages/{Uri.EscapeDataString(acmeId)}/statuses?since={Uri.EscapeDataString(since)}").WithCredential(credential), ct);
}

internal sealed record AcmeArea(string City, string State);

// begin-snippet: provider-credential-headers
// Acme reads a connection's account and its key from two headers: one credential, one connection on the record.
internal sealed class AcmeAccountLookups(AcmeLookupsApi acme)
{
    public Task<Result<AcmeRate>> LookupAsync(string zip3, AcmeConnection connection, CancellationToken ct) =>
        acme.LookupAsync(zip3, ProviderCredential.Headers(connection.Id, ("X-Acme-Account", connection.Account), ("X-Acme-Key", connection.Key)), ct);
}
// end-snippet

internal sealed record AcmeConnection(string Id, string Account, string Key);

[Provider("acme_reports", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmeReportsApi(ProviderClient<AcmeReportsApi> acme)
{
    // begin-snippet: provider-credential-exchange
    // Authenticated by a token the app exchanges per connection: Levee has it before the send, and again, once, when Acme
    // refuses it, the second send recorded as a retry of the first.
    [ProviderAction("reports.find", Acts.Reads, Billed = true)]
    public Task<Result<AcmeReport>> ReportAsync(string account, ProviderCredentialExchange token, CancellationToken ct) =>
        acme.SendAsync(ProviderRequest.Get($"reports/{Uri.EscapeDataString(account)}").WithCredential(token), reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Read<AcmeReport>(),
            HttpStatusCode.Unauthorized => reply.CredentialRefused("Acme refused the connection's token"),
            _ => reply.Unexpected(),
        }, ct);
    // end-snippet
}

internal sealed record AcmeReport(string Account, decimal Balance);

// begin-snippet: provider-credential-exchange-tokens
// The app's own exchange, per connection: each connection's token kept until Acme refuses it, then had afresh.
internal sealed class AcmeConnectionTokens(AcmeAuthApi auth)
{
    private readonly ConcurrentDictionary<string, ProviderCredential> _held = new();

    public ProviderCredentialExchange For(string connection, string assertion) => async (refused, ct) =>
    {
        // Let go before it's had again, so a failed exchange leaves no refused token for the next call; one another call
        // already put in its place is kept, and sent.
        if (refused is not null)
        {
            _held.TryRemove(KeyValuePair.Create(connection, refused));
        }
        if (_held.TryGetValue(connection, out var held))
        {
            return held;
        }
        var token = await auth.TokenAsync(assertion, ct);
        return token.Map(issued => _held[connection] = ProviderCredential.Bearer(connection, issued.AccessToken));
    };
}
// end-snippet

// What the adapter of a port would do: each call the connection's exchange, never a token of its own.
internal sealed class AcmeAccountReports(AcmeReportsApi acme, AcmeConnectionTokens tokens)
{
    public async Task<Result<decimal>> BalanceAsync(string connection, string assertion, string account, CancellationToken ct) =>
        (await acme.ReportAsync(account, tokens.For(connection, assertion), ct)).Map(report => report.Balance);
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

    [AdapterSetup]
    internal static void AddAcmeReports(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<AcmeConnectionTokens>();
        services.AddTransient<AcmeAccountReports>();
        services.AddLeveeProvider<AcmeReportsApi>(http => http.BaseAddress = new Uri(configuration["AcmeReports:Url"] ?? "https://api.acme.example/"));
    }
}
