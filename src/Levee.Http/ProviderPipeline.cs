using System.Diagnostics;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Polly.Retry;
using Polly.Timeout;

namespace Levee.Http;

/// <summary>
/// A provider's handlers, placed after every registration has had its say: Levee's retries outermost (the total timeout,
/// the retries, each attempt's timeout, each attempt a message of its own), the app's own handlers (its authentication)
/// inside, so they run for every attempt, and the wire's handler innermost, which holds where a request goes. A
/// resilience handler of anyone else's (one added to the builder, or to every client by <c>ConfigureHttpClientDefaults</c>)
/// is taken out: it would wait out a vendor's <c>Retry-After</c> inside the call, which is the caller's to keep, and spend
/// the call's total timeout on retries of its own.
/// </summary>
internal sealed class ProviderPipeline(IEnumerable<ProviderRegistration> providers, TimeProvider time, ProviderDev dev, ProviderKeys keys,
    IEnumerable<KeyRegistration> keyed) : IHttpMessageHandlerBuilderFilter
{
    private readonly Dictionary<string, ProviderRegistration> _providers = providers.ToDictionary(p => p.ClientName, StringComparer.Ordinal);

    public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder =>
    {
        next(builder);
        if (builder.Name is not { } name || !_providers.TryGetValue(name, out var provider))
        {
            return;
        }
        for (var i = builder.AdditionalHandlers.Count - 1; i >= 0; i--)
        {
            if (builder.AdditionalHandlers[i] is ResilienceHandler)
            {
                builder.AdditionalHandlers.RemoveAt(i);
            }
        }
        if (provider.Endpoint && builder.AdditionalHandlers.FirstOrDefault() is { } added)
        {
            throw new InvalidOperationException(EndpointChecks.EndpointTransportUnheld.Format(provider.Client.Name, $"a handler of the app's, {added.GetType().Name}, would see each send"));
        }
        if (provider.Kept.Count > 0 && builder.AdditionalHandlers.FirstOrDefault() is { } answering)
        {
            throw new InvalidOperationException(KeptChecks.KeptBehindHandler.Format(provider.Client.Name, string.Join(", ", provider.Kept), answering.GetType().Name));
        }
        // A client read from a key record goes into the exchange's form or header, where a handler would see it.
        if (provider.Owner is { } owner && keyed.Any(k => k.Key is null && k.Provider.Name == owner) && builder.AdditionalHandlers.FirstOrDefault() is { } handling)
        {
            throw new InvalidOperationException(ProviderKeyChecks.TokenHandled.Format(owner, handling.GetType().Name));
        }
        builder.AdditionalHandlers.Insert(0, new ProviderRetries(Resilience(provider.Options, time)));
        builder.AdditionalHandlers.Add(new ProviderWire(dev, keys));
    };

    public static ResiliencePipeline<HttpResponseMessage> Resilience(ProviderOptions options, TimeProvider time)
    {
        var pipeline = new ResiliencePipelineBuilder<HttpResponseMessage> { TimeProvider = time }.AddTimeout(new TimeoutStrategyOptions
        {
            // Measured from when the call began, which an SDK's was before its upload was read.
            TimeoutGenerator = args => ValueTask.FromResult(args.Context.Properties.GetValue(ProviderRetries.Call, null!) is { } call
                ? call.Left(options.TotalTimeout) : options.TotalTimeout),
        });
        if (options.Retries > 0)
        {
            pipeline.AddRetry(new HttpRetryStrategyOptions
            {
                MaxRetryAttempts = options.Retries,
                Delay = options.RetryDelay,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                // An answer that names its wait is answered with it, so its caller (a job) comes back then.
                ShouldRetryAfterHeader = false,
                ShouldHandle = args => ValueTask.FromResult(Retryable(args.Outcome) && args.Context.Properties.GetValue(ProviderRetries.Call, null!) is { MaySendAgain: true }),
            });
        }
        return pipeline.AddTimeout(options.AttemptTimeout).Build();
    }

    /// <summary>
    /// What may succeed if sent again now: a 5xx or a 408 that names no wait, a transport's failure, an attempt's timeout.
    /// Every action is safe to send again (by nature, or by the key every attempt carries), so none is held back for what
    /// it does. A rate limit, or any wait the vendor names, is the caller's to keep.
    /// </summary>
    private static bool Retryable(Outcome<HttpResponseMessage> outcome) => outcome switch
    {
        { Result: { } response } => response.Headers.RetryAfter is null && (int)response.StatusCode is >= 500 or 408,
        // A tenant's endpoint that resolves somewhere it may not reach resolves there again: refused once, never retried.
        { Exception: { } failure } when DestinationRefusedException.In(failure) is not null => false,
        { Exception: HttpRequestException or IOException or TimeoutRejectedException } => true,
        _ => false,
    };
}

