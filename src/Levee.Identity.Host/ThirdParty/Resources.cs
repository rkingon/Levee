using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// A resource a third-party client a member consents to may be issued a token for (an MCP server), marked where it's mapped:
/// its metadata (RFC 9728) is served, a request without a credential it takes is answered 401 with where that metadata is,
/// and a token issued for it is taken there and nowhere else.
/// </summary>
public static class LeveeResourceExtensions
{
    /// <summary>
    /// Marks the endpoints <paramref name="builder"/> maps as the resource <paramref name="name"/>, which a third-party client
    /// may be consented to for <paramref name="access"/> (operations' access words; its <c>scopes_supported</c>, and what a client
    /// that asks for none is asked for). Its URL is the issuer's origin and the endpoint's path. Needs
    /// <c>o.ThirdPartyClients()</c> in <c>builder.AddLeveeHost(host =&gt; host.Identity(o =&gt; ...))</c>.
    /// </summary>
    public static TBuilder LeveeResource<TBuilder>(this TBuilder builder, string name, params string[] access) where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(access);
        if (access.Length == 0 || access.FirstOrDefault(a => !ThirdParty.ScopeToken(a ?? "")) is { } wrong || access.Any(a => a is null))
        {
            throw new ArgumentException("A resource is marked for one access word or more, each an OAuth scope (no spaces, quotes or backslashes) "
                + $"and none of {string.Join(", ", ThirdParty.Reserved)}.", nameof(access));
        }
        var mark = new ResourceMark(name, [.. access.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
        builder.Add(endpoint => endpoint.Metadata.Add(mark));
        // After the endpoint's own delegate is made, so what it's wrapped in runs first.
        builder.Finally(endpoint =>
        {
            if (endpoint.RequestDelegate is { } next)
            {
                endpoint.RequestDelegate = http => ResourceGate.InvokeAsync(http, mark, next);
            }
        });
        return builder;
    }
}

/// <summary>The access words the platform's staff may consent a client to, on a resource the Host marks.</summary>
public static class LeveeStaffAccessExtensions
{
    /// <summary>
    /// Offers the platform's staff <paramref name="access"/> on the resource <paramref name="builder"/> marks
    /// (<c>.LeveeResource(...)</c>): a client a staff member connects there is issued only the words they select of these,
    /// a word any write declares never selected for them. Needs <c>o.ThirdPartyClients(t =&gt; t.Staff())</c>.
    /// </summary>
    public static TBuilder LeveeStaffAccess<TBuilder>(this TBuilder builder, params string[] access) where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(access);
        if (access.Length == 0 || access.Any(a => a is null) || access.FirstOrDefault(a => !ThirdParty.ScopeToken(a)) is not null)
        {
            throw new ArgumentException("A resource offers staff one access word or more, each an OAuth scope (no spaces, quotes or backslashes) "
                + $"and none of {string.Join(", ", ThirdParty.Reserved)}.", nameof(access));
        }
        var mark = new StaffAccessMark([.. access.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
        builder.Add(endpoint => endpoint.Metadata.Add(mark));
        return builder;
    }
}

/// <summary>A resource as it was marked: its name and the access words a client may be consented to for it.</summary>
internal sealed record ResourceMark(string Name, string[] Access);

/// <summary>The access words the platform's staff may consent a client to on a resource, marked beside it.</summary>
internal sealed record StaffAccessMark(string[] Access);

/// <summary>
/// A marked resource, where it is: its path on the Host and its URL, that path under the issuer's; and the words staff may
/// consent a client to there, none where it offers staff nothing.
/// </summary>
internal sealed record Resource(ResourceMark Mark, string Path, Uri Uri, string[] Staff)
{
    /// <summary>Every word a client may be issued for it, a member's or staff's: what it says it supports and what a client may ask.</summary>
    public IEnumerable<string> Offered => Mark.Access.Concat(Staff).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

    /// <summary>Its URL as OAuth compares it (RFC 8707's resource, a token's audience).</summary>
    public string Id => Uri.AbsoluteUri;

