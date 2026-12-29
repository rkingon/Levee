using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Validation;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// A registered client's row, read and activated in a unit of Levee's own as the system subject that reads clients: the row is
/// the client, and nothing the provider keeps of it outlives it. Where the app doesn't compose API access, which keeps the rows,
/// there's no registered client: a copy is no one's, and its token isn't live.
/// </summary>
internal sealed class RegisteredClientUnit(Dispatcher dispatcher)
{
    private static readonly SystemPrincipal Reader = new(ClientText.Resolver);

    public Task<StoredClient?> ResolveAsync(string clientId, CancellationToken ct) =>
        dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true), Reader, "a registered client",
            (unit, token) => unit.GetService<IRegisteredClientStore>()?.ResolveAsync(clientId, token) ?? Task.FromResult<StoredClient?>(null), ct);

    public Task<StoredClient?> ActivateAsync(string clientId, IReadOnlyCollection<string> access, int generation, CancellationToken ct) =>
        dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Reader, "a registered client's token",
            (unit, token) => unit.GetService<IRegisteredClientStore>()?.ActivateAsync(clientId, access, generation, token) ?? Task.FromResult<StoredClient?>(null), ct);

    public Task<bool> LiveAsync(Guid id, int generation, CancellationToken ct) =>
        dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true), Reader, "a registered client's token",
            (unit, token) => unit.GetService<IRegisteredClientStore>()?.LiveAsync(id, generation, token) ?? Task.FromResult(false), ct);

    /// <summary>The row a provider's application is the copy of, when it's one Levee made: its <see cref="RegisteredProperty"/>.</summary>
    public static Guid? CopyOf(IReadOnlyDictionary<string, JsonElement> properties) =>
        properties.TryGetValue(RegisteredProperty, out var row) && row.ValueKind == JsonValueKind.String && Guid.TryParse(row.GetString(), out var id) ? id : null;

    /// <summary>A copy's application property, and its token's claim, naming the row it was made from.</summary>
    public const string RegisteredProperty = ClientText.CopyProperty;
}

/// <summary>
/// Who a client-credentials token is issued to: a client bound to its scope key or its parent, or the platform's, bound to
/// neither. Its caller claim and the claim that binds it come from the one it is, so a token never pairs one with another's.
/// </summary>
internal abstract record ClientCaller
{
    private ClientCaller()
    {
    }

    public static ClientCaller Platform { get; } = new PlatformCaller();

    public static ClientCaller Bound(ClientBinding binding) => new BoundCaller(binding);

    /// <summary>Its caller claim, then the claim that binds it, if any.</summary>
    public abstract IReadOnlyList<(string Type, string Value)> Claims { get; }

    private sealed record PlatformCaller : ClientCaller
    {
        public override IReadOnlyList<(string Type, string Value)> Claims => [(LeveeClaims.Caller, LeveeClaims.Of(Caller.Platform))];
    }

    private sealed record BoundCaller(ClientBinding Binding) : ClientCaller
    {
        public override IReadOnlyList<(string Type, string Value)> Claims => Binding.Match<IReadOnlyList<(string, string)>>(
            scope => [(LeveeClaims.Caller, LeveeClaims.Of(Caller.Client)), (LeveeClaims.Scope, scope)],
            parent => [(LeveeClaims.Caller, LeveeClaims.Of(Caller.ParentClient)), (LeveeClaims.Parent, parent)]);
    }
}

