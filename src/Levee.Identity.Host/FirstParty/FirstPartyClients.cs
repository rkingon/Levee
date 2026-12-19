using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// Who may ask for a first-party sign-in: a client the owner's Tool registered first-party (the verification grant's permission),
/// and nothing else (no third party's, resource server's, scope's, parent's, platform's or registered client's copy, each of which
/// carries properties of Levee's own). Read from its row as it is now at every step, never OpenIddict's cache, so a Tool's change
/// holds on every replica at once; a confidential client proved by its secret as it's stored now, a public one by the app's
/// attestation of this very request.
/// </summary>
internal sealed partial class FirstPartyClients([FromKeyedServices(IdentitySchema.Login)] NpgsqlDataSource identity, WebClients webs,
    ILogger<FirstPartyClients> log)
{
    /// <summary>The token endpoint's grant redeeming a verification for a sign-in (an extension grant, RFC 6749 §4.5).</summary>
    public const string Grant = "urn:levee:params:oauth:grant-type:verification";

    /// <summary>The challenge endpoint's parameter, and (with <c>_token</c>, which OpenIddict's log redacts) the grant's, carrying an attestation.</summary>
    public const string Attestation = "levee_attestation";

    /// <summary>
    /// A client allowed a first-party sign-in, as one step authenticated it: <see cref="Registration"/> its row's own id, which a
    /// client registered again under the same <c>client_id</c> doesn't share; <see cref="Instance"/> the attested app instance's hash.
    /// </summary>
    public sealed record Asking(string Client, string Registration, bool Confidential, byte[]? Instance);

    /// <summary>What refused a step: answered as the challenge endpoint's JSON, or as the token endpoint's error.</summary>
    public sealed record Refusal(int Status, string Error, string Description)
    {
        /// <summary>
        /// The refusal as the challenge endpoint answers it: a 401 names Basic as the scheme it takes (RFC 9110 §15.5.2), so a
        /// client that waits to be asked sends its credentials then.
        /// </summary>
        public IResult Answered(HttpContext http)
        {
            if (Status == StatusCodes.Status401Unauthorized)
            {
                http.Response.Headers.WWWAuthenticate = "Basic realm=\"Levee\"";
            }
            return Answer(Status, Error, Description);
        }
    }

    /// <summary>
    /// The client asking for <paramref name="step"/>, authenticated against its row as it is now, or what refuses it:
    /// <paramref name="inputs"/> are the step's own, which a public client's evidence must have signed
    /// (<see cref="FirstPartyAttempt.Request"/>).
    /// </summary>
    public async Task<(Asking? Client, Refusal? Refused)> AuthenticateAsync(HttpContext http, string issuer, string? client, string? secret, string? evidence,
        FirstPartyStep step, params string[] inputs)
    {
        if (string.IsNullOrEmpty(client))
        {
            return (null, new(StatusCodes.Status401Unauthorized, Errors.InvalidClient, "The request names its client."));
        }
        var ct = http.RequestAborted;
        string type, registration;
        string? stored;
        string permissions, properties;
        await using (var command = identity.CreateCommand("""
            select "ClientType", "ClientSecret", coalesce("Permissions", '[]'), coalesce("Properties", '{}'), "Id" from identity."OpenIddictApplications"
            where "ClientId" = $1
            """))
        {
            command.Parameters.Add(new() { Value = client });
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                return (null, new(StatusCodes.Status401Unauthorized, Errors.InvalidClient, "The client isn't registered."));
            }
            (type, stored, permissions, properties, registration) = (reader.IsDBNull(0) ? "" : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetString(2), reader.GetString(3), reader.GetString(4));
        }
        byte[]? instance = null;
        var confidential = type == ClientTypes.Confidential;
        if (confidential)
        {
            if (string.IsNullOrEmpty(secret) || stored is not { Length: > 0 }
                || !await webs.VerifyAsync(http, new WebClients.Asked(new FormCollection(null), client, secret,
                    SHA256.HashData(Encoding.UTF8.GetBytes(secret))), stored, ct))
            {
                return (null, Unauthorized);
            }
            if (!FirstParty(permissions, properties))
            {
                return (null, Refused);
            }
        }
        else if (type == ClientTypes.Public)
        {
            if (!string.IsNullOrEmpty(secret))
            {
                return (null, new(StatusCodes.Status401Unauthorized, Errors.InvalidClient, "A public client has no secret."));
            }
            // Registered first-party before its evidence is asked about: never a third party's sent to the app's verifier.
            if (!FirstParty(permissions, properties))
            {
                return (null, Refused);
            }
            if (http.RequestServices.GetService<IFirstPartyAttestation>() is not { } attestation)
            {
                LogUnattestable(log, client);
                return (null, Refused);
            }
            if (string.IsNullOrEmpty(evidence))
            {
                return (null, Refused);
            }
            var attested = await attestation.AttestAsync(new FirstPartyAttempt(client, evidence, step, Request(issuer, step, client, inputs),
                IdentityEndpoints.Canonical(http.Connection.RemoteIpAddress)), ct);
            if (attested.Instance is not { } key)
            {
                return (null, Refused);
            }
            instance = SHA256.HashData(Encoding.UTF8.GetBytes(client + "\n" + key));
        }
        else
        {
            return (null, Unauthorized);
        }
        return (new Asking(client, registration, confidential, instance), null);
    }

    /// <summary>
    /// Registered for the verification grant, and with no properties at all: Levee marks every other kind of client (a third
    /// party's, a resource server, a scope's, a parent's, a platform's) by its properties, and the Tool registers a first-party
    /// one with none, so one carrying any isn't one the Tool registered first-party.
    /// </summary>
    private static bool FirstParty(string permissions, string properties)
    {
        try
        {
            using var granted = JsonDocument.Parse(permissions);
            using var marked = JsonDocument.Parse(properties);
            return granted.RootElement.ValueKind == JsonValueKind.Array
                && granted.RootElement.EnumerateArray().Any(p => p.ValueKind == JsonValueKind.String && p.GetString() == Permissions.Prefixes.GrantType + Grant)
                && marked.RootElement.ValueKind == JsonValueKind.Object && !marked.RootElement.EnumerateObject().Any();
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>What a public client's evidence for <paramref name="step"/> signs (<see cref="FirstPartyAttempt.Request"/>).</summary>
    public static string Request(string issuer, FirstPartyStep step, string client, params string[] inputs) =>
        WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"levee-first-party/1\n{issuer}\n{step.ToString().ToLowerInvariant()}\n{client}\n{string.Join('\n', inputs)}")));

    /// <summary>A value as the request digest names it: base64url SHA-256.</summary>
    public static string Digest(string value) => WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static readonly Refusal Refused =
        new(StatusCodes.Status400BadRequest, Errors.UnauthorizedClient, "The client isn't one this provider signs people in for server-to-server.");

    private static readonly Refusal Unauthorized =
        new(StatusCodes.Status401Unauthorized, Errors.InvalidClient, "The client isn't a confidential one, or its secret is wrong.");

    public static IResult Answer(int status, string error, string description) =>
        Results.Json(new Dictionary<string, string> { [Parameters.Error] = error, [Parameters.ErrorDescription] = description }, statusCode: status);

    [LoggerMessage(LogLevel.Error, "The public client {Client} asked for a first-party sign-in, and the Host registers no IFirstPartyAttestation, so it's refused. "
        + "Fix: services.AddScoped<IFirstPartyAttestation, <YourAttestation>>() in the Host, checking the app's evidence of the request it's asked to attest.")]
    private static partial void LogUnattestable(ILogger logger, string client);
}
