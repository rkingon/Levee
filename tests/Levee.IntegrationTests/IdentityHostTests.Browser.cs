using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Web;
using Microsoft.AspNetCore.Builder;
using Levee.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

public sealed partial class IdentityHostTests
{
    private const string EmailCodesShape = "email";

    private static void Codes(SignInMethods m) => m.EmailCodes(code => new SendEmailCode(code.Address, code.Code));

    /// <summary>A web's authorization request, as its OpenID Connect handler sends it, and the verifier it redeems the code with.</summary>
    private sealed record Authorization(string Url, string Verifier, string Client = "web")
    {
        public static Authorization New(string? extra = null, string client = "web")
        {
            var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var challenge = Convert.ToBase64String(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return new($"connect/authorize?client_id={client}&response_type=code&scope=openid%20offline_access&redirect_uri={Uri.EscapeDataString(Web)}"
                + $"&code_challenge={challenge}&code_challenge_method=S256&state=s{extra}", verifier, client);
        }
    }

    private static Uri At(HttpResponseMessage response) => new(new Uri("https://localhost/"), response.Headers.Location!);

    /// <summary>The page's form token, read from a GET of it.</summary>
    private static async Task<string> FormTokenAsync(HttpClient http, string page) =>
        Antiforgery().Match(await http.GetStringAsync(page, Ct)).Groups[1].Value;

    /// <summary>A form posted as a browser posts it: the page's own antiforgery token with it.</summary>
    private static async Task<HttpResponseMessage> PostAsync(HttpClient http, string page, string? handler, params (string Key, string Value)[] fields) =>
        // Any of the browser's tokens is the form's: the sign-in page always has one.
        await PostTokenAsync(http, await FormTokenAsync(http, "Identity/Account/Login"), page, handler, fields);

    /// <summary>As <see cref="PostAsync"/>, its form token read before: the sign-in page read now could wait on what the post is about.</summary>
    private static async Task<HttpResponseMessage> PostTokenAsync(HttpClient http, string token, string page, string? handler, params (string Key, string Value)[] fields)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, page.Split('?')[0] + (handler is null ? "" : "?handler=" + handler))
        {
            Content = new FormUrlEncodedContent(fields.Select(f => KeyValuePair.Create(f.Key, f.Value)).Append(KeyValuePair.Create("__RequestVerificationToken", token))),
        };
        // As a browser's form post says where it's from.
        request.Headers.Add("Origin", "https://localhost");
        return await http.SendAsync(request, Ct);
    }

    /// <summary>The authorization's code, from where the provider sent the browser back to the web, redeemed for tokens.</summary>
    private static async Task<JsonElement> RedeemAsync(HttpClient http, Authorization authorization, HttpResponseMessage back)
    {
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        Assert.StartsWith(Web, back.Headers.Location!.ToString(), StringComparison.Ordinal);
        var code = HttpUtility.ParseQueryString(back.Headers.Location!.Query)["code"]!;
        return await TokenAsync(http, ("grant_type", "authorization_code"), ("code", code), ("redirect_uri", Web), ("client_id", authorization.Client),
            ("client_secret", authorization.Client + "-secret"), ("code_verifier", authorization.Verifier));
    }

    /// <summary>Signs in by an emailed code, from the sign-in page an authorization sends the browser to, and answers its tokens.</summary>
    private static async Task<JsonElement> CodeSignInAsync(HttpClient http, string address, string? extra = null, string client = "web")
    {
        var authorization = Authorization.New(extra, client);
        using var first = await http.GetAsync(authorization.Url, Ct);
        var login = At(first);
        Assert.Equal("/Identity/Account/Login", login.AbsolutePath);
        var back = HttpUtility.ParseQueryString(login.Query)["ReturnUrl"]!;
        using var sent = await SendCodeAsync(http, address, back);
        using var verified = await VerifyAsync(http, address);
        // A guest the browser held goes on with its move named, to the same authorization.
        Assert.StartsWith(back, verified.Headers.Location?.ToString(), StringComparison.Ordinal);
        using var coded = await http.GetAsync(verified.Headers.Location!.ToString().TrimStart('/'), Ct);
        return await RedeemAsync(http, authorization, coded);
    }

    private static async Task<HttpResponseMessage> SendCodeAsync(HttpClient http, string address, string returnUrl = "/") =>
        await PostAsync(http, "Identity/Account/Code", "Send", ("Via", "email"), ("Address", address), ("ReturnUrl", returnUrl));

    /// <summary>The last code sent to <paramref name="address"/>, entered on the code page.</summary>
    private static async Task<HttpResponseMessage> VerifyAsync(HttpClient http, string address, string? code = null)
    {
        var response = await PostAsync(http, "Identity/Account/Code", "Verify", ("Code", code ?? Outbox.Last(address)));
        return response;
    }

    private static string Address() => $"p{Guid.NewGuid():N}@example.test";

    private static async Task<IdentityUser?> FindAsync(WebApplication app, string id)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByIdAsync(id);
    }
}