/// <summary>
/// The provider's outermost handler: the call's total timeout, its retries, each attempt's timeout, and each attempt a
/// message of its own, copied from the one its client prepared (its headers, a keyed action's key among them, and the
/// snapshot's body), so what one attempt's handlers add (an authentication header) doesn't carry into the next. Each
/// attempt is told from here, around every handler of the provider's, so one that fails before the wire (its
/// authentication) is an attempt too.
/// </summary>
internal sealed class ProviderRetries(ResiliencePipeline<HttpResponseMessage> pipeline) : DelegatingHandler
{
    public static readonly ResiliencePropertyKey<ProviderCall> Call = new("Levee.Http.ProviderCall");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var call = ProviderCall.Of(request);
        call.Enter();
        // The caller's cancellation, whatever token a handler before Levee's retries passes: backoffs and attempts wait under it.
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, call.Sending);
        var context = ResilienceContextPool.Shared.Get(caller.Token);
        context.Properties.Set(Call, call);
        try
        {
            return await pipeline.ExecuteAsync(async attempt =>
            {
                var current = call.Begin(attempt.CancellationToken);
                var message = Attempt(request, call, current);
                var since = call.Timestamp();
                try
                {
                    var response = await base.SendAsync(message, attempt.CancellationToken);
                    // Held again past the app's handlers, under the attempt's own time: a body one of them answers is held as the wire's is.
                    if (!ProviderCall.AnswersItself(response.StatusCode))
                    {
                        try
                        {
                            await call.HoldAsync(response, attempt.CancellationToken);
                        }
                        catch
                        {
                            response.Dispose();
                            throw;
                        }
                    }
                    call.Answered(current, response, since);
                    return response;
                }
                catch (Exception e)
                {
                    call.Failed(current, e, since);
                    message.Dispose();
                    throw;
                }
                finally
                {
                    current.Close();
                }
            }, context);
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) => throw Synchronous(request);

    /// <summary>A provider's handlers send asynchronously: a synchronous send would go around what each attempt is held to.</summary>
    internal static InvalidOperationException Synchronous(HttpRequestMessage request)
    {
        var call = ProviderCall.Of(request);
        return new(ProviderChecks.SentSynchronously.Format(call.Provider.Name, call.Action.Name));
    }

    private static HttpRequestMessage Attempt(HttpRequestMessage prepared, ProviderCall call, ProviderAttempt attempt)
    {
        var message = new HttpRequestMessage(prepared.Method, prepared.RequestUri)
        {
            Version = prepared.Version,
            VersionPolicy = prepared.VersionPolicy,
            Content = call.Request.Content(),
        };
        foreach (var (name, values) in prepared.Headers)
        {
            message.Headers.TryAddWithoutValidation(name, values);
        }
        message.Options.Set(ProviderCall.Key, call);
        message.Options.Set(ProviderAttempt.Key, attempt);
        return message;
    }
}

