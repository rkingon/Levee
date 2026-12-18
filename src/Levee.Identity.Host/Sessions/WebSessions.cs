using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using OpenIddict.Core;
using OpenIddict.EntityFrameworkCore.Models;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// The sessions a web keeps for its browsers, each under a key of the web's (a hash of its browser's id) as state the web
/// sealed, so nothing here opens one: read, and written only over the version the web read, so a response a browser receives
/// late can't put back what a later one replaced. Every replica of every web over this provider shares them, with nothing
/// of their own configured. Any confidential client reaches its own, and only its own.
/// </summary>
internal sealed class WebSessions([FromKeyedServices(IdentitySchema.Login)] NpgsqlDataSource identity, TimeProvider time)
{
    private readonly NpgsqlDataSource _identity = identity;
    private readonly TimeProvider _time = time;

    /// <summary>As much as a session's ticket takes, several times over: a web's state is never near it.</summary>
    private const int MostState = 256 * 1024;

    /// <summary>
    /// A browser-session record outlives no sign-in's lifetime a web would choose, a day past it for a web whose clock runs ahead
    /// of the provider's: a sign-out's record kept for its tokens to revoke asks for the longest.
    /// </summary>
    private static readonly TimeSpan Longest = TimeSpan.FromDays(401);

    public static async Task<IResult> ReadAsync(HttpContext http, WebSessions sessions, WebClients clients, IHostEnvironment environment)
    {
        var (asked, refused) = await WebClients.ReceiveAsync(http, environment);
        if (asked is null)
        {
            return refused!;
        }
        if (Key(asked.Form) is not { } key)
        {
            return (await clients.AuthenticateAsync(http, asked)).Refused
                ?? Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest, "The session's key is 43 characters of base64url, a SHA-256.");
        }
        var ct = http.RequestAborted;
        // The client's registration and its session in one statement, the session only beside the stored secret this client's was
        // last found to match: warm, that's the read; otherwise the secret is checked against what the statement found, and read
        // again beside it, so a session is never answered beside a registration other than the one just checked.
        var verified = clients.Warm(asked);
        for (var tries = 0; ; tries++)
        {
            string stored;
            // Disposed once, before the secret is checked: Npgsql hands a pooled connection's reader to the next command that takes
            // it, so a reader disposed again after its connection went back would consume another request's.
            await using (var command = sessions._identity.CreateCommand("""
                select a."ClientSecret", s.version, s.state, s.expires_at from identity."OpenIddictApplications" a
                left join identity.levee_web_sessions s on a."ClientSecret" = $3 and s.client_id = a."ClientId" and s.key = $4 and s.expires_at > $5
                where a."ClientId" = $1 and a."ClientType" = $2
                """))
            {
                command.Parameters.Add(new() { Value = asked.Client });
                command.Parameters.Add(new() { Value = ClientTypes.Confidential });
                command.Parameters.Add(new() { Value = (object?)verified ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
                command.Parameters.Add(new() { Value = key });
                command.Parameters.Add(new() { Value = sessions._time.GetUtcNow() });
                await using var reader = await command.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct) || reader.IsDBNull(0) || reader.GetString(0) is not { Length: > 0 } read)
                {
                    return WebClients.Unauthorized();
                }
                if (read == verified)
                {
                    // Expired as the statement waited is none.
                    var live = !reader.IsDBNull(1) && reader.GetFieldValue<DateTimeOffset>(3) > sessions._time.GetUtcNow();
                    return Results.Json(new Dictionary<string, object?>
                    {
                        ["record"] = !live ? null : new Dictionary<string, object>
                        {
                            ["version"] = reader.GetString(1),
                            ["state"] = Convert.ToBase64String(reader.GetFieldValue<byte[]>(2)),
                            ["expires"] = reader.GetFieldValue<DateTimeOffset>(3).ToUnixTimeMilliseconds(),
                        },
                    });
                }
                stored = read;
            }
            // Rotated again between the check and the read: the web asks again.
            if (tries > 0 || !await clients.VerifyAsync(http, asked, stored, ct))
            {
                return WebClients.Unauthorized();
            }
            verified = stored;
        }
    }

    /// <summary>
    /// A web's write, over the version it read or over none; one that signs a session out names the identity token of the ticket
    /// it clears (<c>ends</c>), and that sign-in ends with the write, in its transaction: every token of it refused from then, a
    /// rotation the web never received included, with nothing waiting on the browser or the provider's revocation.
    /// </summary>
    public static async Task<IResult> WriteAsync(HttpContext http, WebSessions sessions, WebClients clients, IHostEnvironment environment, GuestStore guests,
        LeveeIdentityOptions options, IOptionsMonitor<OpenIddict.Server.OpenIddictServerOptions> server)
    {
        var (web, refused) = await clients.AuthenticateAsync(http, environment);
        if (web is null)
        {
            return refused!;
        }
        var form = web.Form;
        var now = sessions._time.GetUtcNow();
        var expected = form["expected"].ToString();
        if (Key(form) is not { } key || Version(form["version"].ToString()) is not { } version || expected.Length > 0 && Version(expected) is null
            || State(form["state"].ToString()) is not { } state
            || !long.TryParse(form["expires"].ToString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ms)
            || DateTimeOffset.FromUnixTimeMilliseconds(Math.Min(ms, DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())) is var expires && (expires <= now || expires > now + Longest))
        {
            return Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest,
                "A write names the session's key, the version it replaces (or none), its own version, its state and when it expires, within 400 days.");
        }
        // The sign-in the write ends, proved by its identity token as the web was issued it: refused unread otherwise.
        GuestMerges.NamedSignIn? ending = null;
        if (form["ends"].ToString() is { Length: > 0 } ends)
        {
            if (await GuestMerges.SignInAsync(server.CurrentValue, ends, GuestMerges.Issuer(http, options), web.Client) is not { } signIn)
            {
                return Answer(StatusCodes.Status400BadRequest, Errors.InvalidGrant, "The identity token doesn't name a sign-in of this web's.");
            }
            ending = signIn;
        }
        // A sign-out the person asked for, of a session the web's first-party sign-in made, which no browser will end at the
        // provider: recorded as signed out with the write that ends it, the app's SignsOut told once it commits, or by the sweep.
        var signedOut = ending is { Kind: Caller.Person or Caller.Staff } named && named.FirstParty == web.Client && form["signed_out"] == "1";
        bool written;
        // Its connection given back before the app is told of a sign-out, which takes one of its own.
        await using (var connection = await sessions._identity.OpenConnectionAsync(http.RequestAborted))
        {
            await using var transaction = await connection.BeginTransactionAsync(http.RequestAborted);
            // Over the version the web read, or over none: an expired record is none, and a version is the web's random choice, so
            // one written before a record expired never matches the one written after.
            await using var command = new NpgsqlCommand(expected.Length == 0
                ? """
                  insert into identity.levee_web_sessions (client_id, key, version, state, expires_at) values ($1, $2, $3, $4, $5)
                  on conflict (client_id, key) do update set version = excluded.version, state = excluded.state, expires_at = excluded.expires_at
                  where identity.levee_web_sessions.expires_at <= $6
                  """
                : """
                  update identity.levee_web_sessions set version = $3, state = $4, expires_at = $5
                  where client_id = $1 and key = $2 and expires_at > $6 and version = $7
                  """, connection, transaction);
            command.Parameters.Add(new() { Value = web.Client });
            command.Parameters.Add(new() { Value = key });
            command.Parameters.Add(new() { Value = version });
            command.Parameters.Add(new() { Value = state });
            command.Parameters.Add(new() { Value = expires });
            command.Parameters.Add(new() { Value = now });
            if (expected.Length > 0)
            {
                command.Parameters.Add(new() { Value = expected });
            }
            written = await command.ExecuteNonQueryAsync(http.RequestAborted) == 1;
            if (written && ending is { } ended)
            {
                await guests.EndSessionAsync(ended.Subject, ended.Session, http.RequestAborted, within: new GuestWrite(connection, transaction));
                if (signedOut)
                {
                    await SessionEnds.RecordSignedOutAsync(connection, transaction, ended.Subject, ended.Session, sessions._time.GetUtcNow(), http.RequestAborted);
                }
            }
            await transaction.CommitAsync(http.RequestAborted);
        }
        if (written && signedOut)
        {
            await http.RequestServices.GetRequiredService<SessionEnds>().SignedOutAsync(ending!.Subject, ending.Session, http.RequestAborted);
        }
        return Results.Json(new Dictionary<string, object> { ["written"] = written });
    }

    /// <summary>Records past their expiry, a day on, so a web whose clock runs behind the provider's still reads its last.</summary>
    public static async Task SweepAsync(NpgsqlConnection connection, DateTimeOffset now, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("delete from identity.levee_web_sessions where expires_at < $1", connection);
        command.Parameters.Add(new() { Value = now.AddDays(-1) });
        await command.ExecuteNonQueryAsync(ct);
    }

    private static string? Key(IFormCollection form) =>
        form["key"].ToString() is { Length: 43 } key && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? key : null;

    private static string? Version(string version) =>
        version is { Length: >= 16 and <= 64 } && version.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? version : null;

    private static byte[]? State(string state)
    {
        if (state.Length == 0 || state.Length > MostState * 4 / 3 + 4)
        {
            return null;
        }
        var bytes = new byte[state.Length];
        return Convert.TryFromBase64String(state, bytes, out var written) ? bytes[..written] : null;
    }

    private static IResult Answer(int status, string error, string description) =>
        Results.Json(new Dictionary<string, string> { [Parameters.Error] = error, [Parameters.ErrorDescription] = description }, statusCode: status);
}