/// <summary>
/// The hand-over, before OpenIddict authenticates a client-credentials request: a live row, let in, whose secret the request
/// presents gets the provider's copy (an application of the token endpoint, the client-credentials grant and its access words as
/// scopes alone, marked with the row's id), made with that secret, so no secret is kept or carried anywhere else; a copy whose row
/// is revoked is refused wherever it authenticates, and one that isn't its row's is never taken. Each lookup and the make are in a
/// scope of their own, so the request's own lookups find what's there now.
/// </summary>
internal sealed class RegisteredClientCopies(RegisteredClientUnit registered, IServiceScopeFactory scopes, LeveeOptions levee)
    : IOpenIddictServerHandler<OpenIddictServerEvents.ProcessAuthenticationContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor
        .CreateBuilder<OpenIddictServerEvents.ProcessAuthenticationContext>()
        .UseScopedHandler<RegisteredClientCopies>()
        .SetOrder(OpenIddictServerHandlers.ValidateClientId.Descriptor.Order - 500)
        .SetType(OpenIddictServerHandlerType.Custom)
        .Build();

    public async ValueTask HandleAsync(OpenIddictServerEvents.ProcessAuthenticationContext context)
    {
        var clientId = context.ClientId ?? context.Request.ClientId;
        var token = context.EndpointType == OpenIddictServerEndpointType.Token && context.Request.IsClientCredentialsGrantType();
        // An adopted client's id is the app's own, so it's read against the table only where a registered client authenticates:
        // a client-credentials token request. One under the app's lead is read at every endpoint, so a revoked copy authenticates nowhere.
        if (context.IsRejected || string.IsNullOrEmpty(clientId)
            || !(ClientText.Shaped(clientId, levee.Leads.RegisteredClients) || token && ClientText.Unadoptable(clientId, levee.Leads.All) is null))
        {
            return;
        }
        var ct = context.CancellationToken;
        var row = await registered.ResolveAsync(clientId, ct);
        var copy = await CopyAsync(clientId, ct);
        if (row is null)
        {
            // A copy of a row no longer there authenticates nowhere; an application Levee didn't make is the Tool's, and OpenIddict's
            // to judge.
            if (copy?.Row is not null)
            {
                context.Reject(Errors.InvalidClient, "The client isn't registered.");
            }
            return;
        }
        // The id is the row's for good: revoked, it authenticates nowhere, and an application that isn't its copy is never taken.
        if (row.Revoked || copy is not null && copy.Row != row.Id)
        {
            context.Reject(Errors.InvalidClient, "The client isn't registered.");
            return;
        }
        if (!token)
        {
            return;
        }
        var secret = context.ClientSecret ?? context.Request.ClientSecret;
        if (!CryptographicOperations.FixedTimeEquals(ApiKeyText.Hash(secret ?? ""), row.Hash))
        {
            context.Reject(Errors.InvalidClient, "The client's credentials don't hold.");
            return;
        }
        if (!row.HandedOver)
        {
            context.Reject(Errors.UnauthorizedClient, "The client hasn't been handed over yet.");
            return;
        }
        var wrote = false;
        if (copy is null)
        {
            try
            {
                await MakeAsync(clientId, secret!, row, ct);
            }
            // Another request (another Host) made it first, or the store failed: what's there now is read afresh below.
            catch (Exception e) when (e is OpenIddictExceptions.ValidationException or DbUpdateException)
            {
            }
            copy = await CopyAsync(clientId, ct);
            wrote = true;
        }
        // Brought to exactly the row's words: a word added is asked for by scope, a word removed no longer is (a copy made before
        // its words were scopes, 0.11.0's, too). Once written, the row is read again: a change committed since the read it was
        // written from moves it again, and another request may have written it from an older read.
        for (var tried = 0; copy is not null && copy.Row == row.Id; tried++)
        {
            if (wrote)
            {
                if (await registered.ResolveAsync(clientId, ct) is not { Revoked: false } again || again.Id != row.Id)
                {
                    context.Reject(Errors.InvalidClient, "The client isn't registered.");
                    return;
                }
                row = again;
            }
            if (copy.Scoped(row.Access) || tried == ReconcileTries)
            {
                break;
            }
            await PermitAsync(clientId, row.Access, ct);
            copy = await CopyAsync(clientId, ct);
            wrote = true;
        }
        if (copy is null || copy.Row == row.Id && !copy.Scoped(row.Access))
        {
            context.Reject(Errors.TemporarilyUnavailable, "The client couldn't be handed to the provider just now; try again.");
        }
        else if (copy.Row != row.Id)
        {
            context.Reject(Errors.InvalidClient, "The client isn't registered.");
        }
    }

    private const int ReconcileTries = 3;

    private sealed record Copy(Guid? Row, IReadOnlySet<string> Granted)
    {
        public bool Scoped(IEnumerable<string> access) =>
            Granted.Where(p => p.StartsWith(Permissions.Prefixes.Scope, StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal).SetEquals(ScopePermissions(access));
    }

    /// <summary>The scope permissions a client's access words are asked for by: each that's an OAuth scope token.</summary>
    public static IEnumerable<string> ScopePermissions(IEnumerable<string> access) => access.Where(ThirdParty.ScopeToken).Select(w => Permissions.Prefixes.Scope + w);

    private async Task<Copy?> CopyAsync(string clientId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        return await applications.FindByClientIdAsync(clientId, ct) is { } application
            ? new Copy(RegisteredClientUnit.CopyOf(await applications.GetPropertiesAsync(application, ct)),
                (await applications.GetPermissionsAsync(application, ct)).ToHashSet(StringComparer.Ordinal))
            : null;
    }

    private async Task MakeAsync(string clientId, string secret, StoredClient row, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var client = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId, ClientSecret = secret, ClientType = ClientTypes.Confidential, ConsentType = ConsentTypes.Implicit,
        };
        // No revocation endpoint: client credentials issue no refresh token, and revoking the client is its scope's write.
        client.Permissions.UnionWith([Permissions.Endpoints.Token, Permissions.GrantTypes.ClientCredentials]);
        client.Permissions.UnionWith(ScopePermissions(row.Access));
        client.Properties[RegisteredClientUnit.RegisteredProperty] = JsonSerializer.SerializeToElement(row.Id.ToString());
        await scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>().CreateAsync(client, ct);
    }

    private async Task PermitAsync(string clientId, IEnumerable<string> access, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        if (await applications.FindByClientIdAsync(clientId, ct) is not { } application)
        {
            return;
        }
        var client = new OpenIddictApplicationDescriptor();
        await applications.PopulateAsync(client, application, ct);
        client.Permissions.RemoveWhere(p => p.StartsWith(Permissions.Prefixes.Scope, StringComparison.Ordinal));
        client.Permissions.UnionWith(ScopePermissions(access));
        try
        {
            await applications.UpdateAsync(application, client, ct);
        }
        // Another request brought it there first: the caller reads it again either way.
        catch (Exception e) when (e is OpenIddictExceptions.ConcurrencyException or DbUpdateException)
        {
        }
    }
}

