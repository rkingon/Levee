using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// Dynamic client registration (RFC 7591), where the app allows it: a public client that authenticates with nothing but PKCE,
/// its redirect URIs those it names, a few an hour per client address, removed once it's gone unused. Anyone may register a
/// client named anything, which is why it's off by default: the consent page names the client's redirect host beside the
/// name it gave itself.
/// </summary>
internal static class ClientRegistration
{
    private const int Largest = 8 * 1024;

    public static async Task<IResult> RegisterAsync(HttpContext http, LeveeIdentityOptions options, LeveeOptions levee, ThirdPartyStore store,
        ClientMetadataDocuments documents, IOpenIddictApplicationManager applications, TimeProvider time)
    {
        var ct = http.RequestAborted;
        if (options.ThirdParty is not { Registers: true } thirdParty)
        {
            return Results.NotFound();
        }
        // The start refuses a Host that registers clients with no lead for them, so this is a Host that skipped its checks.
        var lead = levee.Leads.ThirdPartyClients?.Current
            ?? throw new InvalidOperationException(CredentialLeadChecks.Undeclared.Format(options.Paths.Register, CredentialLeads.ThirdPartyClient, nameof(CredentialLeads.ThirdPartyClients)));
        if (http.Request.ContentLength is > Largest || !(http.Request.ContentType ?? "").StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
        {
            return Refused("invalid_client_metadata", $"Send the client's metadata as JSON of {Largest} bytes or fewer.");
        }
        var buffer = new byte[Largest + 1];
        var read = 0;
        while (read < buffer.Length && await http.Request.Body.ReadAsync(buffer.AsMemory(read), ct) is var n and > 0)
        {
            read += n;
        }
        JsonElement root;
        try
        {
            using var parsed = read > Largest ? throw new JsonException() : JsonDocument.Parse(buffer.AsMemory(0, read));
            root = parsed.RootElement.Clone();
        }
        catch (JsonException)
        {
            return Refused("invalid_client_metadata", $"Send the client's metadata as JSON of {Largest} bytes or fewer.");
        }
        if (root.ValueKind != JsonValueKind.Object)
        {
            return Refused("invalid_client_metadata", "The client's metadata is a JSON object.");
        }
        if (ClientMetadataDocuments.Redirects(root) is (null, var why))
        {
            return Refused("invalid_redirect_uri", $"{why}.");
        }
        if (ClientMetadataDocuments.Public(root) is { } secret || root.TryGetProperty("client_secret", out _))
        {
            return Refused("invalid_client_metadata", "Only a public client registers here: token_endpoint_auth_method none, with PKCE.");
        }
        if (!Only(root, "grant_types", GrantTypes.AuthorizationCode, GrantTypes.RefreshToken) || !Only(root, "response_types", ResponseTypes.Code))
        {
            return Refused("invalid_client_metadata", "A client registers for the authorization code flow and refresh tokens alone.");
        }
        var name = root.TryGetProperty("client_name", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString()! : "";
        if (name.Length is 0 or > 100)
        {
            return Refused("invalid_client_metadata", "Name the client (client_name), in 100 characters or fewer.");
        }
        var clientId = lead + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        if (!await store.StartAsync(clientId, ThirdParty.Registered, http.Connection.RemoteIpAddress?.ToString() ?? "", thirdParty.RegistrationsPerAddressPerHour, null, ct))
        {
            return Results.Json(new { error = "temporarily_unavailable", error_description = "Too many clients registered from this address; try again later." },
                statusCode: StatusCodes.Status429TooManyRequests);
        }
        var redirects = ClientMetadataDocuments.Redirects(root).Redirects!;
        try
        {
            await applications.CreateAsync(documents.Describe(clientId, new(name, redirects), ThirdParty.Registered), ct);
        }
        catch
        {
            await store.ForgetAsync(clientId, CancellationToken.None);
            throw;
        }
        return Results.Json(new Dictionary<string, object>
        {
            ["client_id"] = clientId,
            ["client_id_issued_at"] = time.GetUtcNow().ToUnixTimeSeconds(),
            ["client_name"] = name,
            ["redirect_uris"] = redirects.Select(r => r.AbsoluteUri).ToArray(),
            ["grant_types"] = new[] { GrantTypes.AuthorizationCode, GrantTypes.RefreshToken },
            ["response_types"] = new[] { ResponseTypes.Code },
            ["token_endpoint_auth_method"] = ClientAuthenticationMethods.None,
        }, statusCode: StatusCodes.Status201Created);
    }

    private static bool Only(JsonElement root, string name, params string[] allowed) =>
        !root.TryGetProperty(name, out var listed)
        || listed.ValueKind == JsonValueKind.Array && listed.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String && allowed.Contains(v.GetString()));

    private static IResult Refused(string error, string description) =>
        Results.Json(new { error, error_description = description }, statusCode: StatusCodes.Status400BadRequest);
}
