using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static OpenIddict.Server.OpenIddictServerEvents;

namespace Levee.Identity;

/// <summary>
/// The transport a client's metadata document is fetched over: Levee's guarded one, each connection made to an address the
/// guard vetted as it connected, never loopback. A test puts a faked wire here, judged by the same guard.
/// </summary>
internal sealed class ClientMetadataWire(Func<HttpMessageHandler> handler)
{
    public HttpMessageHandler Handler { get; } = handler();
}

/// <summary>
/// A client known by its metadata document (draft-ietf-oauth-client-id-metadata-document): an <c>https</c> client id is
/// fetched, through the same checks as a tenant's endpoint, and kept as a public client with exactly the redirect URIs it
/// names, while it's fresh. A row the Tool made, or a registration, is never a document's to take.
/// </summary>
internal sealed class ClientMetadataDocuments(ClientMetadataWire wire, ThirdPartyStore store, ThirdPartyResources resources, LeveeIdentityOptions options,
    IOpenIddictApplicationManager applications, TimeProvider time)
{
    private const int Largest = 5 * 1024;
    private static readonly TimeSpan Shortest = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Longest = TimeSpan.FromHours(24);
    private static readonly SemaphoreSlim InFlight = new(4);

    /// <summary>Why <paramref name="clientId"/> isn't a client this request may use; null when its application stands, fresh.</summary>
    public async Task<(string Error, string Description)?> ResolveAsync(string clientId, CancellationToken ct)
    {
        if (Syntax(clientId) is { } why)
        {
            return (Errors.InvalidRequest, $"The client id isn't a metadata document's URL: {why}.");
        }
        var existing = await applications.FindByClientIdAsync(clientId, ct);
        if (existing is not null && ThirdParty.Kind(await applications.GetPropertiesAsync(existing, ct)) != ThirdParty.Metadata)
        {
            return (Errors.InvalidClient, "The client id is another client's.");
        }
        if (existing is not null && await store.FreshUntilAsync(clientId, ct) is { } until && until > time.GetUtcNow())
        {
            return null;
        }
        if (!await InFlight.WaitAsync(TimeSpan.FromSeconds(10), ct))
        {
            return (Errors.TemporarilyUnavailable, "Too many clients' documents are being read; try again.");
        }
        Document? document;
        TimeSpan fresh;
        try
        {
            (document, fresh, why) = await FetchAsync(clientId, ct);
        }
        finally
        {
            InFlight.Release();
        }
        if (document is null)
        {
            return (Errors.InvalidClient, $"The client's metadata document can't be used: {why}.");
        }
        var freshUntil = time.GetUtcNow() + fresh;
        if (existing is null && !await store.StartAsync(clientId, ThirdParty.Metadata, address: null, options.ThirdParty!.MetadataClientsPerHour, freshUntil, ct))
        {
            return (Errors.TemporarilyUnavailable, "Too many new clients this hour; try again later.");
        }
        var descriptor = Describe(clientId, document);
        try
        {
            if (existing is null)
            {
                await applications.CreateAsync(descriptor, ct);
            }
            else
            {
                await applications.UpdateAsync(existing, descriptor, ct);
            }
        }
        catch (Exception e) when (existing is null && e is OpenIddictExceptions.ConcurrencyException or Microsoft.EntityFrameworkCore.DbUpdateException)
        {
            // Made at the same moment by another request: only stands if it's a document's too.
            if (await applications.FindByClientIdAsync(clientId, ct) is not { } made
                || ThirdParty.Kind(await applications.GetPropertiesAsync(made, ct)) != ThirdParty.Metadata)
            {
                return (Errors.InvalidClient, "The client id is another client's.");
            }
        }
        await store.FetchedAsync(clientId, freshUntil, ct);
        return null;
    }

    /// <summary>What a metadata client may do: the authorization code flow with PKCE, refresh tokens, revoking; the resources and words marked.</summary>
    public OpenIddictApplicationDescriptor Describe(string clientId, Document document, string kind = ThirdParty.Metadata)
    {
        var client = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId, DisplayName = document.Name, ClientType = ClientTypes.Public, ConsentType = ConsentTypes.Explicit,
        };
        foreach (var redirect in document.Redirects)
        {
            client.RedirectUris.Add(redirect);
        }
        client.Permissions.UnionWith([
            Permissions.Endpoints.Authorization, Permissions.Endpoints.Token, Permissions.Endpoints.Revocation,
            Permissions.GrantTypes.AuthorizationCode, Permissions.GrantTypes.RefreshToken, Permissions.ResponseTypes.Code,
            Permissions.Prefixes.Scope + Scopes.OfflineAccess,
        ]);
        client.Permissions.UnionWith(resources.Words.Select(w => Permissions.Prefixes.Scope + w));
        client.Permissions.UnionWith(resources.All.Select(r => Permissions.Prefixes.Resource + r.Id));
        client.Requirements.Add(Requirements.Features.ProofKeyForCodeExchange);
        client.Properties[ThirdParty.Property] = JsonSerializer.SerializeToElement(kind);
        return client;
    }

    /// <summary>A client's metadata, as the provider keeps it: its name and the redirect URIs it names.</summary>
    internal sealed record Document(string Name, Uri[] Redirects);

    /// <summary>Why <paramref name="id"/>, as it was sent, isn't a metadata document's URL; null when it is.</summary>
    public static string? Syntax(string id)
    {
        if (id.Length > ClientIds.Longest)
        {
            return $"it's longer than {ClientIds.Longest} characters";
        }
        if (!ClientIds.Readable(id))
        {
            return "it holds a control, format, space or unassigned character";
        }
        if (!id.StartsWith("https://", StringComparison.Ordinal) || !Uri.TryCreate(id, UriKind.Absolute, out var uri))
        {
            return "it isn't an https URL";
        }
        var path = id[(id.IndexOf('/', "https://".Length) is var slash and >= 0 ? slash : id.Length)..];
        return id.Contains('#', StringComparison.Ordinal) ? "it has a fragment"
            : id.Contains('?', StringComparison.Ordinal) ? "it has a query"
            : uri.UserInfo.Length > 0 || id["https://".Length..].Split('/')[0].Contains('@', StringComparison.Ordinal) ? "it names a user"
            : path.Length <= 1 ? "it has no path"
            : path.Split('/').Any(s => s is "." or ".." || s.Equals("%2e", StringComparison.OrdinalIgnoreCase) || s.Equals("%2e%2e", StringComparison.OrdinalIgnoreCase))
                ? "its path has a dot segment"
            : null;
    }

    // One GET, the answer read no further than the limit whatever it says its length is: no redirect, no cookie, no proxy; the
    // connection only to an address the guard vetted.
    private async Task<(Document? Document, TimeSpan Fresh, string? Why)> FetchAsync(string clientId, CancellationToken ct)
    {
        using var http = new HttpClient(wire.Handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Get, clientId);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        // One deadline for the headers and the body both: a host that answers its headers and then stalls holds no slot past it.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        HttpResponseMessage? response = null;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return (null, default, $"it answered {(int)response.StatusCode}");
            }
            await using var body = await response.Content.ReadAsStreamAsync(deadline.Token);
            var buffer = new byte[Largest + 1];
            var read = 0;
            while (read < buffer.Length && await body.ReadAsync(buffer.AsMemory(read), deadline.Token) is var n and > 0)
            {
                read += n;
            }
            if (read > Largest)
            {
                return (null, default, $"it's larger than {Largest} bytes");
            }
            var age = response.Headers.CacheControl?.MaxAge ?? TimeSpan.FromHours(1);
            var fresh = age < Shortest ? Shortest : age > Longest ? Longest : age;
            var (document, why) = Read(clientId, buffer.AsSpan(0, read));
            return (document, fresh, why);
        }
        catch (Exception e) when (DestinationRefusedException.In(e) is { } refused)
        {
            return (null, default, $"its host resolved to an address that's {refused.Why}"
                + (refused.Why == "loopback" ? ". Fix: in Development, with the issuer on this machine, take documents from it: o.ThirdPartyClients(localhost: true)" : ""));
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return (null, default, "it couldn't be fetched within ten seconds");
        }
        finally
        {
            response?.Dispose();
        }
    }

    /// <summary>The document's client, or why it isn't one the provider takes.</summary>
    internal static (Document? Document, string? Why) Read(string clientId, ReadOnlySpan<byte> json)
    {
        JsonElement root;
        try
        {
            using var parsed = JsonDocument.Parse(json.ToArray());
            root = parsed.RootElement.Clone();
        }
        catch (JsonException)
        {
            return (null, "it isn't JSON");
        }
        if (root.ValueKind != JsonValueKind.Object)
        {
            return (null, "it isn't a JSON object");
        }
        if (Text(root, "client_id") != clientId)
        {
            return (null, "its client_id isn't its own URL");
        }
        if (Text(root, "client_name") is not { Length: > 0 and <= 100 } name)
        {
            return (null, "it has no client_name of 100 characters or fewer");
        }
        if (root.TryGetProperty("client_secret", out _))
        {
            return (null, "it holds a secret");
        }
        if (Public(root) is { } secret)
        {
            return (null, secret);
        }
        return Redirects(root) is ({ } redirects, null) ? (new Document(name, redirects), null) : (null, Redirects(root).Why);
    }

    /// <summary>Why the client isn't one that authenticates with nothing but PKCE; null when it is.</summary>
    internal static string? Public(JsonElement root)
    {
        // The list of what it can use comes first: one that can use none is a public client here, whatever it prefers.
        if (root.TryGetProperty("token_endpoint_auth_methods_supported", out var supported) && supported.ValueKind == JsonValueKind.Array)
        {
            return supported.EnumerateArray().Any(m => m.ValueKind == JsonValueKind.String && m.GetString() == ClientAuthenticationMethods.None)
                ? null
                : "it can't authenticate with none, PKCE alone";
        }
        return Text(root, "token_endpoint_auth_method") is null or ClientAuthenticationMethods.None ? null : "it authenticates with a secret or a key, not none";
    }

    /// <summary>The redirect URIs a client names: each https, or http on a loopback address, never with a fragment.</summary>
    internal static (Uri[]? Redirects, string? Why) Redirects(JsonElement root)
    {
        if (!root.TryGetProperty("redirect_uris", out var listed) || listed.ValueKind != JsonValueKind.Array
            || listed.GetArrayLength() is 0 or > 5)
        {
            return (null, "it names no redirect_uris, or more than 5");
        }
        List<Uri> redirects = [];
        foreach (var each in listed.EnumerateArray())
        {
            if (each.ValueKind != JsonValueKind.String || !Uri.TryCreate(each.GetString(), UriKind.Absolute, out var uri) || uri.Fragment.Length > 0
                || !(uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && (uri.IsLoopback || uri.Host == "localhost")))
            {
                return (null, "a redirect URI isn't https, or http on loopback");
            }
            redirects.Add(uri);
        }
        return ([.. redirects], null);
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>
/// Before OpenIddict looks up an authorization request's client: an <c>https</c> client id is resolved by its metadata
/// document, so the application it finds is the document's as it stands now. Only the authorization endpoint fetches: a token
/// or a revocation uses the client as it was kept, so revoking works with the document's host down.
/// </summary>
internal sealed class ResolveClientMetadata(ClientMetadataDocuments documents, LeveeIdentityOptions options) : IOpenIddictServerHandler<ProcessAuthenticationContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor.CreateBuilder<ProcessAuthenticationContext>()
        .UseScopedHandler<ResolveClientMetadata>()
        .SetOrder(OpenIddictServerHandlers.ValidateClientId.Descriptor.Order - 500)
        .SetType(OpenIddictServerHandlerType.Custom)
        .Build();

    public async ValueTask HandleAsync(ProcessAuthenticationContext context)
    {
        if (context.EndpointType != OpenIddictServerEndpointType.Authorization || options.ThirdParty is not { MetadataDocuments: true }
            || context.ClientId is not { } id || !id.StartsWith("https://", StringComparison.Ordinal))
        {
            return;
        }
        if (await documents.ResolveAsync(id, context.CancellationToken) is { } refused)
        {
            context.Reject(refused.Error, refused.Description);
        }
    }
}
