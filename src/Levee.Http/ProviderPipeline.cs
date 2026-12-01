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
/// the call's total timeout on retries of its own. A primary <c>SocketsHttpHandler</c>, however it's configured, follows no
/// redirect and sends the vendor no trace context; a primary <c>HttpClientHandler</c>, which can't be held to either, is
/// refused.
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
        builder.AdditionalHandlers.Insert(0, new ProviderRetries(Resilience(provider.Options)));
        builder.AdditionalHandlers.Add(new ProviderWire());
        for (var handler = builder.PrimaryHandler; handler is not null; handler = (handler as DelegatingHandler)?.InnerHandler)
        {
            switch (handler)
            {
                case SocketsHttpHandler sockets:
                    // A redirect followed would take the request's body and every header but Authorization (a vendor's API key
                    // among them) wherever the vendor's answer pointed, past the origin each request is held to. A vendor's API
                    // redirects no call it documents, so a redirect is an answer its action doesn't read: unexpected.
                    sockets.AllowAutoRedirect = false;
                    // .NET's DiagnosticsHandler writes the current trace into every request (traceparent, tracestate and each
                    // baggage item, a caller's among them), exporter or none, and OpenTelemetry's HttpClient instrumentation
                    // writes it from that handler's events even under a no-output propagator. With no handler, nothing does.
                    sockets.ActivityHeadersPropagator = null;
                    break;
                case HttpClientHandler:
                    throw new InvalidOperationException(ProviderChecks.PrimaryPropagates.Format(provider.Name));
            }
        }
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
        { Exception: HttpRequestException or IOException or TimeoutRejectedException } => true,
        _ => false,
    };

    /// <summary>
    /// A billed action's attempt that may have reached the vendor may have been charged: sent again, it's a charge the app
    /// never sees, so its failure is answered and its caller's retry, a run the app records, is the one that sends again.
    /// </summary>
    private static bool Charged(ResilienceContext context) =>
        context.Properties.GetValue(ProviderRetries.Call, null!) is { Action.Billed: true } call && call.MayHaveReached;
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
/// The last handler before the wire, where what leaves is held whatever the handlers before it did: a request leaves only
/// for its provider's origin, so no handler can point it, and its credentials, elsewhere; and a keyed action's request only
/// with its key as it was taken, the one value of its header, since a key a handler changed is a new act at the vendor on
/// the attempt it changed. An answer the action will read is read whole within the attempt, so an attempt's timeout and its
/// retry cover a body that stalls or breaks off.
/// </summary>
internal sealed class ProviderWire : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var call = ProviderCall.Of(request);
        if (!call.Request.OnOrigin(request.RequestUri))
        {
            throw new InvalidOperationException(
                $"{call.Provider.Name} {call.Action.Name} was pointed away from its provider's origin, {call.Request.Origin}, by a handler of the provider's: "
                + "a provider's handlers authenticate its requests and never change where they go.");
        }
        if (!call.Request.KeyHeld(request))
        {
            throw new InvalidOperationException(
                $"{call.Provider.Name} {call.Action.Name}'s idempotency key, in {call.Request.Key!.Value.Key}, was changed by a handler of the provider's before it was sent: "
                + "the vendor would take each attempt as a new act. A provider's handlers authenticate its requests and never touch its key.");
        }
        if (!call.Request.SendIdHeld(request))
        {
            throw new InvalidOperationException(
                $"{call.Provider.Name} {call.Action.Name}'s send id, in {call.Request.SendId!.Value.Key}, was changed by a handler of the provider's before it was sent: "
                + "its record and the vendor's would name two sends. A provider's handlers authenticate its requests and never touch its send id.");
        }
        if (!call.Request.CredentialHeld(request))
        {
            throw new InvalidOperationException(ProviderChecks.CredentialChanged.Format(call.Provider.Name, call.Action.Name, call.Request.CredentialName));
        }
        // One record, one send: a handler of the app's that sends the attempt again sends a charge nothing records.
        if (call.HandOff() > 1 && call.Action.Billed)
        {
            throw new InvalidOperationException(ProviderChecks.BilledHandedTwice.Format(call.Provider.Name, call.Action.Name));
        }
        HttpResponseMessage? response = null;
        call.Leaving();
        try
        {
            response = await base.SendAsync(request, cancellationToken);
            call.WireAnswered(response.StatusCode);
            // Decided by its status and headers alone: a refusal's body is never read, so one that stalls or breaks off can't
            // cost the wait its headers name.
            if (!ProviderCall.AnswersItself(response.StatusCode))
            {
                await response.Content.LoadIntoBufferAsync(cancellationToken);
            }
            return response;
        }
        catch (Exception failure)
        {
            if (response is null)
            {
                call.WireFailed(failure);
            }
            response?.Dispose();
            throw;
        }
    }
}
