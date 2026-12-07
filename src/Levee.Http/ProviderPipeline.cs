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
internal sealed class ProviderPipeline(IEnumerable<ProviderRegistration> providers, TimeProvider time) : IHttpMessageHandlerBuilderFilter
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
        builder.AdditionalHandlers.Insert(0, new ProviderRetries(Resilience(provider.Options)));
        builder.AdditionalHandlers.Add(new ProviderWire());
    };

    private ResiliencePipeline<HttpResponseMessage> Resilience(ProviderOptions options)
    {
        var pipeline = new ResiliencePipelineBuilder<HttpResponseMessage> { TimeProvider = time }.AddTimeout(options.TotalTimeout);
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
                ShouldHandle = args => ValueTask.FromResult(Retryable(args.Outcome) && !Charged(args.Context)),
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

    /// <summary>
    /// A billed action's attempt that may have reached the vendor may have been charged: sent again, it's a charge the app
    /// never sees, so its failure is answered and its caller's retry, a run the app records, is the one that sends again. One
    /// done once may have acted, which only its marker's read may say.
    /// </summary>
    private static bool Charged(ResilienceContext context) =>
        context.Properties.GetValue(ProviderRetries.Call, null!) is { } call && (call.Action.Billed || call.Action.Acts == Acts.Once) && call.MayHaveReached;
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
        var context = ResilienceContextPool.Shared.Get(cancellationToken);
        context.Properties.Set(Call, call);
        try
        {
            return await pipeline.ExecuteAsync(async attempt =>
            {
                var message = Attempt(request, call);
                var number = call.Begin();
                var since = call.Timestamp();
                try
                {
                    var response = await base.SendAsync(message, attempt.CancellationToken);
                    // Read again past the app's handlers, under the attempt's own time: a body one of them answers is held as the wire's is.
                    if (!ProviderCall.AnswersItself(response.StatusCode))
                    {
                        try
                        {
                            await AnswerBody.HoldAsync(response, call.Provider.Options.MaxAnswerBytes, attempt.CancellationToken);
                        }
                        catch
                        {
                            response.Dispose();
                            throw;
                        }
                    }
                    call.Answered(number, response, since);
                    return response;
                }
                catch (Exception e)
                {
                    call.Failed(number, e, since);
                    message.Dispose();
                    throw;
                }
            }, context);
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }
    }

    private static HttpRequestMessage Attempt(HttpRequestMessage prepared, ProviderCall call)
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
        return message;
    }
}

/// <summary>
/// The provider's innermost handler: an answer the action will read is read whole within the attempt, so an attempt's
/// timeout and its retry cover a body that stalls or breaks off.
/// <para>
/// The transport is held as it's first sent through, since that's the one the call goes out on, whatever a factory filter
/// that ran after Levee's put there: a <see cref="SocketsHttpHandler"/> follows no redirect and writes no trace, an
/// <see cref="HttpClientHandler"/>, which can't be told not to, is refused, and <see cref="TransportEdge"/> is put directly
/// before it, past any wrapper of the primary handler, where what leaves is held. A transport of the app's own making (a
/// test's fake) is sent the request as held; what it writes itself is its own.
/// </para>
/// </summary>
internal sealed class ProviderWire : DelegatingHandler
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
                await AnswerBody.HoldAsync(response, call.Provider.Options.MaxAnswerBytes, cancellationToken);
            }
            return response;
        }
        catch (Exception)
        {
            response?.Dispose();
            throw;
        }
    }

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
            edge.InnerHandler = new TransportEdge { InnerHandler = transport };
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
internal sealed class TransportEdge : DelegatingHandler
{
    private static readonly IReadOnlyCollection<string> Fields = DistributedContextPropagator.CreateDefaultPropagator().Fields;

    /// <summary>Whether a header of <paramref name="name"/> is one taken off every request here: nothing the vendor is to read goes in one.</summary>
    public static bool Propagated(string name) => Fields.Contains(name, StringComparer.OrdinalIgnoreCase);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var call = ProviderCall.Of(request);
        if (!call.Request.OnOrigin(request.RequestUri) || !call.Request.HostHeld(request))
        {
            throw new InvalidOperationException(
                $"{call.Provider.Name} {call.Action.Name} was pointed away from its provider's origin, {call.Request.Origin}, by a handler of the provider's: "
                + "a provider's handlers authenticate its requests and never change where they go, by its address or its Host.");
        }
        if (!call.Request.KeyHeld(request) || !await call.Request.BodyHeldAsync(request, cancellationToken))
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
        // Checked here, on every attempt, after any backoff: the deadline is the latest time Levee hands a send to the transport.
        if (call.PastDeadline())
        {
            throw new DeadlinePassedException();
        }
        // One record, one send: a handler of the app's that sends the attempt again sends a charge nothing records, or an act
        // the marker doesn't hold.
        var handoffs = call.HandOff();
        if (handoffs > 1 && call.Action.Billed)
        {
            throw new InvalidOperationException(ProviderChecks.BilledHandedTwice.Format(call.Provider.Name, call.Action.Name));
        }
        if (handoffs > 1 && call.Action.Acts == Acts.Once)
        {
            throw new InvalidOperationException(ProviderChecks.OnceHandedTwice.Format(call.Provider.Name, call.Action.Name));
        }
        // A run that lost its claim (its lease ran out, and another took the marker) hands nothing over.
        if (call.Once is { } once && !await once.HandAsync(cancellationToken))
        {
            throw new OnceClaimLostException();
        }
        foreach (var field in Fields)
        {
            request.Headers.Remove(field);
        }
        await call.Request.PlaceAsync(request, call.Now, cancellationToken);
        // Held again with what went on only now: a credential's header can't name another site on the tenant's host.
        if (!call.Request.HostHeld(request))
        {
            call.Request.Unplace(request);
            throw new InvalidOperationException(EndpointChecks.EndpointHeaderAdded.Format(call.Provider.Name, call.Action.Name, "a Host its credential names"));
        }
        // Last, once nothing of Levee's own refuses it: a job's end then says a send that may have reached the vendor did.
        if (call.Reach is { } reach)
        {
            try
            {
                await reach(cancellationToken);
            }
            catch (Exception e)
            {
                call.Request.Unplace(request);
                throw e is AttemptSuperseded or OperationCanceledException ? e : new ReachUnmarkedException(e);
            }
        }
        call.Leaving();
        HttpResponseMessage response;
        try
        {
            response = await base.SendAsync(request, cancellationToken);
        }
        catch (Exception failure)
        {
            call.WireFailed(failure);
            throw;
        }
        finally
        {
            call.Request.Unplace(request);
        }
        call.WireAnswered(response.StatusCode);
        return response;
    }
}

/// <summary>An answer whose body runs past what its provider reads (<see cref="ProviderOptions.MaxAnswerBytes"/>): its read stopped there.</summary>
internal sealed class AnswerTooLargeException(long max) : Exception($"The answer's body is over {max} bytes.")
{
    public long Max { get; } = max;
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

internal sealed class ReachUnmarkedException(Exception inner) : Exception("The job's mark that its run may reach the vendor couldn't be kept, so nothing was handed to the transport.", inner);

/// <summary>A test's fake of a tenant's endpoint's wire (Levee.Testing's), which vets each send's destination itself.</summary>
internal interface IFakedEndpointWire;