/// <summary>
/// A confidential client authenticated by its secret on every read and write of its sessions, which a web makes on every
/// request it serves. Its registration is read from the database each time, never a cache, so every replica sees a secret
/// rotated or a client removed at once; the costly comparison of the secret is remembered beside the stored value it was
/// compared with, and runs again as soon as that value changes.
/// </summary>
internal sealed class WebClients
{
    private readonly ConcurrentDictionary<string, (string Stored, byte[] Presented)> _verified = new(StringComparer.Ordinal);

    public sealed record Web(IFormCollection Form, string Client);

    /// <summary>A client's request as it came, its secret not yet checked.</summary>
    public sealed record Asked(IFormCollection Form, string Client, string Secret, byte[] Presented);

    /// <summary>The request's client, form and secret, or what refuses it unread.</summary>
    public static async Task<(Asked? Asked, IResult? Refused)> ReceiveAsync(HttpContext http, IHostEnvironment environment)
    {
        http.Response.Headers.CacheControl = "no-store";
        // Credentials in the body: refused unread over a connection anyone between could read, as OpenIddict's own endpoints are.
        if (!http.Request.IsHttps && !environment.IsDevelopment())
        {
            return (null, Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest, "This endpoint is reached over https."));
        }
        if (!http.Request.HasFormContentType)
        {
            return (null, Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest, "The request is a form post."));
        }
        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        var (client, secret) = (form[Parameters.ClientId].ToString(), form[Parameters.ClientSecret].ToString());
        if (client.Length == 0 || secret.Length == 0)
        {
            return (null, Unauthorized());
        }
        return (new(form, client, secret, SHA256.HashData(Encoding.UTF8.GetBytes(secret))), null);
    }

    /// <summary>The client and its form, or what refuses it.</summary>
    public async Task<(Web? Web, IResult? Refused)> AuthenticateAsync(HttpContext http, IHostEnvironment environment)
    {
        var (asked, refused) = await ReceiveAsync(http, environment);
        return asked is null ? (null, refused) : await AuthenticateAsync(http, asked);
    }

    public async Task<(Web? Web, IResult? Refused)> AuthenticateAsync(HttpContext http, Asked asked)
    {
        await using var command = http.RequestServices.GetRequiredKeyedService<NpgsqlDataSource>(IdentitySchema.Login).CreateCommand(
            "select \"ClientSecret\" from identity.\"OpenIddictApplications\" where \"ClientId\" = $1 and \"ClientType\" = $2");
        command.Parameters.Add(new() { Value = asked.Client });
        command.Parameters.Add(new() { Value = ClientTypes.Confidential });
        return await command.ExecuteScalarAsync(http.RequestAborted) is string { Length: > 0 } stored && await VerifyAsync(http, asked, stored, http.RequestAborted)
            ? (new(asked.Form, asked.Client), null)
            : (null, Unauthorized());
    }

    /// <summary>The stored value this client's secret was last found to match, where the request presents that secret again.</summary>
    public string? Warm(Asked asked) =>
        _verified.TryGetValue(asked.Client, out var known) && CryptographicOperations.FixedTimeEquals(known.Presented, asked.Presented) ? known.Stored : null;

    /// <summary>Whether the request's secret matches <paramref name="stored"/>, the client's as just read.</summary>
    public async Task<bool> VerifyAsync(HttpContext http, Asked asked, string stored, CancellationToken ct)
    {
        if (_verified.TryGetValue(asked.Client, out var known) && known.Stored == stored && CryptographicOperations.FixedTimeEquals(known.Presented, asked.Presented))
        {
            return true;
        }
        if (!await http.RequestServices.GetRequiredService<SecretComparison>().MatchesAsync(asked.Secret, stored, ct))
        {
            return false;
        }
        _verified[asked.Client] = (stored, asked.Presented);
        return true;
    }

    public static IResult Unauthorized() => Answer(StatusCodes.Status401Unauthorized, Errors.InvalidClient, "The client isn't a confidential one, or its secret is wrong.");

    private static IResult Answer(int status, string error, string description) =>
        Results.Json(new Dictionary<string, string> { [Parameters.Error] = error, [Parameters.ErrorDescription] = description }, statusCode: status);
}

/// <summary>OpenIddict's own comparison of a secret with its stored hash, given the stored value read fresh.</summary>
internal sealed class SecretComparison(IOpenIddictApplicationCache<OpenIddictEntityFrameworkCoreApplication> cache,
    ILogger<OpenIddictApplicationManager<OpenIddictEntityFrameworkCoreApplication>> logger, IOptionsMonitor<OpenIddictCoreOptions> options,
    IOpenIddictApplicationStore<OpenIddictEntityFrameworkCoreApplication> store)
    : OpenIddictApplicationManager<OpenIddictEntityFrameworkCoreApplication>(cache, logger, options, store)
{
    public ValueTask<bool> MatchesAsync(string secret, string stored, CancellationToken ct) => ValidateClientSecretAsync(secret, stored, ct);
}
