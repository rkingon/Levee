using System.Globalization;
using System.Net;
using System.Text.Json.Serialization;
using Examples.Application;
using Levee;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Adapters;

// begin-snippet: vendor-code-provider
// Acme Verify makes the code, sends it and checks it. The send is a delivery: under dotnet levee dev it's captured, and the
// check answered by the stand-in below.
[Provider("acme_verify", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmeVerifyApi(ProviderClient<AcmeVerifyApi> acme)
{
    [ProviderAction("verifications.create", Acts.ByKey), Delivers(DeliveryChannel.Sms)]
    public Task<Result<AcmeVerification>> SendAsync(AcmeVerificationRequest verification, [SendId] string sendId, CancellationToken ct) =>
        acme.SendAsync<AcmeVerification>(ProviderRequest.Post("verifications", verification).WithIdempotencyKey(sendId), ct);

    // Acme answers 404 for a verification that expired, was approved already, or is out of tries.
    [ProviderAction("verifications.check", Acts.ByKey)]
    public Task<Result<AcmeVerificationCheck>> CheckAsync(string verification, string code, [SendId] string sendId, CancellationToken ct) =>
        acme.SendAsync<AcmeVerificationCheck>(
            ProviderRequest.Post($"verifications/{Uri.EscapeDataString(verification)}/check", new AcmeCheckRequest(code)).WithIdempotencyKey(sendId),
            reply => reply.Status switch
            {
                HttpStatusCode.OK => reply.Read<AcmeVerificationCheck>(),
                HttpStatusCode.NotFound => new AcmeVerificationCheck("expired"),
                _ => reply.Unexpected(),
            }, ct);
}

internal sealed record AcmeVerificationRequest(string To, string ClientReference);

internal sealed record AcmeVerification(string Id);

internal sealed record AcmeCheckRequest([property: Secret] string Code);

internal sealed record AcmeVerificationCheck(string Status);

internal sealed class AcmeCodeVerifier(AcmeVerifyApi acme) : ICodeVerifier
{
    public async Task<Result<string>> SendAsync(string phone, string key, CancellationToken ct) =>
        (await acme.SendAsync(new AcmeVerificationRequest(phone, key), key, ct)).Map(sent => sent.Id);

    // Only Acme's own word is a verdict: a status it's never documented is a failure, which is no one's wrong guess.
    public async Task<Result<SignInCodeVerdict>> CheckAsync(string reference, string code, string key, CancellationToken ct) =>
        (await acme.CheckAsync(reference, code, key, ct)).Bind<SignInCodeVerdict>(check => check.Status switch
        {
            "approved" => SignInCodeVerdict.Right,
            "pending" => SignInCodeVerdict.Wrong,
            "expired" => SignInCodeVerdict.Expired,
            _ => Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, "Acme answered a check with a status it doesn't document."),
        });
}

// In Development the captured send's reference says its code, so the check, answered by another process or after a restart,
// knows it with nothing kept between them.
[StandIn(typeof(AcmeVerifyApi))]
internal sealed class AcmeVerifyStandIn : IAcmeVerifyApiStandIn
{
    public static string Code(string reference) =>
        (Convert.ToUInt32(reference.Replace("-", "", StringComparison.Ordinal)[^8..], 16) % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);

    public StandInAnswer Check(StandInRequest request) => StandInAnswer.Json(HttpStatusCode.OK,
        new AcmeVerificationCheck(request.Body<AcmeCheckRequest>().Code == Code(request.Path.Split('/')[1]) ? "approved" : "pending"));
}
// end-snippet

[Settings("AcmeVerify", KeyOf = typeof(AcmeVerifyApi))]
internal sealed partial record AcmeVerifyKey([property: Secret] string Key);

internal static class AcmeVerifySetup
{
    [AdapterSetup]
    internal static void AddAcmeVerify(IServiceCollection services, IConfiguration configuration)
    {
        services.AddLeveeProvider<AcmeVerifyApi>(http => http.BaseAddress = new Uri(configuration["AcmeVerify:Url"] ?? "https://verify.acme.example/"),
                options => configuration.GetSection("AcmeVerify:Calls").Bind(options))
            .AddLeveeKey(ProviderKey.Bearer<AcmeVerifyKey>(key => key.Key));
        // begin-snippet: vendor-code-capture
        services.AddLeveeDelivery<AcmeVerifyApi, AcmeVerificationRequest, AcmeVerification>(nameof(AcmeVerifyApi.SendAsync),
            sent => new DevDelivery([sent.To]) { Text = $"Your code is {AcmeVerifyStandIn.Code(sent.ClientReference)}." },
            sent => new AcmeVerification(sent.ClientReference));
        // end-snippet
    }
}