    /// <summary>
    /// Its metadata's URL as RFC 9728 makes it, the well-known path inserted at the origin's root before the resource's own
    /// path (a Host mounted at <c>/auth</c> is asked at <c>/.well-known/oauth-protected-resource/auth/mcp</c>, which its proxy
    /// forwards to it). The Host answers it under its mount too.
    /// </summary>
    public string Metadata => new Uri(Uri.GetLeftPart(UriPartial.Authority) + ThirdParty.ProtectedResource + (Uri.AbsolutePath == "/" ? "" : Uri.AbsolutePath)).AbsoluteUri;
}

/// <summary>The resources the Host marked, found among its endpoints once they're mapped.</summary>
internal sealed class ThirdPartyResources(EndpointDataSource endpoints, LeveeIdentityOptions options)
{
    private IReadOnlyList<Resource>? _all;

    public Uri Issuer => options.Issuer ?? throw new InvalidOperationException(ThirdPartyChecks.IssuerUnset.Format());

    // Kept once there are any: before the Host's pipeline is built its routes hold none of its endpoints.
    public IReadOnlyList<Resource> All => _all ?? (Find() is { Count: > 0 } found ? _all = found : []);

    public Resource? Of(ResourceMark mark) => All.FirstOrDefault(r => ReferenceEquals(r.Mark, mark));

    public Resource? Find(string id) => All.FirstOrDefault(r => r.Id == id);