/// <summary>
/// The provider's innermost handler: an answer the action will read is held as its call reads it (<see cref="AnswerRead"/>),
/// read whole within the attempt where it's read whole, so an attempt's timeout and its retry cover a body that stalls or
/// breaks off.
/// <para>
/// The transport is held as it's first sent through, since that's the one the call goes out on, whatever a factory filter
/// that ran after Levee's put there: a <see cref="SocketsHttpHandler"/> follows no redirect and writes no trace, an
/// <see cref="HttpClientHandler"/>, which can't be told not to, is refused, and <see cref="TransportEdge"/> is put directly
/// before it, past any wrapper of the primary handler, where what leaves is held. A transport of the app's own making (a
/// test's fake) is sent the request as held; what it writes itself is its own.
/// </para>
/// </summary>
internal sealed class ProviderWire(ProviderDev? dev = null, ProviderKeys? keys = null) : DelegatingHandler
{
    private readonly Lock _holding = new();
    private volatile bool _held;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var call = ProviderCall.Of(request);
        if (!_held)
        {
            HoldTransport(call);
        }
        HttpResponseMessage? response = null;
        try
        {
            response = await base.SendAsync(request, cancellationToken);
            // Decided by its status and headers alone: a refusal's body is never read, so one that stalls or breaks off can't
            // cost the wait its headers name.
            if (!ProviderCall.AnswersItself(response.StatusCode))
            {
                // Within its attempt's time, whatever token a handler of the app's passed.
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ProviderAttempt.Of(request).Token);
                await call.HoldAsync(response, attempt.Token);
            }
            return response;
        }
        catch (Exception)
        {
            response?.Dispose();
            throw;
        }
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) => throw ProviderRetries.Synchronous(request);

    private void HoldTransport(ProviderCall call)
    {
        lock (_holding)
        {
            if (_held)
            {
                return;
            }
            DelegatingHandler edge = this;
            while (edge.InnerHandler is DelegatingHandler inner)
            {
                edge = inner;
            }
            // The factory gives every pipeline its primary handler.
            var transport = edge.InnerHandler!;
            if (call.Provider.Grant && !GrantTransport.Is(transport) && transport is not IFakedEndpointWire)
            {
                throw new InvalidOperationException(AuthorizationCodeChecks.TransportUnheld.Format(call.Provider.Name, transport.GetType().Name));
            }
            // A client read from a key record is in the exchange's form or header, which a wrapper of the transport would see.
            if (!ReferenceEquals(edge, this) && keys?.ReadsClient(call.Provider) == true)
            {
                throw new InvalidOperationException(ProviderKeyChecks.TokenHandled.Format(call.Provider.Owner, edge.GetType().Name));
            }
            if (call.Provider.Endpoint)
            {
                // Nothing of anyone's between the last handler and Levee's own transport: no wrapper of its primary handler sees a send.
                var unheld = !ReferenceEquals(edge, this) ? $"a wrapper of its transport, {edge.GetType().Name}, would see each send"
                    : transport is IFakedEndpointWire ? null
                    : EndpointTransport.Unheld(transport, call.Provider);
                if (unheld is not null)
                {
                    throw new InvalidOperationException(EndpointChecks.EndpointTransportUnheld.Format(call.Provider.Client.Name, unheld));
                }
            }
            switch (transport)
            {
                // Set only where it differs: a transport the app shares between clients refuses a change once it has sent.
                case SocketsHttpHandler sockets:
                    // A redirect followed would take the request's body and every header but Authorization (a vendor's API key
                    // among them) wherever the vendor's answer pointed, past the origin each request is held to. A vendor's API
                    // redirects no call it documents, so a redirect is an answer its action doesn't read: unexpected.
                    if (sockets.AllowAutoRedirect)
                    {
                        sockets.AllowAutoRedirect = false;
                    }
                    // .NET's DiagnosticsHandler writes the current trace into every request (traceparent, tracestate and each
                    // baggage item, a caller's among them), exporter or none, and OpenTelemetry's HttpClient instrumentation
                    // writes it from that handler's events even under a no-output propagator. With no handler, nothing does.
                    if (sockets.ActivityHeadersPropagator is not null)
                    {
                        sockets.ActivityHeadersPropagator = null;
                    }
                    break;
                case HttpClientHandler:
                    throw new InvalidOperationException(ProviderChecks.PrimaryPropagates.Format(call.Provider.Name));
            }
            // A provider Development answers itself never reaches its transport: one that would is refused, never connected.
            edge.InnerHandler = new TransportEdge(dev, keys) { InnerHandler = dev?.InProcess(call.Provider) == true ? new AnsweredInProcess(call.Provider.Name) : transport };
            _held = true;
        }
    }
}

/// <summary>
/// Directly before the transport, after every handler of the provider's and any wrapper of its primary handler: where what
/// leaves is held. A request leaves only for its provider's origin, by its address and by any <c>Host</c> it names (a
/// shared ingress routes by it), so no handler can point it, and its credentials, elsewhere; with its key, its send id,
/// its per-call credential and its client-credentials token as they were taken; and a billed attempt, or one done once
/// under its claim, is handed over once.
/// Each attempt leaves without the headers .NET's own propagator writes, whoever set them (ASP.NET Core's header
/// propagation copying a caller's, a handler of the app's): a vendor is a third party, the trace's id would join its logs
/// to the platform's, and baggage is whatever a caller or the app put there.
/// </summary>
internal sealed class TransportEdge(ProviderDev? dev = null, ProviderKeys? keys = null) : DelegatingHandler
{
    private static readonly IReadOnlyCollection<string> Fields = DistributedContextPropagator.CreateDefaultPropagator().Fields;

