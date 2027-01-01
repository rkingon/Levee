using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenIddict.Server;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// The challenge endpoint a first-party client's server reaches with no browser (after draft-ietf-oauth-first-party-apps'
/// authorization challenge endpoint, adapted): <c>login_hint</c> sends a code to the address and answers the challenge's
/// <c>auth_session</c>; <c>auth_session</c> and <c>code</c> check it and answer a verification of the address, signed for the
/// client. Neither makes an account or signs anyone in: a verification is redeemed for that at the token endpoint
/// (<see cref="FirstPartyClients.Grant"/>).
/// </summary>
internal static class FirstPartyEndpoints
{
    public static async Task<IResult> ChallengeAsync(HttpContext http, SignInMethods methods, FirstPartyClients clients, SignInChallengeStore challenges,
        CodeDeliveries deliveries, AddressRoutes routes, Accounts accounts, LeveeIdentityOptions options,
        IHostEnvironment environment, IOptionsMonitor<OpenIddictServerOptions> server)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!methods.Codes)
        {
            return Results.NotFound();
        }
        if (!http.Request.IsHttps && !environment.IsDevelopment())
        {
            return FirstPartyClients.Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest, "This endpoint is reached over https.");
        }
        if (!http.Request.HasFormContentType)
        {
            return FirstPartyClients.Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest, "The request is a form post.");
        }
        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        if (form.Any(f => f.Value.Count > 1))
        {
            return FirstPartyClients.Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest, "Each parameter is sent once.");
        }
        var issuer = GuestMerges.Issuer(http, options);
        var (client, secret, evidence) = (form[Parameters.ClientId].ToString(), form[Parameters.ClientSecret].ToString(), form[FirstPartyClients.Attestation].ToString());
        // A client's credentials by HTTP Basic (client_secret_basic), as the token endpoint takes them, or in the body: one way.
        if (http.Request.Headers.Authorization.ToString() is { Length: > 0 } authorization)
        {
            if (Basic(authorization) is not var (id, basicSecret))
            {
                return FirstPartyClients.Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest,
                    "The Authorization header isn't Basic credentials that can be read: client_id:client_secret, each form-urlencoded, in base64.");
            }
            if (form.ContainsKey(Parameters.ClientSecret) || form.ContainsKey(Parameters.ClientId) && client != id)
            {
                return FirstPartyClients.Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest,
                    "The client's credentials are sent once: by HTTP Basic, or as client_id and client_secret in the body.");
            }
            (client, secret) = (id, basicSecret);
        }
        if (form.ContainsKey("auth_session"))
        {
            return await VerifyAsync(http, form, issuer, client, secret, evidence, methods, clients, challenges, deliveries, routes, accounts, server.CurrentValue);
        }
        if (form.ContainsKey(Parameters.LoginHint))
        {
            return await SendAsync(http, form, issuer, client, secret, evidence, methods, clients, challenges, deliveries, routes);
        }
        return FirstPartyClients.Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest, "The request names an address to send a code to (login_hint), or a challenge and its code (auth_session, code).");
    }

    private static async Task<IResult> SendAsync(HttpContext http, IFormCollection form, string issuer, string client, string secret, string evidence,
        SignInMethods methods, FirstPartyClients clients, SignInChallengeStore challenges, CodeDeliveries deliveries, AddressRoutes routes)
    {
        var ct = http.RequestAborted;
        var hint = form[Parameters.LoginHint].ToString();
        var (asking, refused) = await clients.AuthenticateAsync(http, issuer, client, secret, evidence, FirstPartyStep.Send, hint);
        if (asking is null)
        {
            return refused!.Answered(http);
        }
        if (Addresses.Classify(hint) is not var (channel, address) || (channel == CodeChannel.Email ? methods.Email : methods.Sms) is null)
        {
            return FirstPartyClients.Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest,
                "login_hint is an email or a phone number (+ and 8 to 15 digits) of a kind the provider sends codes to.");
        }
        // The visitor's address a confidential web alone may name, as its guest grant does: anyone else is counted by its own.
        var visitor = IdentityEndpoints.Visitor(http);
        if (form[IdentityEndpoints.AddressParameter].ToString() is { Length: > 0 } asserted)
        {
            if (!asking.Confidential)
            {
                return FirstPartyClients.Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest, "Only a web's server names its visitor's address.");
            }
            if (!System.Net.IPAddress.TryParse(asserted, out var named) || asserted.Contains('/', StringComparison.Ordinal))
            {
                return FirstPartyClients.Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest, "The visitor's address isn't one IP address.");
            }
            visitor = IdentityEndpoints.Canonical(named)!.ToString();
        }
        switch (await routes.AskAsync(channel, address, ct))
        {
            case AddressRoute.To:
                return RedirectToWeb();
            case AddressRoute.Unavailable:
                return Unavailable("Whether this address signs in here couldn't be read just now; try again.");
        }
        var (started, wait, issued) = await challenges.StartAsync(asking, visitor ?? "unknown", channel, address,
            methods.CodesPerClientPerHour, methods.CodesPerAddressPerHour, methods.CodesPerClientPerHour, ct, methods.Vendors(channel));
        if (started is null)
        {
            http.Response.Headers.RetryAfter = ((long)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return FirstPartyClients.Answer(StatusCodes.Status429TooManyRequests, "slow_down", "Too many codes asked for from this address this hour; try again later.");
        }
        if (issued is not null)
        {
            await deliveries.SendAsync(channel, issued, ct);
        }
        return Results.Json(new Dictionary<string, object>
        {
            ["auth_session"] = started.Session,
            // The code's lifetime, never the time left: a send the caps held back takes none of a delivery's or an issue's time.
            ["expires_in"] = Seconds(SignInCodeStore.Lifetime),
            ["levee_address"] = address,
            ["levee_channel"] = Verifications.ChannelName(channel),
            ["levee_codes_per_hour"] = methods.CodesPerAddressPerHour,
        });
    }

    private static async Task<IResult> VerifyAsync(HttpContext http, IFormCollection form, string issuer, string client, string secret, string evidence,
        SignInMethods methods, FirstPartyClients clients, SignInChallengeStore challenges, CodeDeliveries deliveries, AddressRoutes routes, Accounts accounts,
        OpenIddictServerOptions server)
    {
        var ct = http.RequestAborted;
        var (session, code) = (form["auth_session"].ToString(), form["code"].ToString());
        var (asking, refused) = await clients.AuthenticateAsync(http, issuer, client, secret, evidence, FirstPartyStep.Verify, FirstPartyClients.Digest(session), code);
        if (asking is null)
        {
            return refused!.Answered(http);
        }
        if (!SignInChallengeStore.WellFormed(session) || await challenges.FindAsync(asking, session, ct) is not { } challenge
            || (challenge.Channel == CodeChannel.Email ? methods.Email : methods.Sms) is null)
        {
            return FirstPartyClients.Answer(StatusCodes.Status400BadRequest, "invalid_session", "The challenge isn't one of this client's.");
        }
        // A code sent before its address was routed proves nothing, and isn't spent; one the route can't be read for waits for it.
        switch (await routes.AskAsync(challenge.Channel, challenge.Address, ct))
        {
            case AddressRoute.To:
                return RedirectToWeb();
            case AddressRoute.Unavailable:
                return Unavailable("The code can't be checked just now; try it again in a minute.");
        }
        // One no code could be is a try all the same, held to the challenge's state and tries as any wrong one is, and compared
        // with nothing: never a guess at the account's code.
        // A wrong guess at a live code counts against the account holding the address, read only then, in the try's own
        // transaction, as the Code page counts one; nothing in the answer says whether one does.
        Task<FailedGuess?> GuessedAt(Npgsql.NpgsqlConnection connection, Npgsql.NpgsqlTransaction transaction, CancellationToken token) =>
            accounts.GuessedAtAsync(connection, transaction, challenge.Channel, challenge.Address, token);
        AddressRoute? after = null;
        var verified = methods.Delivery(challenge.Channel) is SignInMethods.VendorCodes vendors
            ? await challenges.VerifyAsync(challenge,
                async reference => SignInCodeStore.TypedForVendor(code) is { } typed ? await deliveries.JudgeAsync(vendors, challenge.Address, reference, typed) : null,
                async () => (after = await routes.AskAsync(challenge.Channel, challenge.Address, CancellationToken.None)) is AddressRoute.None, GuessedAt, ct)
            : await challenges.VerifyAsync(challenge, SignInCodeStore.Typed(code) ? code : null, GuessedAt, ct);
        switch (verified.Outcome)
        {
            case Verified.Yes:
                return Results.Json(new Dictionary<string, object>
                {
                    ["verification"] = Verifications.Issue(server, issuer, asking.Client, challenge.Id, challenge.Channel, challenge.Address, verified.At, verified.Until),
                    ["expires_in"] = Seconds(verified.Until - verified.At),
                    ["levee_address"] = challenge.Address,
                    ["levee_channel"] = Verifications.ChannelName(challenge.Channel),
                    ["levee_verified_at"] = verified.At.ToUnixTimeSeconds(),
                });
            // Routed while its vendor was asked, and the vendor said right: its holder is told where to go.
            case Verified.Wrong when after is AddressRoute.To:
                return RedirectToWeb();
            case Verified.Wrong when after is AddressRoute.Unavailable:
                return Unavailable("Whether this address signs in here couldn't be read just now; send a new code.");
            case Verified.Wrong:
                return InvalidCode();
            case Verified.Exhausted:
                return FirstPartyClients.Answer(StatusCodes.Status429TooManyRequests, "too_many_attempts", "This code's tries are spent; send a new one.");
            case Verified.Expired:
                return FirstPartyClients.Answer(StatusCodes.Status400BadRequest, "expired_code", "No code is live for this challenge; send a new one.");
            default:
                return FirstPartyClients.Answer(StatusCodes.Status400BadRequest, "invalid_session", "The challenge isn't one of this client's.");
        }
    }

    /// <summary>RFC 6749 §2.3.1's Basic credentials: <c>client_id:client_secret</c>, each form-urlencoded; null where it isn't that.</summary>
    private static (string Client, string Secret)? Basic(string authorization)
    {
        if (!authorization.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        try
        {
            var decoded = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(authorization["Basic ".Length..].Trim()));
            return decoded.IndexOf(':', StringComparison.Ordinal) is var colon and > 0
                ? (Uri.UnescapeDataString(decoded[..colon].Replace('+', ' ')), Uri.UnescapeDataString(decoded[(colon + 1)..].Replace('+', ' ')))
                : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static IResult InvalidCode() => FirstPartyClients.Answer(StatusCodes.Status400BadRequest, "invalid_code", "The code wasn't confirmed.");

    /// <summary>The draft's answer for an address only the provider's pages sign in (routed to its external login).</summary>
    public static IResult RedirectToWeb() =>
        FirstPartyClients.Answer(StatusCodes.Status403Forbidden, "redirect_to_web", "This address signs in at the provider: send the browser there.");

    private static IResult Unavailable(string description) =>
        FirstPartyClients.Answer(StatusCodes.Status503ServiceUnavailable, Errors.TemporarilyUnavailable, description);

    private static long Seconds(TimeSpan span) => Math.Max(0, (long)Math.Floor(span.TotalSeconds));
}
