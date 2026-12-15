using System.Text.Json;

namespace Levee.Client;

/// <summary>
/// What a device shows the person signing it in: <see cref="UserCode"/> to enter at <see cref="VerificationUri"/> (or
/// <see cref="VerificationUriComplete"/>, the code in it, for a link or a QR code), before <see cref="Expires"/>.
/// <see cref="DeviceCode"/> is the device's own, never shown: what it polls with.
/// </summary>
public sealed record DeviceAuthorization(string DeviceCode, string UserCode, Uri VerificationUri, Uri? VerificationUriComplete, DateTimeOffset Expires,
    TimeSpan Interval);

/// <summary>The person's tokens, once they approved the device: <see cref="AccessToken"/> its bearer until <see cref="Expires"/>, <see cref="RefreshToken"/> its next.</summary>
public sealed record DeviceTokens(string AccessToken, string? RefreshToken, DateTimeOffset Expires);

/// <summary>
/// A device's side of signing a person in by the device authorization grant (RFC 8628), against the Host's provider:
/// <see cref="StartAsync"/> asks for a code to show, <see cref="WaitAsync"/> polls until the person answers it, and
/// <see cref="RefreshAsync"/> keeps the token going. Its provider is the Host's address, under the path it's mounted at if it
/// is, where its discovery names the endpoints it asks; <c>clientId</c> the device client the Tool registered
/// (<c>DeviceClientAsync</c>). It asks for <see cref="Scope"/>, a refresh token; the access token is the person's, sent as
/// the bearer of a <see cref="LeveeClient"/>. It follows no redirect: what it sends carries the person's refresh token, and
/// goes to the provider's own endpoints alone.
/// </summary>
[Brief("Another service, a CLI or a web calling the platform",
    Shape = "using var device = new LeveeDeviceSignIn(new Uri(\"https://<your-host>/\"), \"<your-device-client>\"): StartAsync, show UserCode and VerificationUri, WaitAsync for the person's tokens, RefreshAsync before they expire.",
    Index = "`LeveeDeviceSignIn` on a device",
    Doc = "docs/sign-in.md#A device")]