    /// <summary>Whether a header of <paramref name="name"/> is one taken off every request here: nothing the vendor is to read goes in one.</summary>
    public static bool Propagated(string name) => Fields.Contains(name, StringComparer.OrdinalIgnoreCase);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var call = ProviderCall.Of(request);
        var attempt = ProviderAttempt.Of(request);
        if (!call.Request.OnOrigin(request.RequestUri) || !call.Request.HostHeld(request))
        {
            throw new InvalidOperationException(
                $"{call.Provider.Name} {call.Action.Name} was pointed away from its provider's origin, {call.Request.Origin}, by a handler of the provider's: "
                + "a provider's handlers authenticate its requests and never change where they go, by its address or its Host.");
        }
        // Whatever handler hands it here, with whatever token: a hand-off past the attempt, its cancellation or its time never leaves.
        using var admitted = call.Admit(attempt, cancellationToken);
        var ct = admitted.Token;
        if (!call.Request.KeyHeld(request) || !await call.Request.BodyHeldAsync(request, ct))
        {
            throw new InvalidOperationException(
                $"{call.Provider.Name} {call.Action.Name}'s idempotency key, in {call.Request.Key!.At.Where}, was changed by a handler of the provider's before it was sent: "
                + "the vendor would take each attempt as a new act. A provider's handlers authenticate its requests and never touch its key, or the body that carries it.");
        }
        if (!call.Request.SendIdHeld(request))
        {
            throw new InvalidOperationException(
                $"{call.Provider.Name} {call.Action.Name}'s send id, in {call.Request.SendId!.Value.Key}, was changed by a handler of the provider's before it was sent: "
                + "its record and the vendor's would name two sends. A provider's handlers authenticate its requests and never touch its send id.");
        }
        if (call.Request.CredentialUnheld(request) is { } changed)
        {
            throw new InvalidOperationException(ProviderChecks.CredentialChanged.Format(call.Provider.Name, call.Action.Name, changed));
        }
        if (!call.Request.TokenHeld(request))
        {
            throw new InvalidOperationException(ClientCredentialsChecks.TokenChanged.Format(call.Provider.Name, call.Action.Name));
        }
        if (!call.Request.SignedIdHeld(request))
        {
            throw new InvalidOperationException(ProviderChecks.SignedIdChanged.Format(call.Provider.Name, call.Action.Name));
        }
        if (call.Request.HeaderAdded(request) is { } added)
        {
            throw new InvalidOperationException(EndpointChecks.EndpointHeaderAdded.Format(call.Provider.Name, call.Action.Name, added));
        }
        if (call.Request.Endpoint is not null)
        {
            // HTTP/3 connects over QUIC, past the connect callback that vets each address: a tenant's endpoint is sent over TCP alone.
            request.Version = System.Net.HttpVersion.Version20;
            request.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
        }
        // A run that lost its claim (its lease ran out, and another took the marker) hands nothing over.
        if (call.Once is { } once && !await once.HandAsync(ct))
        {
            throw new OnceClaimLostException();
        }
        // Asked on every attempt, the first's included, after any backoff: a disconnect or a reconnect committed before it holds
        // for this one. Before the admission that leaves, which judges the deadline after the store's answer.
        if (call.Held is { } held)
        {
            await ConsentHeldAsync(held, ct);
        }
        foreach (var field in Fields)
        {
            request.Headers.Remove(field);
        }
        HttpResponseMessage response;
        // Development's answer in place of the transport, past every hold above, so the pipeline runs as it does for the vendor.
        // Begun before the admission that leaves: a recorded request's reservation is had first, and the send starts at once.
        // Before the credential is placed, so nothing that fails in it leaves the credential on the request.
        await using var developing = dev is { } d && d.Answers(call.Provider, call.Action) ? await d.BeginAsync(call, request, ct) : null;
        // Only a send that reaches the vendor carries the provider's key; one with a credential of its own carries that.
        var key = (developing is null || developing.PassesThrough) && call.Request.Credential is null && keys?.Of(call.Provider) is { } own && keys.Reaches(call.Provider)
            ? Keyed(call, request, own)
            : null;
        try
        {
            // Inside what takes it off again: a placement that fails part way (a signed body's buffering cancelled) leaves nothing.
            await call.Request.PlaceAsync(request, call.Now, ct);
            // Held again with what went on only now: a credential's header can't name another site on the tenant's host.
            if (!call.Request.HostHeld(request))
            {
                throw new InvalidOperationException(EndpointChecks.EndpointHeaderAdded.Format(call.Provider.Name, call.Action.Name, "a Host its credential names"));
            }
            // Last, once nothing of Levee's own refuses it: a job's end then says a send that may have reached the vendor did. One
            // refused after it still says so, the side that's never wrong.
            if (call.Reach is { } reach)
            {
                try
                {
                    await reach(ct);
                }
                catch (Exception e)
                {
                    throw e is AttemptSuperseded or OperationCanceledException ? e : new ReachUnmarkedException(e);
                }
            }
            try
            {
                // Admitted again after everything awaited since: the attempt, its call, its cancellation, its time and the send's opening as they are now.
                response = await admitted.LeaveAsync(t =>
                    {
                        // Past everything that writes the request, the provider's key included.
                        attempt.Handing(request);
                        return developing is null ? base.SendAsync(request, t) : developing.SendAsync(w => base.SendAsync(request, w), t);
                    },
                    key is null ? null : () => key.Place(request));
            }
            catch (Exception failure) when (admitted.Left)
            {
                if (call.Provider.Grant && GrantTransport.NeverConnected(failure))
                {
                    call.NeverConnected(attempt);
                }
                call.WireFailed(attempt, failure);
                throw;
            }
        }
        finally
        {
            call.Request.Unplace(request);
            key?.Unplace(request);
        }
        attempt.WireAnswered(response.StatusCode);
        if (developing is not null)
        {
            try
            {
                response = await developing.KeepAsync(response, ct);
            }
            catch (Exception failure)
            {
                call.WireFailed(attempt, failure);
                response.Dispose();
                throw;
            }
        }
        try
        {
            await call.OpenAsync(response, ct);
        }
        catch (Exception failure)
        {
            call.WireFailed(attempt, failure);
            response.Dispose();
            throw;
        }
        return response;
    }

    /// <summary>
    /// The provider's key as this attempt will carry it, held before anything marks the attempt as leaving: to the address its
    /// registration made alone, and where nothing on the request already is. Made from the record's bound values as it's put on.
    /// </summary>
    private PlacedKey Keyed(ProviderCall call, HttpRequestMessage request, ProviderKey key)
    {
        if (keys!.Registered(call.Provider) is not { } registered || !ProviderSnapshot.OnOrigin(request.RequestUri, registered))
        {
            throw new InvalidOperationException(ProviderKeyChecks.KeyMoved.Format(call.Provider.Name, call.Action.Name, call.Request.Origin,
                keys.Registered(call.Provider)?.GetLeftPart(UriPartial.Authority) ?? "none"));
        }
        var taken = key.Place == CredentialPlace.Query
            ? ProviderSnapshot.Queried(request.RequestUri, key.Parts[0].Name).Length > 0
            : key.Parts.Any(p => request.Headers.Contains(p.Name));
        if (taken)
        {
            throw new InvalidOperationException(ProviderKeyChecks.KeyTaken.Format(call.Provider.Name, call.Action.Name, key.Where));
        }
        return new PlacedKey(key, () => key.Made(keys.Values(key.Record)));
    }

    /// <summary>The store's answer whether the attempt's consent stands; a store that doesn't answer is no proof it does.</summary>
    private static async Task ConsentHeldAsync(Func<CancellationToken, Task<OAuthHanded>> held, CancellationToken ct)
    {
        OAuthHanded handed;
        try
        {
            using var store = CancellationTokenSource.CreateLinkedTokenSource(ct);
            store.CancelAfter(OAuthGrants.StoreTimeout);
            handed = await held(store.Token);
        }
        catch (Exception e) when (e is System.Data.Common.DbException or TimeoutException or IOException
            || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new ConsentUnheldException(null, e);
        }
        if (handed != OAuthHanded.Stands)
        {
            throw new ConsentUnheldException(handed);
        }
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) => throw ProviderRetries.Synchronous(request);
}