    /// <summary>
    /// The resource at <paramref name="path"/>: asked under the Host's mount, its route there; asked at the origin's root
    /// (<paramref name="atOrigin"/>, RFC 9728's form a proxy forwards as it is), its URL's whole path.
    /// </summary>
    public Resource? AtPath(string path, bool atOrigin) =>
        All.FirstOrDefault(r => string.Equals(atOrigin ? Uri.UnescapeDataString(r.Uri.AbsolutePath) : r.Path, path, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<string> Words => All.SelectMany(r => r.Offered).Distinct(StringComparer.Ordinal);

    // One mark covers every endpoint its builder maps (an MCP server's POST, GET and DELETE, a legacy stream): the resource is
    // the shortest of their paths.
    private List<Resource> Find()
    {
        return [.. endpoints.Endpoints.OfType<RouteEndpoint>()
            .Select(e => (Mark: e.Metadata.GetMetadata<ResourceMark>(), Staff: e.Metadata.GetMetadata<StaffAccessMark>(), Path: "/" + (e.RoutePattern.RawText ?? "").Trim('/')))
            .Where(e => e.Mark is not null)
            .GroupBy(e => e.Mark!)
            .Select(g => (Mark: g.Key, Path: g.Select(e => e.Path).OrderBy(p => p.Length).First(),
                Staff: g.SelectMany(e => e.Staff?.Access ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()))
            .Select(r => new Resource(r.Mark, r.Path, new Uri(IssuerUri.Directory(Issuer), r.Path.TrimStart('/')), r.Staff))];
    }
}

/// <summary>
/// What a marked resource's endpoints run first: a request whose credential the Host's scheme didn't take is answered 401 with
/// where the resource's metadata is; a delegate calling an MCP tool without a word it needs (the tool's own, or one the call hands
/// out) that its person could consent to, 403 naming the scope to ask for.
/// The dispatcher still decides every call; this only says so in HTTP's terms, as the MCP authorization specification asks.
/// </summary>
internal static class ResourceGate
{
    private const int Largest = 1 << 20;

    public static async Task InvokeAsync(HttpContext http, ResourceMark mark, RequestDelegate next)
    {
        var resources = http.RequestServices.GetService<ThirdPartyResources>();
        if (resources?.Of(mark) is not { } resource)
        {
            await next(http);
            return;
        }
        // A token goes in the Authorization header alone: one in the address is in every log it passes through.
        if (http.Request.Query.ContainsKey("access_token") || http.Request.HasFormContentType && (await http.Request.ReadFormAsync(http.RequestAborted)).ContainsKey("access_token"))
        {
            Challenge(http, resources, resource, StatusCodes.Status401Unauthorized, "invalid_request", resource.Offered);
            return;
        }
        // The endpoint's own selection, the one its dispatch maps: never the default scheme asked again.
        var selection = await CredentialMappings.SelectAsync(http);
        if (selection.Outcome is not (SelectionOutcome.Proven or SelectionOutcome.App))
        {
            Challenge(http, resources, resource, status: StatusCodes.Status401Unauthorized,
                error: selection.Stops || http.Request.Headers.Authorization.Count > 0 ? "invalid_token" : null, scope: resource.Offered);
            return;
        }
        // A staff delegate's words are those its credential was validated with, as dispatch holds it to; a member's delegate's,
        // its token's, as it was validated; the app's own, its principal's, as dispatch maps it.
        var user = selection.User();
        var words = selection.Capture?.Credential is { Kind: Caller.StaffDelegate } staff ? staff.Access
            : ThirdParty.Delegated(user) && !ThirdParty.Staff(user)
                ? System.Collections.Frozen.FrozenSet.ToFrozenSet(user.FindAll(LeveeClaims.Access).Select(c => c.Value), StringComparer.Ordinal)
            : null;
        switch (words is null ? default : await CalledAsync(http))
        {
            case { Larger: true }:
                // Read whole or not at all: a call the gate can't read for its tool is never sent on unread to MCP.
                http.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            case { Tool: { } tool } called when await StepUpAsync(http, resource, selection, user, words!, tool.Descriptor, called.HandedOut) is { } scope:
                Challenge(http, resources, resource, StatusCodes.Status403Forbidden, "insufficient_scope", scope);
                return;
        }
        await next(http);
    }

    /// <summary>
    /// The scope a delegate's client asks its person for, so the call it made goes through when it's made again: the words it
    /// needs (the tool's own, and those the call hands out, <see cref="HandsOutAccessAttribute"/>) beside those its consent holds
    /// that it may still be granted. Null where it holds every word it needs, or where consenting again can't give it them (a
    /// word the resource doesn't offer its kind of caller, or its member's roles there don't grant; a word Levee's own
    /// administration reserves handed out; an operation a member's delegate never runs; a sub-scope no longer offered; a consent
    /// gone): the call goes on to its own refusal.
    /// </summary>
    private static async Task<IReadOnlyList<string>?> StepUpAsync(HttpContext http, Resource resource, EvidenceSelection selection, ClaimsPrincipal user,
        IReadOnlySet<string> words, OperationDescriptor operation, IReadOnlyList<string> handedOut)
    {
        var needed = handedOut.Prepend(operation.Access).Distinct(StringComparer.Ordinal).ToList();
        if (needed.All(words.Contains) || handedOut.Any(ReservedAccess.Is))
        {
            return null;
        }
        string? consent;
        IReadOnlySet<string> grantable;
        if (selection.Capture?.Credential is { Kind: Caller.StaffDelegate } staff)
        {
            consent = staff.Connection?.Consent;
            grantable = resource.Staff.ToHashSet(StringComparer.Ordinal);
        }
        else if (ThirdParty.AtParent(user))
        {
            // What a delegate at a parent can never run, whichever partition or parent level a call names: it has no scope of its own.
            if (operation.Platform || operation.Unscoped || operation.StaffOnly || operation.Joins != Join.None || operation.Streams
                || operation.CallerScoped && operation.Level != ScopeLevel.Parent
                || http.RequestServices.GetService<LeveeIdentityOptions>()?.ThirdParty?.Parents != true
                || user.FindFirst(LeveeClaims.Parent)?.Value is not { Length: > 0 } parent || user.FindFirst(Claims.Subject)?.Value is not { } subject)
            {
                return null;
            }
            // The consent is the whole parent's, so what it may still be granted is what the member's roles there grant: whether the call's
            // own target is under it is the dispatcher's to judge once the call is made again.
            IReadOnlySet<string>? held;
            try
            {
                held = await http.RequestServices.GetRequiredService<Dispatcher>().ParentMemberGrantsAsync(subject, parent, http.RequestAborted);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return null;
            }
            if (held is null)
            {
                return null;
            }
            consent = user.GetAuthorizationId();
            grantable = resource.Mark.Access.Where(held.Contains).ToHashSet(StringComparer.Ordinal);
        }
        else
        {
            // What a member's delegate can never run, its token bound to one partition: no consent makes it runnable.
            if (operation.Platform || operation.Unscoped || operation.StaffOnly || operation.Joins != Join.None
                || user.FindFirst(LeveeClaims.Scope)?.Value is not { } partition || user.FindFirst(Claims.Subject)?.Value is not { } subject)
            {
                return null;
            }
            var separator = partition.IndexOf(WorkScope.PartitionSeparator, StringComparison.Ordinal);
            if (separator >= 0 && !(http.RequestServices.GetService<LeveeIdentityOptions>()?.ThirdParty?.SubscopesOffered ?? []).Contains(partition[(separator + 1)..], StringComparer.Ordinal))
            {
                return null;
            }
            IReadOnlySet<string>? held;
            try
            {
                held = await http.RequestServices.GetRequiredService<Dispatcher>().MemberGrantsAsync(subject, partition, http.RequestAborted);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return null;
            }
            if (held is null)
            {
                return null;
            }
            consent = user.GetAuthorizationId();
            grantable = resource.Mark.Access.Where(held.Contains).ToHashSet(StringComparer.Ordinal);
        }
        if (!needed.All(grantable.Contains) || consent is null
            || await http.RequestServices.GetRequiredService<ThirdPartyStore>().ConsentAsync(consent, http.RequestAborted) is not { } row)
        {
            return null;
        }
        // Consenting again replaces the consent: what it holds that's still grantable is asked for again beside what's missing.
        return [.. needed.Union(row.Scopes.Where(grantable.Contains), StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    private static void Challenge(HttpContext http, ThirdPartyResources resources, Resource resource, int status, string? error, IEnumerable<string> scope)
    {
        http.Response.StatusCode = status;
        var parts = new List<string>();
        if (error is not null)
        {
            parts.Add($"error=\"{error}\"");
        }
        parts.Add($"scope=\"{string.Join(' ', scope)}\"");
        parts.Add($"resource_metadata=\"{resource.Metadata}\"");
        http.Response.Headers.WWWAuthenticate = "Bearer " + string.Join(", ", parts);
    }

    /// <summary>
    /// The Host's MCP tool a JSON-RPC tools/call names, and the access words its arguments hand out, each input its tool marks
    /// read as the wire binds it (a list of strings, or one); an input of another shape, or named twice, hands out nothing here,
    /// left to the call's own validation. Or that the request is larger than the gate reads (<see cref="Largest"/>), said or found
    /// as it's read. Anything else goes on to MCP as it came.
    /// </summary>
    private static async Task<(ProjectedTool? Tool, IReadOnlyList<string> HandedOut, bool Larger)> CalledAsync(HttpContext http)
    {
        if (!HttpMethods.IsPost(http.Request.Method) || http.RequestServices.GetServices<IProjectedTools>().ToList() is not { Count: > 0 } projections)
        {
            return (null, [], false);
        }
        if (http.Request.ContentLength > Largest || http.Request.Body is { CanSeek: true } buffered && buffered.Length > Largest)
        {
            return (null, [], true);
        }
        // A body something buffered before the gate has no limit of its own and may have been read: rewound, and counted here.
        http.Request.EnableBuffering(bufferThreshold: 64 * 1024, bufferLimit: Largest);
        http.Request.Body.Position = 0;
        ProjectedTool? tool = null;
        List<string> handedOut = [];
        try
        {
            using var body = await JsonDocument.ParseAsync(new Capped(http.Request.Body, Largest), cancellationToken: http.RequestAborted);
            if (body.RootElement is { ValueKind: JsonValueKind.Object } call
                && call.TryGetProperty("method", out var method) && method.ValueKind == JsonValueKind.String && method.GetString() == "tools/call"
                && call.TryGetProperty("params", out var parameters) && parameters.ValueKind == JsonValueKind.Object
                && parameters.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                && name.GetString() is { } named)
            {
                tool = projections.Select(p => p.Find(named)).FirstOrDefault(t => t is not null);
                if (tool is not null && parameters.TryGetProperty("arguments", out var arguments) && arguments.ValueKind == JsonValueKind.Object)
                {
                    foreach (var input in tool.HandsOut)
                    {
                        handedOut.AddRange(HandedOut(arguments, input));
                    }
                }
            }
        }
        catch (JsonException)
        {
        }
        // A body of no stated length past the buffer's limit: the buffer refuses it as it's read.
        catch (IOException) when (!http.RequestAborted.IsCancellationRequested)
        {
            return (null, [], true);
        }
        finally
        {
            if (http.Request.Body.CanSeek)
            {
                http.Request.Body.Position = 0;
            }
        }
        return (tool, handedOut, false);
    }

    private static List<string> HandedOut(JsonElement arguments, HandedOut input)
    {
        // The wire binds a name in any case, and refuses one sent twice however it's spelled.
        var values = arguments.EnumerateObject().Where(p => string.Equals(p.Name, input.Wire, StringComparison.OrdinalIgnoreCase)).Select(p => p.Value).ToList();
        if (values is not [var value])
        {
            return [];
        }
        return input.Collection
            ? value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(e => e.ValueKind == JsonValueKind.String)
                ? value.EnumerateArray().Select(e => e.GetString()!).Where(w => w.Length > 0).ToList() : []
            : value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } one ? [one] : [];
    }

    /// <summary>A body read no further than <c>limit</c> bytes: one past it throws as the buffer's own limit does.</summary>
    private sealed class Capped(Stream inner, long limit) : Stream
    {
        private long _read;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => _read; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Counted(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Counted(await inner.ReadAsync(buffer, cancellationToken));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private int Counted(int read)
        {
            _read += read;
            return _read > limit ? throw new IOException("The request body is larger than the gate reads.") : read;
        }

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>The protected resources' metadata (RFC 9728), every URL in it the issuer's.</summary>
internal static class ResourceMetadata
{
    private static readonly string[] Header = ["header"];

    private static readonly LeveeRoute Route = IdentityPathChecks.Document("RFC 9728", services =>
        services.GetService<ThirdPartyResources>()?.All.SelectMany(r => new[] { r.Path, Uri.UnescapeDataString(r.Uri.AbsolutePath) })
            .Select(p => p.Trim('/')).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => (IReadOnlyDictionary<string, string>)new Dictionary<string, string> { ["path"] = p }) ?? []);

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(ThirdParty.ProtectedResource + "/{**path}", (string path, HttpContext http, ThirdPartyResources resources) =>
            // At the origin, the resource's whole path as its URL has it, a significant slash kept (a resource at the mount's root).
            resources.AtPath(http.Request.PathBase.HasValue ? "/" + path.Trim('/') : "/" + path, atOrigin: !http.Request.PathBase.HasValue) is { } resource
                ? Answer(resource, resources) : Results.NotFound()).AllowAnonymous().WithMetadata(Route);
        // At the origin, the resource at its root (RFC 9728 inserts nothing for it); and a client that tries the root first
        // finds the one resource there, when there's one.
        endpoints.MapGet(ThirdParty.ProtectedResource, (HttpContext http, ThirdPartyResources resources) =>
            (!http.Request.PathBase.HasValue ? resources.AtPath("/", atOrigin: true) : null) is { } root ? Answer(root, resources)
            : resources.All is [var only] ? Answer(only, resources) : Results.NotFound()).AllowAnonymous().WithMetadata(Route);
    }

    private static IResult Answer(Resource resource, ThirdPartyResources resources) => Results.Json(new Dictionary<string, object>
    {
        ["resource"] = resource.Id,
        ["authorization_servers"] = new[] { resources.Issuer.AbsoluteUri },
        ["scopes_supported"] = resource.Offered.ToArray(),
        ["bearer_methods_supported"] = Header,
        ["resource_name"] = resource.Mark.Name,
    });
}
