using Microsoft.Extensions.Http;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Polly.Retry;
using Polly.Timeout;

namespace Levee.Http;

/// <summary>
/// A provider's handlers, placed after every registration has had its say: Levee's retries outermost (the total timeout,
/// retries held to each action's declaration, each attempt's timeout, each attempt a message of its own), the app's own
/// handlers (its authentication) inside, so they run for every attempt, and the wire's handler innermost, where what goes
/// out is held. A resilience handler of anyone else's (one added to the builder, or to every client by
/// <c>ConfigureHttpClientDefaults</c>) is taken out, since its retries wouldn't be held to what each action declares; one
/// Levee doesn't know that sends again is refused at the wire. A primary handler of .NET's own, however it's configured,
/// follows no redirect.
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
        // A redirect followed would take the request's body and every header but Authorization (a vendor's API key among
        // them) wherever the vendor's answer pointed, past the origin each request is held to. A vendor's API redirects no
        // call it documents, so a redirect is an answer its action doesn't read: unexpected.
        switch (builder.PrimaryHandler)
        {
            case SocketsHttpHandler sockets:
                sockets.AllowAutoRedirect = false;
                break;
            case HttpClientHandler client:
                client.AllowAutoRedirect = false;
                break;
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
                ShouldHandle = args => ValueTask.FromResult(Retryable(args)),
            });
        }
        return pipeline.AddTimeout(options.AttemptTimeout).Build();
    }

    /// <summary>
    /// Only an action declared safe to repeat, and only for what may succeed if sent again now: a 5xx or a 408 that names no
    /// wait, a transport's failure, an attempt's timeout. A rate limit, or any wait the vendor names, is the caller's to keep.
    /// </summary>
    private static bool Retryable(RetryPredicateArguments<HttpResponseMessage> args) =>
        args.Context.Properties.TryGetValue(ProviderRetries.Call, out var call) && call.Action.SafeToRepeat
        && args.Outcome switch
        {
            { Result: { } response } => response.Headers.RetryAfter is null && (int)response.StatusCode is >= 500 or 408,
            { Exception: HttpRequestException or IOException or TimeoutRejectedException } => true,
            _ => false,
        };
}

/// <summary>
/// The provider's outermost handler: the call's total timeout, its retries, each attempt's timeout, and each attempt a
/// message of its own, copied from the one its client prepared (its headers, the snapshot's body), so what one attempt's
/// handlers add (a key header) doesn't carry into the next.
/// </summary>
internal sealed class ProviderRetries(ResiliencePipeline<HttpResponseMessage> pipeline) : DelegatingHandler
{
    internal static readonly ResiliencePropertyKey<ProviderCall> Call = new("Levee.Http.ProviderCall");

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
                try
                {
                    return await base.SendAsync(message, attempt.CancellationToken);
                }
                catch
                {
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
        message.Options.Set(ProviderWire.Once, new OneSend());
        return message;
    }
}

/// <summary>
/// The last handler before the wire, where what goes out is held, whatever the handlers before it did: each attempt's
/// message leaves once, so a retry of anyone else's can't send an action again; it leaves only for its provider's origin,
/// so a handler can't point it, and its credentials, elsewhere; and the call is told how far the exchange got. An answer
/// the action will read is read whole within the attempt, so an attempt's timeout and its retry cover a body that stalls
/// or breaks off.
/// </summary>
internal sealed class ProviderWire : DelegatingHandler
{
    internal static readonly HttpRequestOptionsKey<OneSend> Once = new("Levee.Http.OneSend");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var call = ProviderCall.Of(request);
        if (!request.Options.TryGetValue(Once, out var once) || !once.Spend())
        {
            throw new ProviderResent($"{call.Provider.Name} {call.Action.Name} was sent again by a handler between Levee's.");
        }
        if (!call.Request.OnOrigin(request.RequestUri))
        {
            throw new InvalidOperationException(
                $"{call.Provider.Name} {call.Action.Name} was pointed away from its provider's origin, {call.Request.Origin}, by a handler of the provider's: "
                + "a provider's handlers authenticate its requests and never change where they go.");
        }
        var attempt = call.Begin();
        var since = call.Timestamp();
        HttpResponseMessage? response = null;
        try
        {
            response = await base.SendAsync(request, cancellationToken);
            call.Reached();
            // Decided by its status and headers alone: a refusal's body is never read, so one that stalls or breaks off can't
            // cost the wait its headers name.
            if (!ProviderCall.AnswersItself(response.StatusCode))
            {
                await response.Content.LoadIntoBufferAsync(cancellationToken);
            }
            call.Answered(attempt, response.StatusCode, since);
            return response;
        }
        catch (Exception e)
        {
            response?.Dispose();
            call.Failed(attempt, e, since);
            throw;
        }
    }
}

/// <summary>An attempt's message, which leaves for the wire once.</summary>
internal sealed class OneSend
{
    private int _spent;

    public bool Spend() => Interlocked.Exchange(ref _spent, 1) == 0;
}