/// <summary>
/// How a call's answer is held, and so where its attempt ends: read whole and capped within the attempt (its timeout and its
/// retry cover the body), or streamed, its first bytes read within the attempt and the rest left as it arrives, capped as
/// it's read, so a body that breaks off before its first byte is the attempt's failure and one after it the reader's,
/// never sent again. Set by whoever makes the call (<see cref="ProviderRequest.Streamed"/>); whole unless it says.
/// </summary>
/// <param name="WholeCap">The most of an answer read whole: every answer of a whole call, and a streamed call's refusal.</param>
internal sealed record AnswerRead(bool Streamed, long Cap, long WholeCap)
{
    public static AnswerRead Whole(long cap) => new(false, cap, cap);

    /// <param name="refusals">The most of its non-2xx read, whole within its attempt, as any call's answer is.</param>
    public static AnswerRead Stream(long cap, long refusals) => new(true, cap, refusals);

    /// <summary>
    /// An answer to HEAD, which has no body: its <c>Content-Length</c> is what a GET would answer (an object's size, which an
    /// SDK reads), so it's neither held to the cap nor taken off.
    /// </summary>
    public bool Bodiless { get; init; }

    /// <summary>
    /// The answer held as it's read: buffered whole, or a streamed 2xx's first bytes kept and the rest capped; over the cap,
    /// thrown. Any other answer of a streamed call is read whole within its attempt too, so its timeout covers a refusal's body.
    /// Whether it's a streamed answer opened: its first bytes arrived.
    /// </summary>
    /// <param name="opened">Told as a streamed answer's first bytes arrive, before anything can refuse them.</param>
    public async Task<bool> HoldAsync(HttpResponseMessage response, Action opened, CancellationToken ct)
    {
        if (Bodiless)
        {
            return false;
        }
        if (!Streamed || !response.IsSuccessStatusCode)
        {
            await AnswerBody.HoldAsync(response, WholeCap, ct);
            return false;
        }
        if (response.Content is CappedContent)
        {
            return true;
        }
        if (response.Content.Headers.ContentLength > Cap)
        {
            throw new AnswerTooLargeException(Cap, streamed: true);
        }
        response.Content = await CappedContent.PrimedAsync(response.Content, Cap, opened, ct);
        return true;
    }

