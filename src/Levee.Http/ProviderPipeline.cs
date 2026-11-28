using System.Net;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Polly.Retry;
using Polly.Timeout;

namespace Levee.Http;

/// <summary>
/// A provider's handlers, placed after every registration has had its say: Levee's resilience outermost (the total timeout,
/// retries held to each action's declaration, each attempt's timeout), the app's own handlers (its authentication) inside
/// it, so they run for every attempt, and the attempts' handler innermost, next to the wire. Any other resilience handler
/// (one added to the builder, or to every client by <c>ConfigureHttpClientDefaults</c>) is taken out, since its retries
/// wouldn't be held to what each action declares. A primary handler of .NET's own, however it's configured, follows no
/// redirect.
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
        builder.AdditionalHandlers.Insert(0, new ResilienceHandler(Resilience(provider.Options)));
        builder.AdditionalHandlers.Add(new ProviderAttempts());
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
        args.Context.GetRequestMessage()?.Options.TryGetValue(ProviderCall.Key, out var call) == true && call.Action.SafeToRepeat
        && args.Outcome switch
        {
            { Result: { } response } => response.Headers.RetryAfter is null && (int)response.StatusCode is >= 500 or 408,
            { Exception: HttpRequestException or IOException or TimeoutRejectedException } => true,
            _ => false,
        };
}

/// <summary>
/// Each attempt as it goes over the wire, told to its call. An answer the action will read is read whole within the attempt,
/// so an attempt's timeout and its retry cover a body that stalls or breaks off.
/// </summary>
internal sealed class ProviderAttempts : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!request.Options.TryGetValue(ProviderCall.Key, out var call))
        {
            return await base.SendAsync(request, cancellationToken);
        }
        var attempt = call.Begin();
        var since = call.Timestamp();
        HttpResponseMessage? response = null;
        try
        {
            response = await base.SendAsync(request, cancellationToken);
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