/// <summary>
/// Asks the app whether a scope's client, or a parent's, is issued a token now: its admission read, sent as the system in the
/// client's scope key, whole, or as a caller held to its parent at that parent's level, never cached; undeclared, every client is.
/// </summary>
internal sealed partial class ClientAdmissions(SignInMethods methods, Dispatcher dispatcher, ILogger<ClientAdmissions> log)
{
    public enum Admitted
    {
        Yes,
        No,
        Unanswered,
    }

    /// <summary>A registered client's row: a scope's asked as any scope's client is, a parent's at its parent.</summary>
    public Task<Admitted> AdmitAsync(StoredClient row, string clientId, IReadOnlyCollection<string> access, CancellationToken ct) =>
        row.Binding.Match(
            scope => AdmitAsync(new ClientAttempt(clientId, scope, access.ToHashSet(StringComparer.Ordinal)), ct),
            parent => AdmitAsync(new ParentClientAttempt(clientId, parent, access.ToHashSet(StringComparer.Ordinal)), ct));

    public async Task<Admitted> AdmitAsync(ClientAttempt attempt, CancellationToken ct)
    {
        if (methods.ClientAdmission is not { } admitter)
        {
            return Admitted.Yes;
        }
        var operation = admitter.Make(attempt);
        // Sent in the scope it names, so it must name the client's own, whole.
        if (operation.GetType() != admitter.Operation || ((IScopedOperation)operation).ScopeKey != attempt.ScopeKey)
        {
            LogMisplaced(log, operation.GetType().Name, admitter.Operation.Name, attempt.ScopeKey);
            return Admitted.Unanswered;
        }
        return await SendAsync(operation, admitter.Operation, SignInCaller.Principal, ct);
    }

    private async Task<Admitted> AdmitAsync(ParentClientAttempt attempt, CancellationToken ct)
    {
        if (methods.ParentClientAdmission is not { } admitter)
        {
            return Admitted.Yes;
        }
        var operation = admitter.Make(attempt);
        // Sent at the parent it names, so it must name the client's own.
        if (operation.GetType() != admitter.Operation || ((IParentScopedOperation)operation).ParentKey != attempt.Parent)
        {
            LogMisplaced(log, operation.GetType().Name, admitter.Operation.Name, attempt.Parent);
            return Admitted.Unanswered;
        }
        return await SendAsync(operation, admitter.Operation, new ParentClientAdmitter(attempt.Parent), ct);
    }

    private async Task<Admitted> SendAsync(IOperation<bool> operation, Type declared, Principal caller, CancellationToken ct)
    {
        var answered = await dispatcher.SendAsync(operation, caller, ct);
        if (!answered.IsSuccess)
        {
            LogFailed(log, declared.Name, answered.Error.Code, answered.Error.Message);
            return Admitted.Unanswered;
        }
        return answered.Value ? Admitted.Yes : Admitted.No;
    }

    [LoggerMessage(LogLevel.Error, "The client admission made {Made}, not the declared {Declared} at the client's own {Scope}, so its token is refused.")]
    private static partial void LogMisplaced(ILogger logger, string made, string declared, string scope);

    [LoggerMessage(LogLevel.Warning, "The client admission {Operation} answered {Code}: {Message}")]
    private static partial void LogFailed(ILogger logger, string operation, string code, string message);
}

/// <summary>
/// The HTTP request a projection without HTTP of its own (MCP) answers, as Levee selected its credential: a credential
/// refused is no one, never the anonymous caller a request with none is, with or without API keys.
/// </summary>
internal sealed class IdentityRequestCredential : IRequestCredential
{
    public Task<EvidenceSelection?> SelectAsync(IServiceProvider services, bool carriesUser) => CredentialMappings.ForProjectionAsync(services, carriesUser);
}