    /// <summary>The body read whole, up to the cap; null past it.</summary>
    public Task<byte[]?> ReadAsync(HttpContent content, CancellationToken ct) => Bodiless ? Task.FromResult<byte[]?>([]) : AnswerBody.ReadAsync(content, WholeCap, ct);
}

/// <summary>How a streamed answer's read ended: at its end, by its reader's cancellation, or by a failure.</summary>
internal sealed record AnswerEnd(Exception? Failure = null, bool Cancelled = false);

/// <summary>
/// A streamed answer's content: the bytes its attempt read, then what arrives as it arrives, thrown past its cap rather
/// than read on. Whatever the content it wraps is (the transport's, or one an app's handler wrote that only writes itself),
/// it's copied through a pipe that holds no more than its bound ahead of the reader, so nothing is read further than the
/// reader asks. Its end is told once to whoever it's handed on to (<see cref="HandedOn"/>), however it comes: the last byte
/// read, a read's failure, or its disposal, which disposing the response it's on, or its body, does, so a holder that only
/// ever sees the response ends it too.
/// </summary>
internal sealed class CappedContent : HttpContent
{
    private const int Ahead = 64 * 1024;

    private readonly HttpContent _read;
    private readonly Stream _body;
    private readonly CancellationTokenSource _stop;
    private readonly long _cap;
    private ReadOnlyMemory<byte> _first;
    private long _counted;
    private int _opened;
    private int _ended;
    private int _disposed;
    private AnswerEnd? _end;
    private Action<AnswerEnd>? _ending;

    private CappedContent(HttpContent read, Stream body, ReadOnlyMemory<byte> first, long cap, CancellationTokenSource stop)
    {
        (_read, _body, _first, _cap, _stop) = (read, body, first, cap, stop);
        foreach (var (name, values) in read.Headers)
        {
            Headers.TryAddWithoutValidation(name, values);
        }
    }

    /// <summary>
    /// The answer handed on: <paramref name="ending"/> is told once as its read ends, at once if it already has (a handler of
    /// the app's read it whole before it was handed on). Until then an end is kept, never told.
    /// </summary>
    public void HandedOn(Action<AnswerEnd> ending)
    {
        Volatile.Write(ref _ending, ending);
        if (Volatile.Read(ref _end) is { } ended && Interlocked.Exchange(ref _ended, 1) == 0)
        {
            ending(ended);
        }
    }

