using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Levee.IntegrationTests;

/// <summary>
/// A Host's bearer token is read from the Authorization header alone: a vendor's form-encoded callback, verified by a signature
/// over its bytes, reaches its endpoint as it was sent, and a token in a form or the address authenticates no one.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static readonly byte[] CallbackKey = Encoding.UTF8.GetBytes("vendor-signing-key");

    private static void Callbacks(WebApplication app)
    {
        // As a vendor's webhook is verified: an HMAC over the raw body, before anything parses it.
        app.MapPost("/callback", async (HttpContext http) =>
        {
            using var body = new MemoryStream();
            await http.Request.Body.CopyToAsync(body, http.RequestAborted);
            var expected = Convert.ToHexStringLower(HMACSHA256.HashData(CallbackKey, body.ToArray()));
            return http.Request.Headers["Vendor-Signature"] == expected ? Results.Text("verified") : Results.StatusCode(StatusCodes.Status401Unauthorized);
        });
        app.MapPost("/signed-in", () => "signed in").RequireAuthorization();
    }

    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient http, string path, string form, string? bearer = null, bool signed = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(form, Encoding.UTF8, "application/x-www-form-urlencoded") };
        if (signed)
        {
            request.Headers.Add("Vendor-Signature", Convert.ToHexStringLower(HMACSHA256.HashData(CallbackKey, Encoding.UTF8.GetBytes(form))));
        }
        if (bearer is not null)
        {
            request.Headers.Authorization = new("Bearer", bearer);
        }
        return await http.SendAsync(request, Ct);
    }

    [Fact]
    public async Task A_form_encoded_callback_keeps_its_bytes_and_a_token_is_read_from_the_header_alone()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, map: Callbacks);
        using var http = Client(app);
        var token = (await TokenAsync(http, ("grant_type", "client_credentials"), ("client_id", "acme-live"), ("client_secret", "acme-live-secret")))
            .GetProperty("access_token").GetString()!;

        using var callback = await PostFormAsync(http, "callback", "event=paid&amount=1200", signed: true);
        using var header = await PostFormAsync(http, "signed-in", "note=1", bearer: token);
        using var form = await PostFormAsync(http, "signed-in", "note=1&access_token=" + Uri.EscapeDataString(token));
        using var address = await PostFormAsync(http, "signed-in?access_token=" + Uri.EscapeDataString(token), "note=1");

        Assert.Equal((HttpStatusCode.OK, "verified"), (callback.StatusCode, await callback.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(HttpStatusCode.OK, header.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, form.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, address.StatusCode);
    }

    [Fact]
    public async Task A_marked_resource_takes_a_token_in_the_header_alone_and_refuses_one_in_a_form_or_the_address()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var token = (await TokenAsync(http, ("grant_type", "client_credentials"), ("client_id", "acme-live"), ("client_secret", "acme-live-secret")))
            .GetProperty("access_token").GetString()!;

        using var header = await PostFormAsync(http, "guarded", "note=1", bearer: token);
        using var form = await PostFormAsync(http, "guarded", "note=1&access_token=" + Uri.EscapeDataString(token));
        using var address = await PostFormAsync(http, "guarded?access_token=" + Uri.EscapeDataString(token), "note=1");
        // Where the resource's own gate is all that stands, it says why.
        using var gated = await PostFormAsync(http, "other", "note=1&access_token=" + Uri.EscapeDataString(token));

        Assert.Equal(HttpStatusCode.OK, header.StatusCode);
        // A token the Host doesn't read is none: the challenge names the resource's metadata, behind the Host's authorization or not.
        foreach (var refused in new[] { form, address, gated })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            Assert.Contains("resource_metadata=", refused.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        }
        Assert.Contains("error=\"invalid_request\"", gated.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
    }
}