public sealed class LeveeDeviceSignIn : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _clientId;
    private readonly HttpMessageHandler? _own;

    /// <summary>
    /// The device's side against the provider at <paramref name="provider"/> (its mount included), as
    /// <paramref name="clientId"/>; over <paramref name="transport"/> where the device has a handler of its own (a proxy's,
    /// a test's), which may follow no redirect, else over one of its own that follows none.
    /// </summary>
    public LeveeDeviceSignIn(Uri provider, string clientId, HttpMessageHandler? transport = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        if (transport is not null && Follows(transport))
        {
            throw new ArgumentException("The transport follows redirects, and a device's refresh token would go wherever one sent it. "
                + "Fix: a handler that follows none, new SocketsHttpHandler { AllowAutoRedirect = false } (or HttpClientHandler's), or none and the device makes its own.",
                nameof(transport));
        }
        _own = transport is null ? new SocketsHttpHandler { AllowAutoRedirect = false } : null;
        _http = new HttpClient(transport ?? _own!, disposeHandler: false) { BaseAddress = provider };
        _clientId = clientId;
    }

    public void Dispose()
    {
        _http.Dispose();
        _own?.Dispose();
    }

    // The handler that sends, under any that only pass a request on: one of .NET's own says whether it follows redirects.
    private static bool Follows(HttpMessageHandler transport)
    {
        var handler = transport;
        while (handler is DelegatingHandler { InnerHandler: { } inner })
        {
            handler = inner;
        }
        return handler switch
        {
            SocketsHttpHandler sockets => sockets.AllowAutoRedirect,
            HttpClientHandler client => client.AllowAutoRedirect,
            _ => false,
        };
    }

    /// <summary>What a device asks for: <c>offline_access</c>, a refresh token, so it stays signed in until it's revoked.</summary>
    public const string Scope = "offline_access";

    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan SlowDown = TimeSpan.FromSeconds(5);

    /// <summary>The clock its polling waits by.</summary>
    internal TimeProvider Time { get; init; } = TimeProvider.System;

    private (string Device, string Token)? _endpoints;

    /// <summary>A code for the person to approve, from the provider's device authorization endpoint.</summary>
    public async Task<Result<DeviceAuthorization>> StartAsync(CancellationToken ct = default)
    {
        var (answer, failure) = await PostAsync(e => e.Device, [new("client_id", _clientId), new("scope", Scope)], ct);
        if (answer is not { } body)
        {
            return failure!;
        }
        if (!Text(body, "device_code", out var device) || !Text(body, "user_code", out var user) || !Text(body, "verification_uri", out var verification)
            || !Uri.TryCreate(verification, UriKind.Absolute, out var verificationUri) || Seconds(body, "expires_in") is not { } seconds)
        {
            return Refusal(body) ?? Unreachable("The device authorization endpoint answered no device code.");
        }
        Uri? complete = Text(body, "verification_uri_complete", out var full) && Uri.TryCreate(full, UriKind.Absolute, out var c) ? c : null;
        var interval = Seconds(body, "interval") is { } s && s > 0 ? TimeSpan.FromSeconds(s) : DefaultInterval;
        return new DeviceAuthorization(device, user, verificationUri, complete, Time.GetUtcNow().AddSeconds(seconds), interval);
    }

    /// <summary>
    /// Polls the token endpoint at the code's interval until the person approves the device (its tokens), denies it
    /// (<see cref="LeveeErrors.DeviceDenied"/>) or the code expires (<see cref="LeveeErrors.DeviceExpired"/>): slower each
    /// time the provider asks it to, and twice as slow after a poll that didn't reach it. The caller's cancellation is thrown.
    /// </summary>
    public async Task<Result<DeviceTokens>> WaitAsync(DeviceAuthorization authorization, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        var interval = authorization.Interval > TimeSpan.Zero ? authorization.Interval : DefaultInterval;
        while (true)
        {
            var left = authorization.Expires - Time.GetUtcNow();
            if (left <= TimeSpan.Zero)
            {
                return Error.Of(ErrorKind.Unauthenticated, LeveeErrors.DeviceExpired, "The code expired before the person answered it; start again.");
            }
            // Never waiting past the code's expiry, however slow the polling has become.
            await Task.Delay(interval < left ? interval : left, Time, ct);
            if (Time.GetUtcNow() >= authorization.Expires)
            {
                return Error.Of(ErrorKind.Unauthenticated, LeveeErrors.DeviceExpired, "The code expired before the person answered it; start again.");
            }
            var (answer, _) = await PostAsync(e => e.Token,
                [new("grant_type", "urn:ietf:params:oauth:grant-type:device_code"), new("device_code", authorization.DeviceCode), new("client_id", _clientId)], ct);
            if (answer is not { } body)
            {
                interval *= 2;
                continue;
            }
            switch (Text(body, "error", out var error) ? error : null)
            {
                case null:
                    return Tokens(body);
                case "authorization_pending":
                    continue;
                case "slow_down":
                    interval += SlowDown;
                    continue;
                case "access_denied":
                    return Error.Of(ErrorKind.Forbidden, LeveeErrors.DeviceDenied, "The person denied the device.");
                case "expired_token":
                    return Error.Of(ErrorKind.Unauthenticated, LeveeErrors.DeviceExpired, "The code expired before the person answered it; start again.");
                default:
                    return Refusal(body)!;
            }
        }
    }

    /// <summary>The person's next tokens from <paramref name="refreshToken"/>; one revoked or expired is <see cref="LeveeErrors.Unauthenticated"/>: sign in again.</summary>
    public async Task<Result<DeviceTokens>> RefreshAsync(string refreshToken, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);
        var (answer, failure) = await PostAsync(e => e.Token,
            [new("grant_type", "refresh_token"), new("refresh_token", refreshToken), new("client_id", _clientId)], ct);
        return answer is not { } body ? failure! : Text(body, "error", out _) ? Refusal(body)! : Tokens(body);
    }

    private Result<DeviceTokens> Tokens(JsonElement body) =>
        Text(body, "access_token", out var access)
            ? new DeviceTokens(access, Text(body, "refresh_token", out var refresh) ? refresh : null,
                Time.GetUtcNow().AddSeconds(Seconds(body, "expires_in") ?? 0))
            : Unreachable("The token endpoint answered no access token.");

    // The provider's answer as JSON, or why it couldn't be had: the caller's cancellation thrown, anything else unreachable.
    private async Task<(JsonElement? Answer, Error? Failure)> PostAsync(Func<(string Device, string Token), string> which, KeyValuePair<string, string>[] form,
        CancellationToken ct)
    {
        var endpoint = "the provider's discovery";
        try
        {
            if ((_endpoints ??= await DiscoverAsync(ct)) is not { } endpoints)
            {
                return (null, Unreachable("The provider's discovery names another issuer than the client's address, or no device authorization or token endpoint of its own."));
            }
            endpoint = which(endpoints);
            using var response = await _http.PostAsync(endpoint, new FormUrlEncodedContent(form), ct);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                return (null, Unreachable($"{endpoint} answered a redirect, which a device follows nowhere."));
            }
            if ((int)response.StatusCode >= 500)
            {
                return (null, Unreachable($"{endpoint} answered {(int)response.StatusCode}."));
            }
            var body = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(ct));
            return body.ValueKind == JsonValueKind.Object ? (body, null) : (null, Unreachable($"{endpoint} answered no JSON object."));
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            return (null, Unreachable($"{endpoint} couldn't be reached: {e.Message}"));
        }
    }

    // Wherever the Host put them (its o.Paths) and under whatever it's mounted at, as its discovery names them.
    private async Task<(string Device, string Token)?> DiscoverAsync(CancellationToken ct)
    {
        using var response = await _http.GetAsync(Mount.At(_http, ".well-known/openid-configuration"), ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"answered {(int)response.StatusCode}");
        }
        var body = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(ct));
        // The issuer the client was pointed at, and endpoints beneath it: another issuer's document, or endpoints of another
        // mount on the same origin, is never sent a device's refresh token.
        return body.ValueKind == JsonValueKind.Object && Text(body, "issuer", out var issuer) && Same(issuer)
            && Text(body, "device_authorization_endpoint", out var device) && Beneath(device) && Text(body, "token_endpoint", out var token) && Beneath(token)
            ? (device, token)
            : null;
    }

    // The client is given the provider's address, not its issuer: the issuer is that address as discovery was asked under it,
    // with or without the slash asking added, and nothing else.
    private bool Same(string issuer) =>
        _http.BaseAddress is { } address && string.Equals(issuer.EndsWith('/') ? issuer : issuer + "/", Mount.Directory(address).AbsoluteUri, StringComparison.Ordinal);

    // Beneath the provider's own mount: a sibling's endpoint on the same origin is never asked. Where a request goes after a
    // redirect is the caller's HttpClient's to follow or not.
    private bool Beneath(string endpoint) =>
        _http.BaseAddress is { } address && Uri.TryCreate(endpoint, UriKind.Absolute, out var at) && Mount.Beneath(at, Mount.Directory(address));

    private static Error? Refusal(JsonElement body) =>
        Text(body, "error", out var error)
            ? Error.Of(ErrorKind.Unauthenticated, LeveeErrors.Unauthenticated, Text(body, "error_description", out var why) ? $"{error}: {why}" : error)
            : null;

    private static Error Unreachable(string why) => Error.Of(ErrorKind.Unavailable, LeveeErrors.Unreachable, why);

    private static int? Seconds(JsonElement body, string name) =>
        body.TryGetProperty(name, out var found) && found.ValueKind == JsonValueKind.Number && found.TryGetInt32(out var seconds) ? seconds : null;

    private static bool Text(JsonElement body, string name, out string value)
    {
        value = body.TryGetProperty(name, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString()! : "";
        return value.Length > 0;
    }
}
