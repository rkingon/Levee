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
public sealed partial class ProviderClient<TClient>
    where TClient : class
{
    private readonly HttpClient _http;

    // Read once, as the factory's configuration left it: every check of where a credential may go, and every request's address,
    // is this one value, never the client's property read again after an await.
    private readonly Uri? _address;
    private readonly ProviderRegistration _provider;
    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private readonly IBilledSendLedger? _ledger;
    private readonly Lazy<ProviderClientCredentials>? _tokens;
    private readonly Microsoft.AspNetCore.DataProtection.IDataProtectionProvider? _protection;
    private readonly ConnectionClients? _connections;
    private readonly Func<Uri?>? _registered;
    private readonly CredentialOpeningsTold? _told;
    private readonly ObservedEvents? _events;
    private readonly ProviderCaller? _caller;
    private readonly IOnceLedger? _once;
    private readonly IJobReach? _reach;
    private readonly ProviderGrants? _grants;
    private readonly IVendorKeyring? _keyring;
    private readonly ProviderDev? _dev;
    private readonly KeptServices? _kept;

    /// <param name="caller">Who its sends are metered as where no handler runs (a token's exchange, on no caller's time); else the handler's call.</param>
    internal ProviderClient(HttpClient http, ProviderRegistration provider, ILogger log, TimeProvider time, IBilledSendLedger? ledger = null,
        Lazy<ProviderClientCredentials>? tokens = null, Microsoft.AspNetCore.DataProtection.IDataProtectionProvider? protection = null,
        ConnectionClients? connections = null, Func<Uri?>? registered = null, CredentialOpeningsTold? told = null, ObservedEvents? events = null,
        ProviderCaller? caller = null, IOnceLedger? once = null, IJobReach? reach = null, ProviderGrants? grants = null, IVendorKeyring? keyring = null,
        ProviderDev? dev = null, KeptServices? kept = null)
    {
        _kept = kept;
        _dev = dev;
        _keyring = keyring;
        _grants = grants;
        _once = once;
        _reach = reach;
        _told = told;
        _events = events;
        _caller = caller;
        _protection = protection;
        _connections = connections;
        _registered = registered;
        _http = http;
        _address = http.BaseAddress;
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
        var declared = Unprobed(ProviderActions<TClient>.Find(action));
        if (typeof(TResponse) != typeof(Unit))
        {
            VendorRecords.Hold(typeof(TResponse));
        }
        return SendAsync(request, declared, Succeeded<TResponse>, ct);
    }

    /// <summary>
    /// Sends <paramref name="request"/> as the <see cref="Acts.Once"/> action it's called from, under the marker its key names,
    /// and reads a 2xx's body as <typeparamref name="TResponse"/> (<c>Unit</c> for none). Where the marker says an earlier send
    /// may have landed, <paramref name="landed"/> reads the vendor instead, sending nothing but reads: what it found is
    /// answered, and only <see cref="Landing{T}.Absent"/> sends again.
    /// </summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The action is the compiler's to fill (CallerMemberName) and refused written by hand (LEVEE023), so no call binds to it.")]
    public Task<Result<TResponse>> SendAsync<TResponse>(ProviderRequest request, Func<CancellationToken, Task<Result<Landing<TResponse>>>> landed, CancellationToken ct,
        [CallerMemberName] string action = "")
        where TResponse : notnull
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(landed);
        var declared = Probed(ProviderActions<TClient>.Find(action));
        if (typeof(TResponse) != typeof(Unit))
        {
            VendorRecords.Hold(typeof(TResponse));
        }
        return SendAsync(request.Probed(new OnceRun<TResponse>(landed)), declared, Succeeded<TResponse>, ct);
    }

    /// <summary>
    /// Sends <paramref name="request"/> as the <see cref="Acts.Once"/> action it's called from, as the overload with a read does,
    /// under the marker its key names, <paramref name="landed"/> read where an earlier send may have landed.
    /// </summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The action is the compiler's to fill (CallerMemberName) and refused written by hand (LEVEE023), so no call binds to it.")]
    public Task<Result<TResponse>> SendAsync<TResponse>(ProviderRequest request, Func<ProviderReply, Result<TResponse>> read,
        Func<CancellationToken, Task<Result<Landing<TResponse>>>> landed, CancellationToken ct, [CallerMemberName] string action = "")
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(landed);
        return SendAsync(request.Probed(new OnceRun<TResponse>(landed)), Probed(ProviderActions<TClient>.Find(action)), read, ct);
    }

    /// <summary>
    /// The provider's pipeline as an <see cref="HttpClient"/>, for its vendor's SDK alone: handed straight to the SDK (its
    /// constructor, or returned from its HTTP client factory), never kept or sent through. Each request the SDK makes goes
    /// through this client as the action whose SDK call is running (<see cref="SendAsync{T}(Func{CancellationToken, Task{Result{T}}}, CancellationToken, string)"/>),
    /// with its timeouts, retries, failures, records and logs; one made outside any such call is never sent. It holds no
    /// connection: an SDK that caches it, or disposes it, changes nothing. Set the SDK's own retries off (Levee's are the call's).
    /// </summary>
    public HttpClient Transport() => new(new SdkTransport(_provider, _time)) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>
    /// Makes <paramref name="call"/>, one call of the vendor's SDK over <see cref="Transport"/>, as the action it's called from:
    /// the one request it sends is that action's, sent and retried as a typed request is. Whatever Levee doesn't answer (a 2xx,
    /// a 4xx but 401) is the SDK's to read, its exceptions the call's to map; what Levee answers (a rate limit, the vendor
    /// unavailable, a refused credential, a redirect) is the send's answer, whatever the SDK made of it.
    /// </summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The action is the compiler's to fill (CallerMemberName) and refused written by hand (LEVEE023), so no call binds to it.")]
    public Task<Result<T>> SendAsync<T>(Func<CancellationToken, Task<Result<T>>> call, CancellationToken ct, [CallerMemberName] string action = "") =>
        SdkAsync(call, null, ProviderActions<TClient>.Find(action), ct);

    /// <summary>
    /// Makes <paramref name="call"/> as the <see cref="Acts.ByKey"/> action it's called from, as the overload without a key
    /// does, keyed by <paramref name="key"/>, the send id: <paramref name="call"/> is handed the key the vendor is sent, made of
    /// the send id and the operation's scope, to hand the SDK as its idempotency key, and the request the SDK builds is held to
    /// carry it, once, where the action declares it goes.
    /// </summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The action is the compiler's to fill (CallerMemberName) and refused written by hand (LEVEE023), so no call binds to it.")]
    public async Task<Result<T>> SendAsync<T>(Func<string, CancellationToken, Task<Result<T>>> call, string key, CancellationToken ct, [CallerMemberName] string action = "")
    {
        ArgumentNullException.ThrowIfNull(call);
        VendorKey.Hold(key, nameof(key));
        var declared = ProviderActions<TClient>.Find(action);
        var vendorKey = key;
        if (declared.Acts == Acts.ByKey && !_provider.Options.UnscopedKeys)
        {
            // Made before the SDK builds its request, which it may sign: the request is never rewritten after.
            var running = AmbientOperation.Current;
            HoldToOperation(declared, running?.Descriptor);
            var made = await VendorKeyAsync(declared, running!, key, ct);
            if (!made.IsSuccess)
            {
                return made.Error;
            }
            vendorKey = made.Value;
        }
        return await SdkAsync(t => call(vendorKey, t), key, declared, ct);
    }

    /// <summary>
    /// Makes <paramref name="call"/>, one call of the vendor's SDK over <see cref="Transport"/>, as the <see cref="Acts.Once"/>
    /// action it's called from, under the marker <paramref name="key"/>, the send id, names: the key is the marker's alone, sent
    /// nowhere by Levee. Where the marker says an earlier send may have landed, the SDK's request isn't sent and
    /// <paramref name="landed"/> reads the vendor instead, sending nothing but reads: what it found is answered, whatever the SDK
    /// made of its call, and there only <see cref="Landing{T}.Absent"/> sends again.
    /// </summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The action is the compiler's to fill (CallerMemberName) and refused written by hand (LEVEE023), so no call binds to it.")]
    public Task<Result<T>> SendAsync<T>(Func<CancellationToken, Task<Result<T>>> call, string key, Func<CancellationToken, Task<Result<Landing<T>>>> landed, CancellationToken ct,
        [CallerMemberName] string action = "")
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(landed);
        VendorKey.Hold(key, nameof(key));
        return SdkAsync(call, key, Probed(ProviderActions<TClient>.Find(action)), ct, landed);
    }

    private async Task<Result<T>> SdkAsync<T>(Func<CancellationToken, Task<Result<T>>> call, string? key, ProviderAction action, CancellationToken ct,
        Func<CancellationToken, Task<Result<Landing<T>>>>? landed = null)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (action.Acts == Acts.Once && landed is null)
        {
            throw new InvalidOperationException(SdkChecks.Once.Format(_provider.Name, action.Name));
        }
        if (action.Acts == Acts.ByKey && key is null)
        {
            throw new InvalidOperationException(SdkChecks.KeyMissing.Format(_provider.Name, action.Name));
        }
        if (action.Acts is not (Acts.ByKey or Acts.Once) && key is not null)
        {
            throw new InvalidOperationException(ProviderChecks.KeyUnexpected.Format(_provider.Name, action.Name, action.Acts));
        }
        if (action.Kept is not null)
        {
            throw new InvalidOperationException(KeptChecks.KeptByAnotherOverload.Format(_provider.Name, action.Name, "is made by its SDK, which reads its own answer",
                "an action of its own over HTTP, vendor.SendAsync(<yourRequest>, static reply => reply.Read<YourRecord>().KeepFor(<yourTime>), ct)"));
        }
        HoldFromConsenting(action, request: null);
        // Before the SDK builds anything: what Development answers in its place may refuse the call here, before it can leave.
        _dev?.Hold(_provider, action, body: null, sdk: true);
        // What an earlier send made, where the marker's read finds it: the SDK can't be handed it, so it's answered past the SDK.
        Result<T>? earlier = null;
        using var stands = landed is null ? null : new HttpResponseMessage();
        var once = landed is null ? null : new OnceRun<HttpResponseMessage>(async t =>
        {
            var found = await landed(t);
            if (!found.IsSuccess)
            {
                return found.Error;
            }
            if (found.Value.Kind != LandingKind.Landed)
            {
                return found.Value.Kind == LandingKind.Absent ? Landing<HttpResponseMessage>.Absent : Landing<HttpResponseMessage>.Unknown;
            }
            earlier = found.Value.Value;
            return Levee.Landing.Of(stands!);
        }, typeof(T) != typeof(Unit) ? null : () =>
        {
            earlier = (T)(object)Unit.Value;
            return stands!;
        }, sdk: true);
        var sdk = new SdkCall(_provider, action, key, (request, read, t) => SendAsync(once is null ? request : request.Probed(once), action, read, t), stands, ct);
        Result<T> made;
        var succeeded = false;
        try
        {
            using var _ = sdk.Enter();
            try
            {
                made = await call(ct);
                succeeded = made.IsSuccess;
            }
            catch (Exception e) when ((sdk.Answered is not null || sdk.LandedBefore) && !(e is OperationCanceledException && ct.IsCancellationRequested))
            {
                return sdk.Answered is { } failed ? failed : earlier!.Value;
            }
        }
        finally
        {
            if (once is not null)
            {
                await once.EndAsync(succeeded);
            }
        }
        return sdk.LandedBefore ? earlier!.Value : sdk.Answered ?? made;
    }

    /// <summary>
    /// Sends <paramref name="request"/> as the action it's called from, its answer read as it arrives: a 2xx's server-sent
    /// events, each event's data read as <typeparamref name="TEvent"/>, one of the vendor's records. Retried only before its
    /// first byte; after it, held to <see cref="ProviderOptions.StreamIdleTimeout"/> and
    /// <see cref="ProviderOptions.MaxStreamBytes"/> in place of the call's total timeout and <see cref="ProviderOptions.MaxAnswerBytes"/>.
    /// </summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The action is the compiler's to fill (CallerMemberName) and refused written by hand (LEVEE023), so no call binds to it.")]
    public Task<Result<ProviderStream<TEvent>>> StreamAsync<TEvent>(ProviderRequest request, CancellationToken ct, [CallerMemberName] string action = "")
        where TEvent : notnull
    {
        ArgumentNullException.ThrowIfNull(request);
        var declared = Unstreamed(Unprobed(ProviderActions<TClient>.Find(action)));
        VendorRecords.Hold(typeof(TEvent));
        return SendAsync(request.Streamed(_provider.Options.MaxStreamBytes), declared,
            reply => (int)reply.Status is >= 200 and < 300 ? reply.Events<TEvent>() : reply.Unexpected(), ct);
    }

    /// <summary>
    /// Sends <paramref name="request"/> as the action it's called from, its answer read as it arrives, and has
    /// <paramref name="read"/> read whatever answer Levee doesn't answer itself: a 2xx taken as its events
    /// (<see cref="ProviderReply.Events{TEvent}(Func{ProviderEvent, EventRead{TEvent}}, bool)"/>), the action's own statuses read whole.
    /// </summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The action is the compiler's to fill (CallerMemberName) and refused written by hand (LEVEE023), so no call binds to it.")]
    public Task<Result<TResponse>> StreamAsync<TResponse>(ProviderRequest request, Func<ProviderReply, Result<TResponse>> read, CancellationToken ct,
        [CallerMemberName] string action = "")
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(read);
        return SendAsync(request.Streamed(_provider.Options.MaxStreamBytes), Unstreamed(Unprobed(ProviderActions<TClient>.Find(action))), read, ct);
    }

    private ProviderAction Unprobed(ProviderAction action) =>
        action.Acts == Acts.Once ? throw new InvalidOperationException(ProviderChecks.OnceUnprobed.Format(_provider.Name, action.Name)) : action;

    private ProviderAction Unstreamed(ProviderAction action) =>
        action.Kept is not null
            ? throw new InvalidOperationException(KeptChecks.KeptByAnotherOverload.Format(_provider.Name, action.Name, "is streamed, which no answer kept whole stands for",
                "an action of its own, sent whole: vendor.SendAsync(<yourRequest>, static reply => reply.Read<YourRecord>().KeepFor(<yourTime>), ct)"))
            : action;

    private ProviderAction Probed(ProviderAction action) =>
        action.Acts != Acts.Once ? throw new InvalidOperationException(ProviderChecks.ProbedNotOnce.Format(_provider.Name, action.Name, $"Acts.{action.Acts}")) : action;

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
        return SendAsync(request, Unprobed(ProviderActions<TClient>.Find(action)), read, ct);
    }

    /// <summary>
    /// Every send's one way in, a typed action's and a request taken from what isn't one (<see cref="ProviderRequest.TakenAsync"/>,
    /// as the declared <paramref name="action"/> it's sent in): held to reads where a once marker's read
    /// is running, then routed, recorded, sent and told as every send is; for an <see cref="Acts.Once"/> action, its marker
    /// ended once as the call ends, from what the wire said of its last send. Each request a taken send's maker makes is a
    /// call of its own, so a maker that retries (an SDK's own policy) is set not to: Levee's retries are the call's.
    /// </summary>
    internal async Task<Result<TResponse>> SendAsync<TResponse>(ProviderRequest request, ProviderAction action, Func<ProviderReply, Result<TResponse>> read,
        CancellationToken ct)
    {
        // Before a token is had or anything is recorded: a filter's send reaches nothing of the vendor's.
        HoldFromFilter(action);
        if (request.Watches && !_provider.Platform)
        {
            throw new InvalidOperationException(ProviderChecks.PlatformRead.Format(_provider.Name, action.Name, "ProviderRequest.Watch"));
        }
        if (Reconciling.Active && action.Acts != Acts.Reads)
        {
            throw new InvalidOperationException(EffectChecks.WhileReconciling.Format($"{_provider.Name} {action.Name} (Acts.{action.Acts})"));
        }
        if (!request.ContentWithin(_provider.Wire, _provider.Options.MaxRequestBytes))
        {
            return Error.Validation(LeveeErrors.ProviderRequestTooLarge,
                $"{_provider.Name} {action.Name}'s document is more bytes as written than {_provider.Name} sends in a call (ProviderOptions.MaxRequestBytes, {_provider.Options.MaxRequestBytes}). "
                + $"Fix: refuse a document this large where the app takes it; where {_provider.Name}'s contract takes it, raise MaxRequestBytes where its ProviderOptions are set (to at most 256 MiB); past that, send it in pieces by the vendor's resumable upload, an action per piece.");
        }
        HoldFromConsenting(action, request);
        // Once per call, before any claim, record or send; an SDK's request was held as its call began.
        if (request.Sdk is null)
        {
            _dev?.Hold(_provider, action, request.TypedBody, sdk: false);
        }
        if (request.KeptCall is { } kept)
        {
            Admit(kept, request, action);
        }
        // A long step's billed send ends with the step, whatever token its adapter passed: its wait for a credential, its record,
        // and an answer read after it returns (a stream). Never disposed, since that answer outlives this call: the step's end
        // cancels it, which lets it go.
        if (action.Billed && AmbientOperation.Current is null && LongStep.Current is { } step)
        {
            ct = CancellationTokenSource.CreateLinkedTokenSource(ct, step.Live).Token;
        }
        var since = DevProviderSteps.Begin();
        if (request.OnceRun is not { } once)
        {
            using var flow = request.KeptCall is null ? null : KeptFlow.Enter();
            try
            {
                return DevProviderSteps.Ended(_provider, action, since, await RoutedAsync(request, action, read, ct));
            }
            finally
            {
                request.KeptCall?.Fill?.End();
            }
        }
        var succeeded = false;
        try
        {
            var result = await RoutedAsync(request, action, read, ct);
            succeeded = result.IsSuccess;
            return DevProviderSteps.Ended(_provider, action, since, result);
        }
        finally
        {
            await once.EndAsync(succeeded);
        }
    }

    /// <summary>
    /// A send, authenticated by its client-credentials token where the provider is: had before anything is recorded or sent, and when the
    /// vendor answers 401 to it, had again and sent once more. A 401 says the vendor did nothing with the request, so the
    /// second is safe whatever the action does; each is a send of its own, recorded where the action is billed, the second
    /// as a retry of the first.
    /// </summary>
    private async Task<Result<TResponse>> RoutedAsync<TResponse>(ProviderRequest request, ProviderAction action, Func<ProviderReply, Result<TResponse>> read,
        CancellationToken ct)
    {
        HoldToSharedFill(request, action);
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
        if (request.Credential is { Place: CredentialPlace.Grant, Waiting: { } pending })
        {
            return await PendingAsync(request, pending, action, read, ct);
        }
        if (request.Credential is { Place: CredentialPlace.Grant } granted)
        {
            return await GrantedAsync(request, granted.Grant!, granted.Fence, action, read, ct);
        }
        if (_grants is not null)
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.GrantMissing.Format(_provider.Name, action.Name));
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
            return await TokenedAsync(request, action, read, () => _tokens.Value, client: null, ct);
        }
        if (request.Credential is { Source: not null } held)
        {
            var opened = Opened(held, action);
            if (!opened.IsSuccess)
            {
                return opened.Error;
            }
            if (request.KeptCall is { } kept)
            {
                kept.Loaded = held.Source;
                if (await KeptAsync<TResponse>(request, action, opened.Value, ct) is { } hit)
                {
                    return hit;
                }
            }
            request = request.Had(opened.Value);
        }
        else if (request.KeptCall is not null && await KeptAsync<TResponse>(request, action, null, ct) is { } hit)
        {
            return hit;
        }
        if (request.Exchange is { } exchange)
        {
            return await ExchangedAsync(request, exchange, action, read, ct);
        }
        return (await SendOnceAsync(request, action, read, token: null, ct, request.KeptCall?.Written)).Result;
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
        if (request.KeptCall is { } kept)
        {
            kept.Loaded = client.Source;
        }
        return await TokenedAsync(request.Connected(slot.Connection), action, read, () => connections.For(slot, client.Source.Ciphertext!),
            () => new ClientCredentials(connections.TokenEndpoint, id, secret), ct, connections.Resource);
    }

    /// <summary>
    /// A send authenticated by a client-credentials token: had before anything is recorded or sent, and when the vendor answers
    /// 401 to it, had again and sent once more, as a retry of the first. Where Development answers the provider itself, none
    /// is had: nothing it sends leaves, and no stand-in reads a credential.
    /// </summary>
    private async Task<Result<TResponse>> TokenedAsync<TResponse>(ProviderRequest request, ProviderAction action, Func<ProviderReply, Result<TResponse>> read,
        Func<ProviderClientCredentials> held, Func<ClientCredentials>? client, CancellationToken ct, Uri? resource = null)
    {
        var inProcess = _dev?.InProcess(_provider, action) == true;
        // Its resource held before the lookup, as a send holds it; a hit then has no token.
        var tokens = inProcess ? null : held();
        if (tokens is not null)
        {
            HoldResource(action, resource ?? tokens.Resource);
        }
        if (request.KeptCall is not null && await KeptAsync<TResponse>(request, action, null, ct) is { } hit)
        {
            return hit;
        }
        if (tokens is null)
        {
            return (await SendOnceAsync(request, action, read, token: null, ct, request.KeptCall?.Written)).Result;
        }
        // Written once, so the send after a 401 is the same bytes under the same key, whatever the record computes.
        var written = request.KeptCall?.Written ?? request.Written(_provider.Wire);
        ClientCredentialsToken? refused = null;
        Sent<TResponse>? first = null;
        while (true)
        {
            var token = await tokens.TokenAsync(refused, ct, client);
            if (!token.IsSuccess)
            {
                ProviderCall.Untokened(_log, _provider.Name, action.Name, ClientCredentialsTokenName, token.Error.Code, AmbientOperation.Current?.Descriptor.Name);
                return token.Error;
            }
            var issued = token.Value;
            var sent = await SendOnceAsync(request, action, read, new BearerToken(issued.Value, Again: refused is null, () => tokens.Refuse(issued), ClientCredentialsTokenName),
                ct, written, retryOf: first);
            if (!sent.Refused)
            {
                return sent.Result;
            }
            refused = token.Value;
            first = sent;
        }
    }

    private const string ClientCredentialsTokenName = "its client-credentials token";
    private const string GrantTokenName = "its OAuth grant's token";

    /// <summary>
    /// A send authenticated by the connection's OAuth grant: its token the store's decision, had before anything is recorded or
    /// sent and asked of the store again as each attempt is handed to the wire; when the vendor answers 401 to it, the
    /// issuance refused is refreshed and sent once more, as a retry of the first, under the same consent or not at all. Both
    /// acquisitions share one budget, the provider's total timeout from the call's start. A once marker of it is the
    /// consent's, so a reconnect to another account is another marker; its record and span name the row.
    /// </summary>
    private async Task<Result<TResponse>> GrantedAsync<TResponse>(ProviderRequest request, OAuthGrant grant, ConsentGeneration? fence, ProviderAction action,
        Func<ProviderReply, Result<TResponse>> read, CancellationToken ct)
    {
        HoldToOperation(action, AmbientOperation.Current?.Descriptor);
        if (_dev is { } dev && dev.InProcess(_provider, action))
        {
            throw new InvalidOperationException(ProviderDevChecks.GrantStoodIn.Format(_provider.Name, action.Name, $"DevUses.{dev.Way(_provider)}"));
        }
        var grants = _grants ?? throw new InvalidOperationException(AuthorizationCodeChecks.GrantUnregistered.Format(_provider.Name, action.Name));
        if (request.Authenticating is not null)
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.CredentialOfItsOwn.Format(_provider.Name, action.Name));
        }
        HoldResource(action, grants.Resource);
        var context = AmbientOperation.Current as OperationContext;
        var key = grants.Key(grant, action.Name, context);
        if (PolledConsent.Current is { } polled)
        {
            fence = polled.Fence(key, fence);
        }
        request = request.Connected(grant.Slot!.Connection);
        // Written once, so the send after a 401 is the same bytes under the same key, whatever the record computes.
        var written = request.Written(_provider.Wire);
        var started = _time.GetTimestamp();
        var had = await grants.HaveAsync(grant, key, context!, refused: null, started, action.Name, ct, fence);
        if (!had.IsSuccess)
        {
            ProviderCall.Untokened(_log, _provider.Name, action.Name, GrantTokenName, had.Error.Code, context!.Descriptor.Name);
            return had.Error;
        }
        var token = had.Value!;
        var first = await SendOnceAsync(Held(request, grants, key, token, context!), action, read,
            new BearerToken(token.Access.Value, Again: token.Again, null, GrantTokenName), ct, written, marker: token.Marker);
        if (!first.Refused)
        {
            return first.Result;
        }
        var again = await grants.HaveAsync(grant, key, context!, refused: token, started, action.Name, ct);
        if (!again.IsSuccess)
        {
            ProviderCall.Untokened(_log, _provider.Name, action.Name, GrantTokenName, again.Error.Code, context!.Descriptor.Name);
            return again.Error;
        }
        if (again.Value is not { } renewed)
        {
            return first.Result;
        }
        var retried = (await SendOnceAsync(Held(request, grants, key, renewed, context!), action, read,
            new BearerToken(renewed.Access.Value, Again: false, null, GrantTokenName), ct, written, retryOf: first, marker: renewed.Marker)).Result;
        // Its consent changed before the retry was handed over, which sent nothing: the first send's answer stands, as it does had earlier.
        return retried is { IsSuccess: false, Error.Code: LeveeErrors.ProviderConsentSuperseded } ? first.Result : retried;
    }

    private static ProviderRequest Held(ProviderRequest request, ProviderGrants grants, OAuthGrantKey key, GrantToken token, OperationContext context) =>
        request.Holding(store => grants.HandsAsync(key, token, context, store));

    private const string PendingTokenName = "its pending consent's token";

    /// <summary>
    /// A person consenting for a holder sends nothing of the holder's: Levee's own exchange of the consent's code, and the
    /// consent's reads of who consented, alone.
    /// </summary>
    private void HoldFromConsenting(ProviderAction action, ProviderRequest? request)
    {
        if (AmbientOperation.Current is { Scope.Consenting: true } consenting && !_provider.Grant
            && request?.Credential is not { Place: CredentialPlace.Grant, Waiting: not null })
        {
            throw new InvalidOperationException(HolderConsentChecks.ConsentingUses.Format(consenting.Descriptor.Name, consenting.Scope.Holder, $"send {_provider.Name} {action.Name}"));
        }
    }

    /// <summary>
    /// A consent's read of who consented, before the app decides on it: its token the pending one, had as the read's turn
    /// comes, in the operation that finished it, by an action that reads who consented, each such action once. One Levee
    /// handoff: resent only before the wire, never after a 401, and the consent asked again as it's handed over, so a newer
    /// consent, a disconnect or a row given another holder meanwhile sends nothing.
    /// </summary>
    private async Task<Result<TResponse>> PendingAsync<TResponse>(ProviderRequest request, PendingConsent pending, ProviderAction action,
        Func<ProviderReply, Result<TResponse>> read, CancellationToken ct)
    {
        HoldToOperation(action, AmbientOperation.Current?.Descriptor);
        if (_dev is { } dev && dev.InProcess(_provider, action))
        {
            throw new InvalidOperationException(ProviderDevChecks.GrantStoodIn.Format(_provider.Name, action.Name, $"DevUses.{dev.Way(_provider)}"));
        }
        var grants = _grants ?? throw new InvalidOperationException(AuthorizationCodeChecks.GrantUnregistered.Format(_provider.Name, action.Name));
        if (request.Authenticating is not null)
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.CredentialOfItsOwn.Format(_provider.Name, action.Name));
        }
        HoldResource(action, grants.Resource);
        var context = AmbientOperation.Current as OperationContext;
        grants.HoldPending(pending, action, context);
        using (await pending.EnterAsync(ct))
        {
            if (pending.State != PendingState.Pending || !pending.Reads(_provider.Name, action.Name))
            {
                throw new InvalidOperationException(AuthorizationCodeChecks.PendingReadTwice.Format(_provider.Name, action.Name, pending.Key.Row.Connection,
                    pending.State == PendingState.Pending ? "that read was sent already" : "the app decided on it"));
            }
            var had = await grants.StagedAsync(pending, context!, action.Name, ct);
            if (!had.IsSuccess)
            {
                ProviderCall.Untokened(_log, _provider.Name, action.Name, PendingTokenName, had.Error.Code, context!.Descriptor.Name);
                return had.Error;
            }
            request = request.Connected(pending.Key.Row.Connection).Holding(store => grants.StagedHandsAsync(pending, context!, store));
            return (await SendOnceAsync(request, action with { Unrepeatable = true }, read, new BearerToken(had.Value, Again: false, null, PendingTokenName), ct)).Result;
        }
    }

    /// <summary>
    /// The token is for the vendor the provider was registered for: a configuration of its named client after that can't move
    /// where it goes.
    /// </summary>
    private void HoldResource(ProviderAction action, Uri held)
    {
        if (!ProviderSnapshot.OnOrigin(_address, held))
        {
            throw new InvalidOperationException(ClientCredentialsChecks.ResourceMoved.Format(_provider.Name, action.Name, ClientCredentials.Shown(held),
                _address is { } moved ? ClientCredentials.Shown(moved) : "none"));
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
        if (endpoint is null && (_registered?.Invoke() is not { Scheme: "https" } registered || !ProviderSnapshot.OnOrigin(_address, registered)))
        {
            throw new InvalidOperationException(SealedChecks.SealedSentOffItsOrigin.Format(_provider.Name, action.Name, held.Connection,
                _address is { } address ? ClientCredentials.Shown(address) : "no base address"));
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
            : request.Credential is { Place: CredentialPlace.Grant } ? "a connection's OAuth grant"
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
        if (credential.Place is CredentialPlace.Client or CredentialPlace.Grant)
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

    /// <summary>
    /// The call whose scope a keyed action's key is made in, or null where the vendor is sent the key as handed: an
    /// <see cref="Acts.Once"/> action's is its marker's, kept per scope already.
    /// </summary>
    private ICallContext? Scoped(ProviderAction action, string? key, ICallContext? running) =>
        action.Acts == Acts.ByKey && key is not null && !_provider.Options.UnscopedKeys ? running : null;

    private async Task<Result<string>> VendorKeyAsync(ProviderAction action, ICallContext call, string sendId, CancellationToken ct)
    {
        var keyring = _keyring ?? throw new InvalidOperationException(VendorKeyChecks.NoKeyring.Format(_provider.Name, action.Name));
        var secret = await keyring.SecretAsync(call, ct);
        return secret.IsSuccess ? VendorKey.Of(secret.Value, call.Scope, sendId) : secret.Error;
    }

    /// <param name="rehad">Whether a refusal of its credential is had again and sent once more: the first send of an exchange's.</param>
    /// <param name="retryOf">The send this one is sent again after, its credential refused.</param>
    /// <param name="marker">What a once marker of it names in place of its connection: a grant's consent.</param>
    private async Task<Sent<TResponse>> SendOnceAsync<TResponse>(ProviderRequest request, ProviderAction action,
        Func<ProviderReply, Result<TResponse>> read, BearerToken? token, CancellationToken ct, ProviderBody? written = null, bool rehad = false,
        Sent<TResponse>? retryOf = null, string? marker = null)
    {
        var since = DevProviderSteps.Mark();
        var running = AmbientOperation.Current;
        var operation = running?.Descriptor;
        HoldToOperation(action, operation);
        // A long step's adapter, where no operation runs: its billed send is recorded for the step's process.
        var step = running is null && action.Billed ? LongStep.Current : null;
        var billedFor = !action.Billed ? null : running is not null ? BilledFor.Of(running) : step is not null ? BilledFor.Of(step) : null;
        if (billedFor is { Scope.Parent: not null })
        {
            throw new InvalidOperationException(ProviderChecks.BilledAtParentLevel.Format(_provider.Name, action.Name,
                billedFor.Step is null ? billedFor.Operation : billedFor));
        }
        var context = running as OperationContext;
        if (context is { Discarding: true } && (action.Billed || action.Acts != Acts.Reads))
        {
            throw new InvalidOperationException(ProviderChecks.SentFromDiscard.Format(_provider.Name, action.Name,
                action.Billed ? "is billed" : $"changes the vendor's state (Acts.{action.Acts})", context.Descriptor.Name));
        }
        // What changes the vendor is held to its job's deadline: past it, nothing is recorded or sent.
        var deadline = action.Acts == Acts.Reads && !action.Unrepeatable ? null : context?.Deadline;
        if (deadline is { } due && _time.GetUtcNow() > due)
        {
            return new(ProviderCall.DeadlinePassed(_provider.Name, action.Name), false, "", null);
        }
        var address = (request.Opened is { } aimed ? new Uri(aimed.Origin) : _address) ?? throw new InvalidOperationException(
            $"{_provider.Name}'s base address isn't set: set it where it's registered, AddLeveeProvider<{typeof(TClient).Name}>(http => http.BaseAddress = ...).");
        string? vendorKey = null;
        if (Scoped(action, request.Key, running) is { } scope)
        {
            var made = await VendorKeyAsync(action, scope, request.Key!, ct);
            if (!made.IsSuccess)
            {
                return new(made.Error, false, "", null);
            }
            vendorKey = made.Value;
        }
        var sendId = action.Billed ? Guid.CreateVersion7() : (Guid?)null;
        var snapshot = request.Snapshot(address, _provider.Wire, action, _provider.Name, sendId, token?.Value, written, vendorKey);
        var once = action.Acts == Acts.Once ? request.OnceRun as OnceRun<TResponse> ?? throw new InvalidOperationException(ProviderChecks.OnceUnprobed.Format(_provider.Name, action.Name)) : null;
        // Claimed once per call, before anything is recorded or sent: a send after a refused credential is under the same claim.
        if (once is { Held: null } && await OpenAsync(once, request.Key!, marker ?? snapshot.Connection, snapshot.Endpoint?.Origin, action,
            context ?? throw new InvalidOperationException(ProviderChecks.OnceUnrecordable.Format(_provider.Name, action.Name, operation!.Name)), ct) is { } answered)
        {
            return new(answered, false, "", null);
        }
        var recorded = Recorded(action, billedFor, sendId, snapshot.Connection, retryOf?.SendId, snapshot.Endpoint?.Origin);
        var before = Activity.Current;
        // Started and stopped as the dispatcher's spans are, so a listener that throws is logged and never the vendor's answer.
        var activity = Telemetry.Start($"{_provider.Name} {action.Name}", links: null, before, _log, ActivityKind.Client);
        OpenAnswer? opened = null;
        try
        {
            var call = new ProviderCall(_provider, action, snapshot, operation?.Name, activity, _log, _time, recorded?.Id.ToString(), request.Started)
            {
                Scope = request.Sdk,
                Answer = (request.StreamCap is { } cap ? AnswerRead.Stream(cap, _provider.Options.MaxAnswerBytes) : AnswerRead.Whole(_provider.Options.MaxAnswerBytes)) with { Bodiless = snapshot.Method == HttpMethod.Head },
                Deadline = deadline,
                Sending = ct,
                Events = _events,
                Caller = _caller ?? AmbientOperation.Metered ?? LongStep.Current?.Metered,
                Once = once,
                Held = request.Held,
                Send = retryOf?.Send ?? new(),
                Reads = ReadBy<TResponse>(read),
                // A billed send and a once marker already say what they reached; a read reaches nothing that matters to an end.
                Reach = !action.Billed && action.Acts is Acts.ByKey or Acts.Idempotently && context is { Job: { Attempted: not null } job } && _reach is { } reach
                    ? t => reach.ReachAsync(context, job, t)
                    : null,
            };
            if (retryOf is { } refusedSend)
            {
                call.RetryOf(refusedSend.Call);
            }
            if (recorded is { } send && await _ledger!.SendingAsync(send, billedFor, ct) is { } unrecorded)
            {
                // Nothing left: a send is made only once its record has committed.
                call.Ended(Result<TResponse>.Failure(unrecorded));
                return new(unrecorded, false, call.Id, null);
            }
            if (recorded is { } billed)
            {
                context?.Billed(new SavedSend(billed.Id, billed.Provider, billed.Action));
            }
            var ended = recorded is null ? null : new BilledSendEnd(BilledOutcome.Failed, null, LeveeErrors.Internal, true, 0);
            OnceState? landing = null;
            try
            {
                (var result, var tokenRefused, opened) = await ExchangeAsync(call, read, token, end => Ending(call, end, activity, before), ct);
                ended = Ended(call, result.IsSuccess ? null : result.Error.Code);
                // A send whose streamed answer opened is never sent again: its refusal is the call's answer.
                // Sent again only for a refusal the vendor made at the wire: a handler's rewrite of its answer is the call's answer.
                var refused = !call.Send.Opened && (tokenRefused || (rehad && ProviderCall.RefusedCredential(result) && call.ReadStatus == call.WireStatus));
                if (once is not null)
                {
                    landing = Landing(call, ProviderCall.RefusedCredential(result));
                    // Sent again only where the wire proved it wasn't acted on: a 2xx a handler made a refusal of landed.
                    refused &= landing == OnceState.Unsent;
                }
                if (tokenRefused && refused)
                {
                    call.TokenRefused(token!.Kind);
                }
                else if (refused)
                {
                    call.Rehad();
                }
                else if (opened is null)
                {
                    call.Ended(result);
                }
                if (!refused)
                {
                    await KeepAsync(request, action, call, result, recorded?.Id, ct);
                }
                return new(result, refused, call.Id, recorded?.Id) { Send = call.Send };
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
                if (once is not null)
                {
                    // Thrown past the wire's answer (a handler's, the read's, the caller's cancellation): what the wire said stands.
                    once.Last = landing ?? Landing(call, credentialRefused: false);
                }
                request.Seen?.Saw(call);
                DevProviderSteps.Sent(call, since);
                if (recorded is { } sent)
                {
                    await _ledger!.SentAsync(sent.Id, ended!, billedFor);
                    Telemetry.BilledSend(_provider.Name, action.Name, ended!.Outcome, ended.MayHaveReached, _log);
                }
            }
        }
        catch when (opened is not null)
        {
            // Never handed on: its call ends here, as its answer is let go.
            opened.Dispose();
            throw;
        }
        finally
        {
            // An answer handed on open ends its call itself (Ending).
            if (opened is null)
            {
                Telemetry.Stop(activity, before, _log);
            }
        }
    }

    /// <summary>How an answer handed on open ended its call: its span's outcome told and the span stopped, once, wherever it ends.</summary>
    private void Ending(ProviderCall call, AnswerEnd end, Activity? activity, Activity? before)
    {
        call.StreamEnded();
        if (end.Cancelled)
        {
            call.Cancelled();
        }
        else if (end.Failure is { } failure)
        {
            if (call.Failure(failure) is { } error)
            {
                call.Ended(Result<Unit>.Failure(error));
            }
            else
            {
                call.Faulted();
            }
        }
        else
        {
            call.Ended(Result<Unit>.Success(Unit.Value));
        }
        Telemetry.Stop(activity, before, _log);
    }

    /// <summary>
    /// What the wire says of an <see cref="Acts.Once"/> send: landed on the vendor's own 2xx, whatever a handler made of it;
    /// unsent where nothing was handed over, or the vendor refused to take it (a 401, a 403 its read said was its credential's, a
    /// 429), which it didn't act on; pending, for a later run's read, on anything else. A 429 is a refusal only where
    /// it answers the one request the attempt sent (<see cref="ProviderAttempt.Refusable"/>).
    /// </summary>
    private static OnceState Landing(ProviderCall call, bool credentialRefused) => call.WireStatus switch
    {
        _ when !call.EverReached => OnceState.Unsent,
        >= 200 and < 300 => OnceState.Landed,
        401 => OnceState.Unsent,
        429 when call.Refusable => OnceState.Unsent,
        403 when credentialRefused => OnceState.Unsent,
        _ => OnceState.Pending,
    };

    /// <summary>
    /// An <see cref="Acts.Once"/> call's marker claimed, or what's answered instead: an earlier send's value where its read
    /// finds it landed, and nothing sent; the read saying it's absent claims it again, to send, once what the earlier run handed
    /// over can no longer reach the vendor (its call's whole timeout from the hand-off). Null once it's claimed.
    /// </summary>
    private async Task<Result<TResponse>?> OpenAsync<TResponse>(OnceRun<TResponse> once, string key, string? connection, string? origin, ProviderAction action,
        OperationContext call, CancellationToken ct)
    {
        var effect = $"{_provider.Name} {action.Name}";
        var ledger = _once ?? throw new InvalidOperationException(ProviderChecks.OnceUnrecordable.Format(_provider.Name, action.Name, call.Descriptor.Name));
        // Past the call's own timeout, and a send after a refused credential's: a run that still holds it then has given up its answer.
        var lease = 2 * _provider.Options.TotalTimeout;
        var found = await ledger.ClaimAsync(new OnceStart(effect, key, connection, origin, lease), call, ct);
        switch (found.Found)
        {
            case OnceFound.Claimed:
                once.Open(ledger, call, new OnceHeld(found.Id, found.Claim!.Value), lease, _provider.Options.TotalTimeout);
                return null;
            case OnceFound.InFlight:
                return OnceAnswers.InFlight(effect);
        }
        if (found.Moved(connection, origin))
        {
            return OnceAnswers.Moved(effect);
        }
        var landing = await Reconciling.RunAsync(once.Landed, ct);
        if (!landing.IsSuccess)
        {
            return landing.Error;
        }
        if (landing.Value.Kind == LandingKind.Landed)
        {
            if (found.Found == OnceFound.Reconcile)
            {
                await ledger.EndAsync(found.Id, null, OnceState.Landed, call);
            }
            return Result<TResponse>.Success(landing.Value.Value);
        }
        if (found.Found == OnceFound.Landed)
        {
            if (landing.Value.Kind == LandingKind.Unknown && once.Nothing is { } nothing)
            {
                return Result<TResponse>.Success(nothing());
            }
            return Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, $"{effect} landed under its key, and its read didn't find what it made, which isn't its contract.");
        }
        if (landing.Value.Kind == LandingKind.Unknown)
        {
            return OnceAnswers.MayHaveActed(effect, "its read couldn't tell whether it landed");
        }
        var held = await ledger.ReclaimAsync(found, lease, call, ct);
        if (held is null)
        {
            return OnceAnswers.InFlight(effect);
        }
        once.Open(ledger, call, held, lease, _provider.Options.TotalTimeout);
        return null;
    }

    /// <summary>
    /// A billed send's record, to commit before anything leaves, under the operation whose handler sends it or the long step
    /// whose adapter does. Outside both there's no operation, process or scope to hold it to, so it's refused, unless what
    /// records it is a test's.
    /// </summary>
    private BilledSendStart? Recorded(ProviderAction action, BilledFor? billedFor, Guid? sendId, string? connection, Guid? retryOf, string? origin)
    {
        if (!action.Billed)
        {
            return null;
        }
        if (billedFor is null && _ledger?.RecordsOutsideOperations != true)
        {
            throw new InvalidOperationException(ProviderChecks.BilledOutsideOperation.Format(_provider.Name, action.Name));
        }
        return _ledger is null
            ? throw new InvalidOperationException(ProviderChecks.BilledUnrecordable.Format(_provider.Name, action.Name, billedFor))
            : new BilledSendStart(sendId!.Value, _provider.Name, action.Name, connection, retryOf, origin);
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
    /// <remarks>
    /// A streamed call's 2xx is handed to the read unread, to take with <see cref="ProviderReply.Open"/>: then the response
    /// isn't disposed here, and its end is told to <paramref name="ending"/> as it comes. Any other answer of a streamed call
    /// was read whole within its attempt, as a refusal's body is a record.
    /// </remarks>
    private async Task<(Result<TResponse> Result, bool Refused, OpenAnswer? Opened)> ExchangeAsync<TResponse>(ProviderCall call, Func<ProviderReply, Result<TResponse>> read,
        BearerToken? token, Action<AnswerEnd> ending, CancellationToken ct)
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
            return (failure, false, null);
        }
        finally
        {
            // Whatever a handler of the app's still holds of it (a forward it started and didn't await) never leaves now.
            call.End();
        }
        // Past the send's own failures: whatever the action's read throws is its bug, never the vendor's.
        OpenAnswer? opened = null;
        try
        {
            if (call.Refused(response) is { } refused)
            {
                return (refused, false, null);
            }
            // The vendor's own 401, as the wire saw it: one a handler of the app's made is no refusal of the token.
            if (token is not null && call.WireStatus == 401)
            {
                // Let go as the wire answers, before its record is kept: no send takes a token the vendor refused, a
                // replacement's included.
                token.Refuse?.Invoke();
                if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    return token.Again
                        ? (call.CredentialRefused(response.StatusCode, $"{token.Kind}, which is had again"), true, null)
                        : (call.CredentialRefused(response.StatusCode, $"{token.Kind}, had afresh"), false, null);
                }
            }
            if (call.Answer.Streamed && (int)response.StatusCode is >= 200 and < 300)
            {
                var content = response.Content as CappedContent
                    ?? throw new System.Diagnostics.UnreachableException("A streamed call's answer is held capped by the provider's handlers.");
                var reply = new ProviderReply(call, response);
                call.ReadStatus = (int)response.StatusCode;
                var answered = read(reply);
                // Its end is its holder's only once the read has handed it on: one the read refused ends with the send. A holder
                // that judges the end itself (a stream of events) is handed it to tell, and is what the read answers.
                if (answered.IsSuccess && reply.Opened is { } handed)
                {
                    if (handed.Holder is not null && !ReferenceEquals(handed.Holder, answered.Value))
                    {
                        throw new InvalidOperationException(ProviderChecks.StreamDropped.Format(_provider.Name, call.Action.Name));
                    }
                    opened = handed;
                    content.HandedOn(handed.Holder?.HandedOn(ending) ?? ending);
                }
                return (answered, false, opened);
            }
            // Bounded here too: a handler of the app's may have answered, or replaced the body, after the wire's read.
            var body = await call.Answer.ReadAsync(response.Content, ct);
            if (body is null)
            {
                return (call.TooLarge(call.Answer.WholeCap), false, null);
            }
            call.ReadStatus = (int)response.StatusCode;
            // Answered as sent by Development without sending (DevUses.Drop): a Unit action succeeds, whatever status its read takes.
            if (typeof(TResponse) == typeof(Unit) && call.Dropped is { } dropped && ReferenceEquals(dropped, response) && response.StatusCode == System.Net.HttpStatusCode.OK)
            {
                return ((Result<TResponse>)(object)Result<Unit>.Success(Unit.Value), false, null);
            }
            return (read(new ProviderReply(call, response, body)), false, null);
        }
        finally
        {
            if (opened is null)
            {
                response.Dispose();
            }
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
        HoldFromFilter(action);
        if (action.Acts == Acts.Reads || (operation is not null && operation.Effects.HasFlag(Effects.External)))
        {
            return;
        }
        throw new InvalidOperationException(ProviderChecks.ActsOutsideExternal.Format(_provider.Name, action.Name, action.Acts,
            operation is null ? "is sent outside any operation's handler" : $"{operation.Name} doesn't declare Effects.External"));
    }

    /// <summary>
    /// Nothing a source's filter runs reaches a vendor, a read or a billed lookup included, at any depth and however long it
    /// runs past its timeout: its delivery isn't kept, and may be declined.
    /// </summary>
    private void HoldFromFilter(ProviderAction action)
    {
        if (AmbientOperation.Filtering is { } filtering)
        {
            throw filtering.Refuse(ProviderChecks.SentFromFilter.Format(_provider.Name, action.Name, filtering.Source));
        }
    }

    /// <summary>
    /// What a read kept across scopes answers is every tenant's, so it's sent with the provider's own credential, or one sealed
    /// on a connection the platform holds: one the call chose otherwise (a tenant's connection's, its exchange's, a header that
    /// authenticates set by hand) or a tenant's endpoint is refused under it, however many sends up, before anything is
    /// opened, had or sent. An exchange is refused whatever it would hand back: what it has isn't known until it's had.
    /// </summary>
    private void HoldToSharedFill(ProviderRequest request, ProviderAction action)
    {
        var tenants = request.Endpoint is not null ? "a tenant's endpoint"
            : request.Exchange is not null ? "a credential the app's exchange has"
            : request.Credential is { Platform: false } credential ? $"{credential.Connection}'s credential, not all of it sealed on a table only the platform writes"
            : request.Authenticating is { } byHand ? $"{byHand} set by WithHeader"
            : null;
        if (tenants is not null && AmbientOperation.Current as OperationContext is { AcrossScopesFill: { } fill } reading)
        {
            throw new InvalidOperationException(request.Credential is { Withheld: true } unheld && request.Endpoint is null && request.Exchange is null
                ? ProviderChecks.PlatformsUnheldAcrossScopes.Format(_provider.Name, action.Name, unheld.Connection, reading.Descriptor.Name, fill.Descriptor.Name)
                : ProviderChecks.TenantsSentAcrossScopes.Format(_provider.Name, action.Name, tenants, fill.Descriptor.Name));
        }
    }

    /// <summary>
    /// The token a send carries, whether a 401 to it is had again (the first send) or the call's answer (the second), what lets it
    /// go as the wire refuses it, and what it is, as a refusal names it.
    /// </summary>
    private sealed record BearerToken(string Value, bool Again, Action? Refuse, string Kind)
    {
        public override string ToString() => "a bearer token";
    }

    /// <summary>One send's end: its result, whether its credential was refused and is had again, its call's id and its billed send's.</summary>
    private sealed record Sent<TResponse>(Result<TResponse> Result, bool Refused, string Call, Guid? SendId)
    {
        /// <summary>The send it's a call of, which a call after its refused credential goes on: none where nothing was sent.</summary>
        public ProviderSend? Send { get; init; }
    }

    /// <summary>The record a 2xx is read as where <paramref name="read"/> is Levee's own read of it; null for the action's own read.</summary>
    private static Type? ReadBy<TResponse>(Func<ProviderReply, Result<TResponse>> read) =>
        read.Target is null && read.Method is { Name: nameof(Succeeded), DeclaringType: var declaring } && declaring == typeof(ProviderClient<TClient>) ? typeof(TResponse) : null;

    private static Result<TResponse> Succeeded<TResponse>(ProviderReply reply)
        where TResponse : notnull =>
        (int)reply.Status is >= 200 and < 300 ? reply.Read<TResponse>() : reply.Unexpected();
}
