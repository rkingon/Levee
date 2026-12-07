using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;

namespace Levee.Http;

/// <summary>
/// What a typed provider client sends through: its vendor's base address and authentication, configured once where it's
/// registered, its timeouts and retries, its failures as Levee's, an event and a log per attempt. Each send is made from one
/// of <typeparamref name="TClient"/>'s actions, the method marked <see cref="ProviderActionAttribute"/> it's called in,
/// which says what it does at the vendor. Made only by its registration, so no other HttpClient reaches the vendor.
/// </summary>
/// <remarks>
/// An action that changes the vendor's state (<see cref="Acts.Idempotently"/>, <see cref="Acts.ByKey"/>) is sent only from
/// the handler of an operation that declares <see cref="Effects.External"/>; a keyed one carries its key on every attempt.
/// Its bodies are the vendor's records.
/// Failures: a rate limit is <see cref="LeveeErrors.ProviderRateLimited"/>; a vendor unreached, a 408, a 5xx, a timeout or an
/// answer cut off <see cref="LeveeErrors.ProviderUnavailable"/>, each with the vendor's wait when it says, and tried again
/// within the call when it names none; an answer the action doesn't read <see cref="LeveeErrors.ProviderUnexpectedResponse"/>.
/// The caller's cancellation is thrown, never answered.
/// </remarks>
public sealed class ProviderClient<TClient>
    where TClient : class
{
    private readonly HttpClient _http;
    private readonly ProviderRegistration _provider;
    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private readonly IBilledSendLedger? _ledger;
    private readonly ProviderClientCredentials? _tokens;
    private readonly Microsoft.AspNetCore.DataProtection.IDataProtectionProvider? _protection;
    private readonly ConnectionClients? _connections;
    private readonly Func<Uri?>? _registered;
    private readonly CredentialOpeningsTold? _told;

    internal ProviderClient(HttpClient http, ProviderRegistration provider, ILogger log, TimeProvider time, IBilledSendLedger? ledger = null,
        ProviderClientCredentials? tokens = null, Microsoft.AspNetCore.DataProtection.IDataProtectionProvider? protection = null,
        ConnectionClients? connections = null, Func<Uri?>? registered = null, CredentialOpeningsTold? told = null)
    {
        _told = told;
        _protection = protection;
        _connections = connections;
        _registered = registered;
        _http = http;
        _provider = provider;
        _log = log;
        _time = time;
        _ledger = ledger;
        _tokens = tokens;
    }

    /// <summary>Sends <paramref name="request"/> as the action it's called from, and reads a 2xx's body as <typeparamref name="TResponse"/>.</summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The action is the compiler's to fill (CallerMemberName) and refused written by hand (LEVEE023), so no call binds to it.")]
    public Task<Result<TResponse>> SendAsync<TResponse>(ProviderRequest request, CancellationToken ct, [CallerMemberName] string action = "")
        where TResponse : notnull
    {
        ArgumentNullException.ThrowIfNull(request);
        var declared = ProviderActions<TClient>.Find(action);
        if (typeof(TResponse) != typeof(Unit))
        {
            VendorRecords.Hold(typeof(TResponse));
        }
        return SendAsync(request, declared, Succeeded<TResponse>, ct);
    }

    /// <summary>
    /// Sends <paramref name="request"/> as the action it's called from, and has <paramref name="read"/> read whatever answer
    /// Levee doesn't answer itself: the action's own statuses (a 404 that means none, a 422 with the vendor's refusal) into the
    /// vendor's records, and <see cref="ProviderReply.Unexpected"/> for anything else.
    /// </summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The action is the compiler's to fill (CallerMemberName) and refused written by hand (LEVEE023), so no call binds to it.")]
    public Task<Result<TResponse>> SendAsync<TResponse>(ProviderRequest request, Func<ProviderReply, Result<TResponse>> read, CancellationToken ct,
        [CallerMemberName] string action = "")
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(read);
        return SendAsync(request, ProviderActions<TClient>.Find(action), read, ct);
    }

    /// <summary>
    /// A send, authenticated by its client-credentials token where the provider is: had before anything is recorded or sent, and when the
    /// vendor answers 401 to it, had again and sent once more. A 401 says the vendor did nothing with the request, so the
    /// second is safe whatever the action does; each is a send of its own, recorded where the action is billed, the second
    /// as a retry of the first.
    /// </summary>
    private async Task<Result<TResponse>> SendAsync<TResponse>(ProviderRequest request, ProviderAction action, Func<ProviderReply, Result<TResponse>> read,
        CancellationToken ct)
    {
        if (request.Credential is { Place: CredentialPlace.Signed, Sources.Count: 0 } unset)
        {
            HoldToOperation(action, AmbientOperation.Current?.Descriptor);
            return unset.Unset(_provider.Name, action.Name);
        }
        if (request.Endpoint is { } endpoint)
        {
            return _provider.Endpoint
                ? await AimedAsync(request, endpoint, action, read, ct)
                : throw new InvalidOperationException(EndpointChecks.EndpointToVendor.Format(_provider.Name, action.Name));
        }
        if (_provider.Endpoint)
        {
            throw new InvalidOperationException(EndpointChecks.PathToEndpointProvider.Format(_provider.Name, action.Name));
        }
        if (request.Credential is { Place: CredentialPlace.Client } client)
        {
            return await ConnectedAsync(request, client, action, read, ct);
        }
        if (_connections is not null)
        {
            throw new InvalidOperationException(ProviderChecks.ConnectionClientMissing.Format(_provider.Name, action.Name));
        }
        if (_tokens is not null)
        {
            HoldToOperation(action, AmbientOperation.Current?.Descriptor);
            // Before a sealed credential is opened: a provider authenticated by its own client sends none of the action's.
            if (request.Authenticated)
            {
                throw new InvalidOperationException(ClientCredentialsChecks.CredentialOfItsOwn.Format(_provider.Name, action.Name));
            }
            return await TokenedAsync(request, action, read, _tokens, client: null, ct);
        }
        if (request.Credential is { Source: not null } held)
        {
            var opened = Opened(held, action);
            if (!opened.IsSuccess)
            {
                return opened.Error;
            }
            request = request.Had(opened.Value);
        }
        if (request.Exchange is { } exchange)
        {
            return await ExchangedAsync(request, exchange, action, read, ct);
        }
        return (await SendOnceAsync(request, action, read, token: null, ct)).Result;
    }

    /// <summary>
    /// A send authenticated by the token its connection's own client had: the credential opened in the operation that loaded
    /// it before any token is looked up, so a token held fresh never stands in for a credential that no longer opens; the
    /// client's id and secret read from it only as an exchange starts.
    /// </summary>
    private async Task<Result<TResponse>> ConnectedAsync<TResponse>(ProviderRequest request, ProviderCredential client, ProviderAction action,
        Func<ProviderReply, Result<TResponse>> read, CancellationToken ct)
    {
        HoldToOperation(action, AmbientOperation.Current?.Descriptor);
        EndpointChecks.Hold(client.Source!, null, _provider.Name, action.Name, client.Connection);
        var connections = _connections ?? throw new InvalidOperationException(ProviderChecks.ConnectionClientUnregistered.Format(_provider.Name, action.Name));
        if (client.Source!.Credential != connections.Credential)
        {
            throw new InvalidOperationException(ProviderChecks.ConnectionClientOfAnotherKind.Format(_provider.Name, action.Name, client.Source.Credential.Name,
                connections.Credential.Name));
        }
        HoldResource(action, connections.Resource);
        // Judged once for the call, whether a token is held fresh, had by another send, or had here, and after a 401 too.
        var opener = Opener(action);
        var judged = client.Judged(opener, (slot, payload) => ProviderCredential.Required(payload, connections.ClientId, slot, opener)
            .Bind(id => ProviderCredential.Required(payload, connections.Secret, slot, opener).Map(secret => (Slot: slot, Id: id, Secret: secret))));
        if (!judged.IsSuccess)
        {
            return judged.Error;
        }
        var (slot, id, secret) = judged.Value;
        return await TokenedAsync(request.Connected(slot.Connection), action, read, connections.For(slot, client.Source.Ciphertext!),
            () => new ClientCredentials(connections.TokenEndpoint, id, secret), ct, connections.Resource);
    }

    /// <summary>
    /// A send authenticated by a client-credentials token: had before anything is recorded or sent, and when the vendor answers
    /// 401 to it, had again and sent once more, as a retry of the first.
    /// </summary>
    private async Task<Result<TResponse>> TokenedAsync<TResponse>(ProviderRequest request, ProviderAction action, Func<ProviderReply, Result<TResponse>> read,
        ProviderClientCredentials tokens, Func<ClientCredentials>? client, CancellationToken ct, Uri? resource = null)
    {
        HoldResource(action, resource ?? tokens.Resource);
        // Written once, so the send after a 401 is the same bytes under the same key, whatever the record computes.
        var written = request.Written(_provider.Wire);
        ClientCredentialsToken? refused = null;
        Sent<TResponse>? first = null;
        while (true)
        {
            var token = await tokens.TokenAsync(refused, ct, client);
            if (!token.IsSuccess)
            {
                ProviderCall.Untokened(_log, _provider.Name, action.Name, token.Error.Code, AmbientOperation.Current?.Descriptor.Name);
                return token.Error;
            }
            var sent = await SendOnceAsync(request, action, read, new BearerToken(token.Value, Again: refused is null, tokens), ct, written, retryOf: first);
            if (!sent.Refused)
            {
                return sent.Result;
            }
            refused = token.Value;
            first = sent;
        }
    }

    /// <summary>
    /// The token is for the vendor the provider was registered for: a configuration of its named client after that can't move
    /// where it goes.
    /// </summary>
    private void HoldResource(ProviderAction action, Uri held)
    {
        if (!ProviderSnapshot.OnOrigin(_http.BaseAddress, held))
        {
            throw new InvalidOperationException(ClientCredentialsChecks.ResourceMoved.Format(_provider.Name, action.Name, ClientCredentials.Shown(held),
                _http.BaseAddress is { } moved ? ClientCredentials.Shown(moved) : "none"));
        }
    }

    /// <summary>
    /// A send authenticated by what the app's exchange has: had before anything is recorded or sent, and when the read
    /// answers it refused, had again and sent once more, as a retry of the first, unless the exchange hands back the
    /// credential refused, which the vendor would refuse again, a charge for nothing where the action is billed.
    /// </summary>
    private async Task<Result<TResponse>> ExchangedAsync<TResponse>(ProviderRequest request, ProviderCredentialExchange exchange, ProviderAction action,
        Func<ProviderReply, Result<TResponse>> read, CancellationToken ct)
    {
        HoldToOperation(action, AmbientOperation.Current?.Descriptor);
        // Written once, so the send after a refusal is the same bytes under the same key, whatever the record computes.
        var written = request.Written(_provider.Wire);
        var had = await HaveAsync(exchange, null, action, ct);
        if (!had.IsSuccess)
        {
            return had.Error;
        }
        var first = await SendOnceAsync(request.Had(had.Value.Sent), action, read, token: null, ct, written, rehad: true);
        if (!first.Refused)
        {
            return first.Result;
        }
        // Handed back as the exchange handed it in: a sealed one still sealed, so kept by it, it opens nowhere else.
        var again = await HaveAsync(exchange, had.Value.Handed, action, ct);
        if (!again.IsSuccess)
        {
            return again.Error;
        }
        if (again.Value.Sent.Same(had.Value.Sent))
        {
            return first.Result;
        }
        return (await SendOnceAsync(request.Had(again.Value.Sent), action, read, token: null, ct, written, retryOf: first)).Result;
    }

    /// <summary>
    /// A credential an entity keeps sealed, opened for this send before anything is recorded or sent: in the operation that
    /// loaded it, to the provider's https origin alone.
    /// </summary>
    private Result<ProviderCredential> Opened(ProviderCredential held, ProviderAction action, OpenedEndpoint? endpoint = null)
    {
        HoldToOperation(action, AmbientOperation.Current?.Descriptor);
        foreach (var source in held.Place == CredentialPlace.Signed ? held.Sources : [held.Source!])
        {
            EndpointChecks.Hold(source, endpoint, _provider.Name, action.Name, held.Connection);
        }
        // Held to the address the provider was registered with, as a client-credentials token is: a later configuration of
        // its named client can't move where the opened credential goes.
        if (endpoint is null && (_registered?.Invoke() is not { Scheme: "https" } registered || !ProviderSnapshot.OnOrigin(_http.BaseAddress, registered)))
        {
            throw new InvalidOperationException(SealedChecks.SealedSentOffItsOrigin.Format(_provider.Name, action.Name, held.Connection,
                _http.BaseAddress is { } address ? ClientCredentials.Shown(address) : "no base address"));
        }
        return held.Open(Opener(action));
    }

    private Opener Opener(ProviderAction action) => new(_protection, _told, _log, _provider.Name, action.Name);

    /// <summary>
    /// A send to a tenant's endpoint: authenticated by nothing but a credential sealed on the endpoint's own row, held to the
    /// origin it's sent to, judged before anything opens; the endpoint opened in the operation that loaded it, its URL the
    /// send's alone.
    /// </summary>
    private async Task<Result<TResponse>> AimedAsync<TResponse>(ProviderRequest request, TenantEndpoint endpoint, ProviderAction action,
        Func<ProviderReply, Result<TResponse>> read, CancellationToken ct)
    {
        HoldToOperation(action, AmbientOperation.Current?.Descriptor);
        var unheld = request.Exchange is not null ? "an exchange"
            : request.Authenticating is { } byHand ? $"{byHand} set by WithHeader"
            : request.Credential is { Place: CredentialPlace.Client } ? "a connection's own OAuth client"
            : request.Credential is { Source: null, Place: not CredentialPlace.Signed } plain ? $"{plain}, made from text"
            : null;
        if (unheld is not null)
        {
            throw new InvalidOperationException(EndpointChecks.EndpointCredentialUnheld.Format(_provider.Name, action.Name, endpoint.Slot?.Connection ?? endpoint.Origin, unheld));
        }
        var opened = EndpointChecks.Open(endpoint, _protection, _provider.Name, action.Name);
        if (!opened.IsSuccess)
        {
            ProviderCall.Unopened(_log, null, _provider.Name, action.Name, endpoint.Slot!.Connection, opened.Error.Code);
            return opened.Error;
        }
        request = request.Aimed(opened.Value);
        if (request.Credential is { Source: not null } held)
        {
            var credential = Opened(held, action, opened.Value);
            if (!credential.IsSuccess)
            {
                return credential.Error;
            }
            request = request.Had(credential.Value);
        }
        using (_log.BeginScope(new Dictionary<string, object> { ["levee.provider.origin"] = opened.Value.Origin }))
        {
            return (await SendOnceAsync(request, action, read, token: null, ct)).Result;
        }
    }

    /// <summary>What the exchange handed back, and what's sent of it: the same unless it's sealed, opened for the send alone.</summary>
    private readonly record struct Had(ProviderCredential Handed, ProviderCredential Sent);

    private async Task<Result<Had>> HaveAsync(ProviderCredentialExchange exchange, ProviderCredential? refused, ProviderAction action, CancellationToken ct)
    {
        var had = await exchange(refused, ct);
        if (!had.IsSuccess)
        {
            ProviderCall.Unhad(_log, _provider.Name, action.Name, had.Error.Code, AmbientOperation.Current?.Descriptor.Name);
            return had.Error;
        }
        var credential = had.Value ?? throw new InvalidOperationException(ProviderChecks.ExchangeHadNone.Format(_provider.Name, action.Name));
        // What an exchange hands back is sent as one made by the action is: a connection's own client has a registration of
        // its own, and a sealed credential is opened as any is.
        if (credential.Place == CredentialPlace.Client)
        {
            throw new InvalidOperationException(ProviderChecks.ConnectionClientFromAnExchange.Format(_provider.Name, action.Name));
        }
        if (credential is { Place: CredentialPlace.Signed, Sources.Count: 0 })
        {
            return credential.Unset(_provider.Name, action.Name);
        }
        if (credential.Source is null)
        {
            return new Had(credential, credential);
        }
        return Opened(credential, action).Map(opened => new Had(credential, opened));
    }

    /// <param name="rehad">Whether a refusal of its credential is had again and sent once more: the first send of an exchange's.</param>
    /// <param name="retryOf">The send this one is sent again after, its credential refused.</param>
    private async Task<Sent<TResponse>> SendOnceAsync<TResponse>(ProviderRequest request, ProviderAction action,
        Func<ProviderReply, Result<TResponse>> read, BearerToken? token, CancellationToken ct, ProviderBody? written = null, bool rehad = false,
        Sent<TResponse>? retryOf = null)
    {
        var running = AmbientOperation.Current;
        var operation = running?.Descriptor;
        HoldToOperation(action, operation);
        if (action.Billed && running?.Scope.Parent is not null)
        {
            throw new InvalidOperationException(ProviderChecks.BilledAtParentLevel.Format(_provider.Name, action.Name, operation!.Name));
        }
        var context = running as OperationContext;
        if (context is { Discarding: true } && (action.Billed || action.Acts != Acts.Reads))
        {
            throw new InvalidOperationException(ProviderChecks.SentFromDiscard.Format(_provider.Name, action.Name,
                action.Billed ? "is billed" : $"changes the vendor's state (Acts.{action.Acts})", context.Descriptor.Name));
        }
        // What changes the vendor is held to its job's deadline: past it, nothing is recorded or sent.
        var deadline = action.Acts == Acts.Reads ? null : context?.Deadline;
        if (deadline is { } due && _time.GetUtcNow() > due)
        {
            return new(ProviderCall.DeadlinePassed(_provider.Name, action.Name), false, "", null);
        }
        var address = (request.Opened is { } aimed ? new Uri(aimed.Origin) : _http.BaseAddress) ?? throw new InvalidOperationException(
            $"{_provider.Name}'s base address isn't set: set it where it's registered, AddLeveeProvider<{typeof(TClient).Name}>(http => http.BaseAddress = ...).");
        var sendId = action.Billed ? Guid.CreateVersion7() : (Guid?)null;
        var snapshot = request.Snapshot(address, _provider.Wire, action, _provider.Name, sendId, token?.Issued.Value, written);
        var recorded = Recorded(action, running, sendId, snapshot.Connection, retryOf?.SendId);
        var before = Activity.Current;
        // Started and stopped as the dispatcher's spans are, so a listener that throws is logged and never the vendor's answer.
        var activity = Telemetry.Start($"{_provider.Name} {action.Name}", links: null, before, _log, ActivityKind.Client);
        try
        {
            var call = new ProviderCall(_provider, action, snapshot, operation?.Name, activity, _log, _time, recorded?.Id.ToString()) { Deadline = deadline };
            if (retryOf is { } refusedSend)
            {
                call.RetryOf(refusedSend.Call);
            }
            if (recorded is { } send && await _ledger!.SendingAsync(send, running, ct) is { } unrecorded)
            {
                // Nothing left: a send is made only once its record has committed.
                call.Ended(Result<TResponse>.Failure(unrecorded));
                return new(unrecorded, false, call.Id, null);
            }
            var ended = recorded is null ? null : new BilledSendEnd(BilledOutcome.Failed, null, LeveeErrors.Internal, true, 0);
            try
            {
                var (result, tokenRefused) = await ExchangeAsync(call, read, token, ct);
                ended = Ended(call, result.IsSuccess ? null : result.Error.Code);
                var refused = tokenRefused || (rehad && ProviderCall.RefusedCredential(result));
                if (tokenRefused)
                {
                    call.TokenRefused();
                }
                else if (refused)
                {
                    call.Rehad();
                }
                else
                {
                    call.Ended(result);
                }
                return new(result, refused, call.Id, recorded?.Id);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                ended = Ended(call, LeveeErrors.Cancelled);
                call.Cancelled();
                throw;
            }
            catch
            {
                // A bug (the read's, a handler's): the span ends saying so, and the dispatcher answers it.
                ended = Ended(call, LeveeErrors.Internal);
                call.Faulted();
                throw;
            }
            finally
            {
                if (recorded is { } sent)
                {
                    await _ledger!.SentAsync(sent.Id, ended!, running);
                }
            }
        }
        finally
        {
            Telemetry.Stop(activity, before, _log);
        }
    }

    /// <summary>
    /// A billed send's record, to commit before anything leaves, under the operation whose handler sends it. Outside any
    /// handler there's no operation or scope to hold it to, so it's refused, unless what records it is a test's.
    /// </summary>
    private BilledSendStart? Recorded(ProviderAction action, ICallContext? running, Guid? sendId, string? connection, Guid? retryOf)
    {
        if (!action.Billed)
        {
            return null;
        }
        if (running is null && _ledger?.RecordsOutsideOperations != true)
        {
            throw new InvalidOperationException(ProviderChecks.BilledOutsideOperation.Format(_provider.Name, action.Name));
        }
        return _ledger is null
            ? throw new InvalidOperationException(ProviderChecks.BilledUnrecordable.Format(_provider.Name, action.Name, running!.Descriptor.Name))
            : new BilledSendStart(sendId!.Value, _provider.Name, action.Name, connection, retryOf);
    }

    /// <summary>
    /// How a send ended, as its record keeps it: answered when its last attempt reached the wire and was answered, whatever came
    /// of the answer but its credential refused, which reconciliation tells apart from any other status; unsent when a
    /// handler of the app's answered it before the wire (from its cache).
    /// </summary>
    private static BilledSendEnd Ended(ProviderCall call, string? failure) => (call.WireStatus, call.MayHaveReached, call.Status) switch
    {
        // What the vendor answered at the wire, whatever a handler made of it for the caller.
        ({ } vendor, _, _) => new BilledSendEnd(BilledOutcome.Answered, vendor, failure == LeveeErrors.ProviderCredentialRefused ? failure : null,
            MayHaveReached: true, call.Attempts),
        // Handed to the wire and never answered there, whatever a handler answered after (a cache's fallback).
        // Its caller's cancellation is its own to name: the wire sees it as any other cancelled exchange.
        (null, true, _) => new BilledSendEnd(BilledOutcome.Failed, null, (failure == LeveeErrors.Cancelled ? failure : call.WireFailure) ?? failure ?? LeveeErrors.Internal,
            MayHaveReached: true, call.Attempts),
        (null, false, { } answered) => new BilledSendEnd(BilledOutcome.Unsent, answered, null, MayHaveReached: false, call.Attempts),
        _ => new BilledSendEnd(BilledOutcome.Failed, null, failure ?? LeveeErrors.Internal, MayHaveReached: false, call.Attempts),
    };

    /// <summary>
    /// Refused: the vendor answered 401 to a token that may be had again, so the action's read isn't handed it; a 401 to one
    /// had afresh is the client refused, answered without the read too.
    /// </summary>
    private async Task<(Result<TResponse> Result, bool Refused)> ExchangeAsync<TResponse>(ProviderCall call, Func<ProviderReply, Result<TResponse>> read,
        BearerToken? token, CancellationToken ct)
    {
        using var message = call.Request.Message();
        message.Options.Set(ProviderCall.Key, call);
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested) && call.Failure(e) is { } failure)
        {
            return (failure, false);
        }
        // Past the send's own failures: whatever the action's read throws is its bug, never the vendor's.
        using (response)
        {
            if (call.Refused(response) is { } refused)
            {
                return (refused, false);
            }
            // The vendor's own 401, as the wire saw it: one a handler of the app's made is no refusal of the token.
            if (token is not null && call.WireStatus == 401)
            {
                // Let go as the wire answers, before its record is kept: no send takes a token the vendor refused, a
                // replacement's included.
                token.Tokens.Refuse(token.Issued);
                if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    return token.Again
                        ? (call.CredentialRefused(response.StatusCode, "its client-credentials token, which is had again"), true)
                        : (call.CredentialRefused(response.StatusCode, "a client-credentials token had afresh"), false);
                }
            }
            return (read(new ProviderReply(call, response, await response.Content.ReadAsByteArrayAsync(ct))), false);
        }
    }

    /// <summary>
    /// An action that changes the vendor's state is sent only from an operation that says it acts outside the platform
    /// (<see cref="Effects.External"/>): the catalog is what an operation is known by, and one that charges, messages or
    /// deletes says so there, however harmless its repeat. Held before anything is sent, so an admission or an access policy
    /// (no operation is current there) changes nothing at a vendor either.
    /// </summary>
    private void HoldToOperation(ProviderAction action, OperationDescriptor? operation)
    {
        if (action.Acts == Acts.Reads || (operation is not null && operation.Effects.HasFlag(Effects.External)))
        {
            return;
        }
        throw new InvalidOperationException(ProviderChecks.ActsOutsideExternal.Format(_provider.Name, action.Name, action.Acts,
            operation is null ? "is sent outside any operation's handler" : $"{operation.Name} doesn't declare Effects.External"));
    }

    /// <summary>The token a send carries, and whether a 401 to it is had again (the first send) or the client refused (the second).</summary>
    private sealed record BearerToken(ClientCredentialsToken Issued, bool Again, ProviderClientCredentials Tokens)
    {
        public override string ToString() => "a bearer token";
    }

    /// <summary>One send's end: its result, whether its credential was refused and is had again, its call's id and its billed send's.</summary>
    private sealed record Sent<TResponse>(Result<TResponse> Result, bool Refused, string Call, Guid? SendId);

    private static Result<TResponse> Succeeded<TResponse>(ProviderReply reply)
        where TResponse : notnull =>
        (int)reply.Status is >= 200 and < 300 ? reply.Read<TResponse>() : reply.Unexpected();
}