    /// <summary>
    /// <paramref name="read"/>'s first bytes read under the attempt's <paramref name="ct"/> (to its first byte, or its end),
    /// so a failure before then is the attempt's; the rest left to arrive.
    /// </summary>
    public static async Task<CappedContent> PrimedAsync(HttpContent read, long cap, Action opened, CancellationToken ct)
    {
        var pipe = new System.IO.Pipelines.Pipe(new System.IO.Pipelines.PipeOptions(pauseWriterThreshold: Ahead, resumeWriterThreshold: Ahead / 2,
            useSynchronizationContext: false));
        var stop = new CancellationTokenSource();
        var copied = new Copied(pipe.Reader.AsStream());
        _ = Task.Run(async () =>
        {
            try
            {
                await read.CopyToAsync(pipe.Writer.AsStream(leaveOpen: true), stop.Token);
            }
            catch (Exception e)
            {
                // Told after what arrived before it, which a pipe completed with it would drop.
                copied.Fail(e);
            }
            await pipe.Writer.CompleteAsync();
        }, CancellationToken.None);
        try
        {
            var first = new byte[16 * 1024];
            var length = await copied.ReadAsync(first, ct);
            if (length > 0)
            {
                opened();
            }
            return length > cap ? throw new AnswerTooLargeException(cap, streamed: true) : new CappedContent(read, copied, first.AsMemory(0, length), cap, stop) { _counted = length };
        }
        catch
        {
            await stop.CancelAsync();
            await copied.DisposeAsync();
            stop.Dispose();
            throw;
        }
    }

    // Read once: what arrives isn't kept, so a second reader would start where the first stopped.
    protected override Stream CreateContentReadStream(CancellationToken cancellationToken) => Opened(owns: true);

    private CappedStream Opened(bool owns) =>
        Interlocked.Exchange(ref _opened, 1) == 0 ? new CappedStream(this, owns) : throw new InvalidOperationException("A streamed answer is read once, as it arrives.");

    protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) => Task.FromResult(CreateContentReadStream(cancellationToken));

    protected override Task<Stream> CreateContentReadStreamAsync() => CreateContentReadStreamAsync(CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context, CancellationToken cancellationToken)
    {
        // Copied whole (a handler buffering it): the content is still the response's, read from its buffer after.
        await Opened(owns: false).CopyToAsync(stream, cancellationToken);
    }

    protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            End(new AnswerEnd());
            _stop.Cancel();
            _body.Dispose();
            _read.Dispose();
            _stop.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>Its read ended by its holder's own reason, before the holder cancels or disposes it.</summary>
    public void Fail(Exception cause) => End(new AnswerEnd(cause));

    private void End(AnswerEnd end)
    {
        // The first end is the one: kept until it's handed on, told once whichever comes first.
        Interlocked.CompareExchange(ref _end, end, null);
        if (Volatile.Read(ref _ending) is { } ending && Interlocked.Exchange(ref _ended, 1) == 0)
        {
            ending(Volatile.Read(ref _end)!);
        }
    }

    /// <summary>How many of its bytes have been read: what its attempt primed, and what its reader took since.</summary>
    public long ReadSoFar => Interlocked.Read(ref _counted);

    private int Kept(Span<byte> buffer)
    {
        var kept = Math.Min(buffer.Length, _first.Length);
        _first.Span[..kept].CopyTo(buffer);
        _first = _first[kept..];
        return kept;
    }

    private int Counted(int read)
    {
        if (read == 0)
        {
            End(new AnswerEnd());
            return 0;
        }
        return Interlocked.Add(ref _counted, read) > _cap ? throw new AnswerTooLargeException(_cap, streamed: true) : read;
    }

    private Exception Failed(Exception e, CancellationToken ct)
    {
        End(e is OperationCanceledException && ct.IsCancellationRequested ? new AnswerEnd(Cancelled: true) : new AnswerEnd(e));
        return e;
    }

    /// <summary>The pipe's reading end, its copy's failure thrown where its bytes run out.</summary>
    private sealed class Copied(Stream piped) : Stream
    {
        private volatile Exception? _failure;

        public void Fail(Exception failure) => _failure = failure;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Ended(piped.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Ended(await piped.ReadAsync(buffer, cancellationToken));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private int Ended(int read) => read == 0 && _failure is { } failure ? throw failure : read;

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                piped.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <param name="owns">Whether letting go of it lets go of the answer: a reader's body does, a copy into a buffer doesn't.</param>
    private sealed class CappedStream(CappedContent content, bool owns) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty)
            {
                return 0;
            }
            if (content.Kept(buffer) is var kept and > 0)
            {
                return kept;
            }
            try
            {
                return content.Counted(content._body.Read(buffer));
            }
            catch (Exception e)
            {
                throw content.Failed(e, CancellationToken.None);
            }
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.IsEmpty)
            {
                return 0;
            }
            if (content.Kept(buffer.Span) is var kept and > 0)
            {
                return kept;
            }
            try
            {
                return content.Counted(await content._body.ReadAsync(buffer, cancellationToken));
            }
            catch (Exception e)
            {
                throw content.Failed(e, cancellationToken);
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        // Its body is read once, so letting go of it lets go of the answer: the copy stops, and the call ends.
        protected override void Dispose(bool disposing)
        {
            if (disposing && owns)
            {
                content.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

/// <summary>An answer whose body runs past what its call reads (<see cref="AnswerRead.Cap"/>): its read stopped there.</summary>
/// <param name="streamed">A streamed 2xx's, capped by <see cref="ProviderOptions.MaxStreamBytes"/>; else <see cref="ProviderOptions.MaxAnswerBytes"/>.</param>
internal sealed class AnswerTooLargeException(long max, bool streamed = false) : Exception($"The answer's body is over {max} bytes.")
{
    public long Max { get; } = max;

    public bool Streamed { get; } = streamed;
}

/// <summary>An answer's body, read only so far: an unbounded read is a bug against any vendor, trusted or not.</summary>
internal static class AnswerBody
{
    /// <summary>
    /// The body, read whole if it's at most <paramref name="max"/> bytes; null, and read no further, past it. Copied into a
    /// bounded destination as the content writes itself, so no content of anyone's buffers more first.
    /// </summary>
    public static async Task<byte[]?> ReadAsync(HttpContent content, long max, CancellationToken ct)
    {
        if (content.Headers.ContentLength > max)
        {
            return null;
        }
        using var body = new Bounded(max);
        try
        {
            await content.CopyToAsync(body, ct);
        }
        catch (Exception e) when (Bounded.Overflowed(e))
        {
            return null;
        }
        return body.ToArray();
    }

    /// <summary>A destination that refuses a byte past its bound.</summary>
    private sealed class Bounded(long max) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            Hold(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Hold(buffer.Length);
            base.Write(buffer);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer, offset, count);
            return Task.CompletedTask;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override void WriteByte(byte value)
        {
            Hold(1);
            base.WriteByte(value);
        }

        private void Hold(int more)
        {
            if (Length + more > max)
            {
                throw new OverflowException();
            }
        }

        /// <summary>Whether a copy failed for the bound, however the content wrapped what the destination threw.</summary>
        public static bool Overflowed(Exception e) => e is OverflowException || (e.InnerException is { } inner && Overflowed(inner));
    }

    /// <summary>The response's body read up to <paramref name="max"/> and put back buffered, with the headers it came with; past it, thrown.</summary>
    public static async Task HoldAsync(HttpResponseMessage response, long max, CancellationToken ct)
    {
        var body = await ReadAsync(response.Content, max, ct) ?? throw new AnswerTooLargeException(max);
        response.Content = Buffered(response.Content, body);
    }

    private static ByteArrayContent Buffered(HttpContent read, byte[] body)
    {
        var buffered = new ByteArrayContent(body);
        foreach (var (name, values) in read.Headers)
        {
            if (!name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                buffered.Headers.TryAddWithoutValidation(name, values);
            }
        }
        read.Dispose();
        return buffered;
    }
}

/// <summary>An attempt its job's deadline stopped at the transport's edge, before anything of it was handed over.</summary>
internal sealed class DeadlinePassedException() : Exception("The job's deadline passed before the attempt was handed to the transport.");

/// <summary>
/// The consent an attempt's credential is under no longer stands, or the store didn't say, as it was to be handed to the
/// transport: nothing of it leaves.
/// </summary>
internal sealed class ConsentUnheldException(OAuthHanded? handed, Exception? inner = null)
    : Exception("The consent an attempt's credential is under didn't stand as it was handed to the transport.", inner)
{
    public Error Answer(string named) => handed switch
    {
        OAuthHanded.Superseded => Error.Conflict(LeveeErrors.ProviderConsentSuperseded, $"{named} wasn't sent: its connection's consent changed before it left."),
        OAuthHanded.Required => Error.Forbidden(LeveeErrors.ProviderConsentRequired, $"{named} wasn't sent: its connection's consent no longer stands. The user consents again."),
        _ => Error.Unavailable(LeveeErrors.StoreUnavailable, $"{named} wasn't sent: the store didn't answer whether its connection's consent stands."),
    };
}

internal sealed class ReachUnmarkedException(Exception inner) : Exception("The job's mark that its run may reach the vendor couldn't be kept, so nothing was handed to the transport.", inner);

/// <summary>A test's fake of a tenant's endpoint's wire (Levee.Testing's), which vets each send's destination itself.</summary>
internal interface IFakedEndpointWire;
