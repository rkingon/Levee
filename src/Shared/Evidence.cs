using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Levee;

/// <summary>
/// Where Levee's own schemes' answers, the calls made through a request's authentication service and its policies'
/// evaluations are recorded: the request's <see cref="RequestEvidence"/>, and the registrations that feed it.
/// </summary>
internal static class LeveeEvidence
{
    /// <summary>The token a bearer scheme's answer carries, as ASP.NET Core keeps it in the answer's properties.</summary>
    public const string Token = "access_token";

    /// <summary>What one of Levee's own handlers knows of its answer beyond its claims, handed to its capture.</summary>
    public const string Validated = "levee.validated";

    /// <summary>The request's evidence, made as the first of it is recorded and ended as the request is.</summary>
    public static RequestEvidence Of(HttpContext http)
    {
        if (http.Features.Get<RequestEvidence>() is { } evidence && evidence.Holds(http))
        {
            return evidence;
        }
        evidence = new RequestEvidence(http);
        http.Features.Set(evidence);
        http.Response.RegisterForDispose(new Ending(evidence.End));
        return evidence;
    }

    public static bool SameRun((object? ReExecuted, object? Handled) a, (object? ReExecuted, object? Handled) b) =>
        ReferenceEquals(a.ReExecuted, b.ReExecuted) && ReferenceEquals(a.Handled, b.Handled);

    /// <summary>
    /// The run of the request's pipeline it's in now: a status page or an error handler runs it again with a feature of its
    /// own set, for another endpoint.
    /// </summary>
    public static (object? ReExecuted, object? Handled) Execution(HttpContext http) =>
        (http.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodeReExecuteFeature>(), http.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>());

    /// <summary>The request's evidence where any was recorded; null on a request no scheme of Levee's answered.</summary>
    public static RequestEvidence? Existing(HttpContext http) =>
        http.Features.Get<RequestEvidence>() is { } evidence && evidence.Holds(http) ? evidence : null;

    /// <summary>
    /// Levee's watch over the Host's authentication, once whichever package asks first: the service that answers every
    /// authentication observed, the policy evaluator observed, MCP's request handle set, and the start checking both are still
    /// the last registered. Asked again after another of Levee's own wraps the service (Development's sign-in), it observes
    /// that one too.
    /// </summary>
    public static void Observe(IServiceCollection services, EvidenceComposed by)
    {
        var registration = services.FirstOrDefault(d => d.ServiceType == typeof(EvidenceRegistration))?.ImplementationInstance as EvidenceRegistration;
        if (registration is null)
        {
            registration = new EvidenceRegistration(services);
            services.AddSingleton(registration);
            services.AddHostedService<EvidenceAtStart>();
            services.TryAddEnumerable(ServiceDescriptor.Transient<IStartupFilter, HandleFirst>());
        }
        if (!registration.Composed.Contains(by))
        {
            registration.Composed.Add(by);
        }
        var authentication = services.LastOrDefault(d => d.ServiceType == typeof(IAuthenticationService) && !d.IsKeyedService);
        if (authentication is null || !registration.Observers.Contains(authentication))
        {
            var key = new object();
            services.Add(authentication is null ? ServiceDescriptor.KeyedScoped<IAuthenticationService, AuthenticationService>(key) : Keyed(authentication, key, registration));
            if (authentication is not null)
            {
                services.Remove(authentication);
            }
            // As long-lived as what it wraps, so a consumer of the app's own service resolves as it did.
            Func<IServiceProvider, bool, object> made = (provider, outermost) => new EvidenceObserver(provider.GetRequiredKeyedService<IAuthenticationService>(key), outermost);
            var observer = new ServiceDescriptor(typeof(IAuthenticationService), provider => made(provider, true), authentication?.Lifetime ?? ServiceLifetime.Scoped);
            services.Add(observer);
            registration.Observers.Add(observer);
            registration.Made[observer] = made;
        }
        var evaluator = services.LastOrDefault(d => d.ServiceType == typeof(IPolicyEvaluator) && !d.IsKeyedService);
        if (evaluator is null || !registration.Evaluators.Contains(evaluator))
        {
            var key = new object();
            if (evaluator is not null)
            {
                services.Add(Keyed(evaluator, key, registration));
                services.Remove(evaluator);
            }
            // ASP.NET Core's own where authorization isn't registered yet, made only when authorization asks for it, which needs
            // authorization registered anyway: a Host that authenticates alone gains no dependency.
            var observed = ServiceDescriptor.Transient<IPolicyEvaluator>(provider => new ObservedEvaluator(evaluator is null
                ? ActivatorUtilities.CreateInstance<PolicyEvaluator>(provider)
                : provider.GetRequiredKeyedService<IPolicyEvaluator>(key)));
            services.Add(observed);
            registration.Evaluators.Add(observed);
        }
    }

    /// <summary>
    /// Marks <paramref name="scheme"/> one of Levee's: its handler's every answer recorded as <paramref name="kind"/>'s before the
    /// authentication service sees it. Its handler is wrapped as ASP.NET Core makes handlers, after every scheme is added.
    /// </summary>
    public static void Produce(IServiceCollection services, string scheme, EvidenceKind kind)
    {
        Own(services, scheme, kind);
        services.PostConfigure<AuthenticationOptions>(o =>
        {
            if (o.SchemeMap.TryGetValue(scheme, out var builder) && builder.HandlerType is { } handler && !typeof(ICapturedHandler).IsAssignableFrom(handler))
            {
                builder.HandlerType = (typeof(IAuthenticationSignInHandler).IsAssignableFrom(handler) ? typeof(CapturedSignInHandler<>)
                    : typeof(IAuthenticationRequestHandler).IsAssignableFrom(handler) ? typeof(CapturedRequestHandler<>)
                    : typeof(CapturedHandler<>)).MakeGenericType(handler);
            }
        });
    }

    /// <summary>
    /// Marks <paramref name="scheme"/> Levee's own: an answer to a call for it, or a ticket naming it, is never the app's.
    /// <paramref name="kind"/> null for one that answers nothing itself (a scheme forwarding to Levee's).
    /// </summary>
    public static void Own(IServiceCollection services, string scheme, EvidenceKind? kind = null)
    {
        if (!services.Any(d => d.ImplementationInstance is EvidenceScheme own && own.Scheme == scheme))
        {
            services.AddSingleton(new EvidenceScheme(scheme, kind));
        }
    }

    /// <summary>
    /// <paramref name="descriptor"/> registered under <paramref name="key"/> as it was, the container still making and disposing
    /// what it made; one of Levee's own observers so wrapped records nothing, since another now answers the request.
    /// </summary>
    internal static ServiceDescriptor Keyed(ServiceDescriptor descriptor, object key, EvidenceRegistration? registration = null) =>
        registration?.Made.TryGetValue(descriptor, out var made) == true ? new ServiceDescriptor(descriptor.ServiceType, key, (provider, _) => made(provider, false), descriptor.Lifetime)
        : descriptor.ImplementationInstance is { } instance ? new ServiceDescriptor(descriptor.ServiceType, key, instance)
        : descriptor.ImplementationFactory is { } factory ? new ServiceDescriptor(descriptor.ServiceType, key, (provider, _) => factory(provider), descriptor.Lifetime)
        : new ServiceDescriptor(descriptor.ServiceType, key, descriptor.ImplementationType!, descriptor.Lifetime);

    private sealed class Ending(Action end) : IDisposable
    {
        public void Dispose() => end();
    }

    /// <summary>The handle every request carries into work it starts, so MCP knows which request it answers, or that it's gone.</summary>
    private sealed class HandleFirst : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (http, inner) =>
            {
                var handle = RequestHandle.Begin(http);
                try
                {
                    await inner(http);
                }
                finally
                {
                    handle.End();
                }
            });
            next(app);
        };
    }
}


/// <summary>
/// The Host's authentication service, the app's own where it registered one, observed: each call it answers recorded as an
/// attempt, with what Levee's schemes answered within it. Only the outermost records, so one Levee wrapped again further in
/// never records twice.
/// </summary>
internal sealed class EvidenceObserver(IAuthenticationService inner, bool outermost) : IAuthenticationService, IEvidenceObserver
{
    public bool Outermost => outermost;

    public async Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme)
    {
        if (!outermost)
        {
            return await inner.AuthenticateAsync(context, scheme);
        }
        var (attempt, running) = EvidenceAttempts.Begin(scheme, context);
        // Which scheme is the default is read as the call runs: a provider answering by the request can name another later.
        var byDefault = scheme is null || attempt.Parent is null ? await DefaultSchemeAsync(context) : null;
        attempt.Resolved = scheme ?? byDefault;
        if (attempt.Parent is { } parent)
        {
            parent.Inner(attempt);
        }
        else
        {
            attempt.Default = scheme is null || byDefault == scheme;
            attempt.Execution = LeveeEvidence.Execution(context);
            LeveeEvidence.Of(context).Attempted(attempt);
            ObservedEvaluator.Participant(context, attempt);
        }
        try
        {
            var answer = await inner.AuthenticateAsync(context, scheme);
            attempt.Answered(answer.Succeeded ? AttemptState.Succeeded : answer.Failure is not null ? AttemptState.Failed : AttemptState.NoResult,
                answer, answer.Properties, answer.Ticket?.AuthenticationScheme, answer.Properties?.GetTokenValue(LeveeEvidence.Token));
            return answer;
        }
        finally
        {
            EvidenceAttempts.End(running);
        }
    }

    private static async Task<string?> DefaultSchemeAsync(HttpContext context) =>
        context.RequestServices.GetService<IAuthenticationSchemeProvider>() is { } schemes ? (await schemes.GetDefaultAuthenticateSchemeAsync())?.Name : null;

    public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => inner.ChallengeAsync(context, scheme, properties);

    public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => inner.ForbidAsync(context, scheme, properties);

    public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) =>
        inner.SignInAsync(context, scheme, principal, properties);

    public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => inner.SignOutAsync(context, scheme, properties);
}

/// <summary>
/// The Host's policy evaluator, the app's own where it registered one, observed: each evaluation of an endpoint's policy
/// recorded with the calls the evaluator itself made and the result object it returned, which is the result the request's
/// authorization publishes.
/// </summary>
internal sealed class ObservedEvaluator(IPolicyEvaluator inner) : IPolicyEvaluator
{
    /// <summary>A call the evaluator running now made itself: one of its participants.</summary>
    public static void Participant(HttpContext http, EvidenceAttempt attempt)
    {
        if (EvidenceEvaluations.Running is { } evaluation && ReferenceEquals(evaluation.Endpoint, http.GetEndpoint()))
        {
            evaluation.Participant(attempt);
        }
    }

    public async Task<AuthenticateResult> AuthenticateAsync(AuthorizationPolicy policy, HttpContext context)
    {
        var observed = context.RequestServices.GetService<IAuthenticationService>() is IEvidenceObserver { Outermost: true };
        var evaluation = new EvidenceEvaluation(policy.AuthenticationSchemes, inner.GetType() == typeof(PolicyEvaluator), observed, context.GetEndpoint())
        {
            Execution = LeveeEvidence.Execution(context),
            // Read as authorization reads it, before this evaluation authenticates anything that could change its answer.
            OfEndpointPolicy = await OfEndpointPolicyAsync(policy, context),
        };
        var running = EvidenceEvaluations.Begin(evaluation);
        try
        {
            var result = await inner.AuthenticateAsync(policy, context);
            evaluation.Returned = result;
            LeveeEvidence.Of(context).Evaluated(evaluation);
            return result;
        }
        finally
        {
            EvidenceEvaluations.End(running);
        }
    }

    /// <summary>
    /// Whether <paramref name="policy"/> authenticates as the endpoint's own does, as authorization combines it from the endpoint's
    /// metadata (its fallback where it names none; one of requirements alone naming no scheme): an evaluation of another
    /// policy, the Host's for its own ends, is never the endpoint's. Unknown (null) where the endpoint's policy can't be read
    /// again as authorization read it: none now, or a provider that no longer answers a name it named.
    /// </summary>
    private static async Task<bool?> OfEndpointPolicyAsync(AuthorizationPolicy policy, HttpContext context)
    {
        if (context.RequestServices.GetService<IAuthorizationPolicyProvider>() is not { } provider)
        {
            return null;
        }
        var endpoint = context.GetEndpoint();
        AuthorizationPolicy? own;
        try
        {
            own = await AuthorizationPolicy.CombineAsync(provider, endpoint?.Metadata.GetOrderedMetadata<IAuthorizeData>() ?? [],
                endpoint?.Metadata.GetOrderedMetadata<AuthorizationPolicy>() ?? []);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        IReadOnlyList<string>? schemes = own?.AuthenticationSchemes
            ?? (endpoint?.Metadata.GetOrderedMetadata<IAuthorizationRequirementData>() is { Count: > 0 } ? [] : null);
        return schemes?.ToHashSet(StringComparer.Ordinal).SetEquals(policy.AuthenticationSchemes);
    }

    /// <summary>
    /// The evaluation whose result authorization then decides on is the one the endpoint ran with: an evaluation middleware made
    /// for its own ends, before or after, isn't.
    /// </summary>
    public Task<PolicyAuthorizationResult> AuthorizeAsync(AuthorizationPolicy policy, AuthenticateResult authenticationResult, HttpContext context, object? resource)
    {
        if (LeveeEvidence.Existing(context)?.Evaluations().LastOrDefault(e => ReferenceEquals(e.Returned, authenticationResult)
            && ReferenceEquals(e.Endpoint, context.GetEndpoint()) && LeveeEvidence.SameRun(e.Execution, LeveeEvidence.Execution(context))) is { } evaluation)
        {
            evaluation.Authorized = true;
        }
        return inner.AuthorizeAsync(policy, authenticationResult, context, resource);
    }
}

/// <summary>
/// One of Levee's schemes' handlers, made as ASP.NET Core would make it, its every answer recorded before it's returned to
/// the authentication service: a success of its own ticket as a capture, a failure as one, both within the call it answers.
/// </summary>
internal class CapturedHandler<THandler>(IServiceProvider services) : IAuthenticationHandler, ICapturedHandler where THandler : IAuthenticationHandler
{
    // As ASP.NET Core's handler provider makes a handler: the container's where it registered one, else made anew.
    private readonly THandler _inner = services.GetService(typeof(THandler)) is THandler registered ? registered : ActivatorUtilities.CreateInstance<THandler>(services);
    private AuthenticationScheme? _scheme;
    private HttpContext? _http;
    private EvidenceCapture? _captured;
    private PresentedTickets.Ticket? _presented;
    private bool _failed;

    protected THandler Inner => _inner;

    public Task InitializeAsync(AuthenticationScheme scheme, HttpContext context)
    {
        (_scheme, _http) = (scheme, context);
        return _inner.InitializeAsync(scheme, context);
    }

    public async Task<AuthenticateResult> AuthenticateAsync()
    {
        var answer = await WatchedAsync(_inner.AuthenticateAsync);
        if (_scheme is { } scheme && _http is { } http)
        {
            Record(http, scheme.Name, Kind(http, scheme.Name), answer);
        }
        return answer;
    }

    /// <summary>
    /// Runs one of the handler's own operations, a cookie's ticket watched as the handler reads it, through the options it
    /// was made with. A cookie handler reads its cookie once, whichever of authenticating, signing in or out asks first, and
    /// keeps it: that first read is the one every answer of it is made of.
    /// </summary>
    protected async Task<T> WatchedAsync<T>(Func<Task<T>> operation)
    {
        if (_presented is not null || _http is not { } http || _scheme is not { } scheme || Kind(http, scheme.Name) is not (EvidenceKind.Browser or EvidenceKind.External)
            || _inner is not CookieAuthenticationHandler cookie)
        {
            return await operation();
        }
        var reading = PresentedTickets.Begin(cookie.Options);
        try
        {
            return await operation();
        }
        finally
        {
            PresentedTickets.End();
            _presented ??= reading.Read;
        }
    }

    private static EvidenceKind Kind(HttpContext http, string scheme) =>
        http.RequestServices.GetServices<EvidenceScheme>().FirstOrDefault(s => s.Scheme == scheme)?.Kind ?? EvidenceKind.Credential;

    public Task ChallengeAsync(AuthenticationProperties? properties) => _inner.ChallengeAsync(properties);

    public Task ForbidAsync(AuthenticationProperties? properties) => _inner.ForbidAsync(properties);

    private void Record(HttpContext http, string scheme, EvidenceKind kind, AuthenticateResult answer)
    {
        var evidence = LeveeEvidence.Of(http);
        if (answer is { Succeeded: true, Ticket: { } ticket, Properties: { } properties } && ticket.AuthenticationScheme == scheme)
        {
            if (_captured is null || !ReferenceEquals(_captured.Binding, properties))
            {
                _captured = Capture(http, evidence, scheme, kind, ticket.Principal, properties);
                if (_captured is not null)
                {
                    evidence.Captured(_captured);
                }
            }
            if (_captured is not null)
            {
                EvidenceAttempts.Current?.Captured(_captured);
            }
            return;
        }
        if (answer.Failure is not null)
        {
            if (!_failed)
            {
                _failed = true;
                evidence.Failed(scheme, kind);
                // A sign-in cookie refused only because its sign-in ended still says who it was, as its handler read it, for the
                // sign-out that ends in it.
                if (kind == EvidenceKind.Browser && evidence.Pended<EndedSignIn>(EndedSignIn.Key) is { } ended && _presented is { } presented)
                {
                    evidence.Captured(new EvidenceCapture(http, scheme, EvidenceKind.EndedBrowser, presented.Principal, presented.Items, ended, null, null, null));
                }
            }
            EvidenceAttempts.Current?.Failed(scheme);
        }
    }

    private EvidenceCapture? Capture(HttpContext http, RequestEvidence evidence, string scheme, EvidenceKind kind, ClaimsPrincipal principal, AuthenticationProperties properties)
    {
        var token = properties.GetTokenValue(LeveeEvidence.Token);
        var items = properties.Items;
        // A cookie's account is the one its ticket named as the handler read it, never what a validation event (Identity's,
        // or the app's in Levee's place) made of it; a cookie whose read Levee didn't see is no one's.
        if (kind is EvidenceKind.Browser or EvidenceKind.External)
        {
            if (_presented is not { } presented)
            {
                return null;
            }
            (principal, items) = (presented.Principal, presented.Items);
        }
        var validated = properties.Parameters.TryGetValue(LeveeEvidence.Validated, out var made) ? made as ValidatedCredential
            : token is not null ? evidence.Pended<ValidatedCredential>(token)
            : null;
        return new EvidenceCapture(http, scheme, kind, principal, items, properties, token,
            kind is EvidenceKind.Credential or EvidenceKind.Session ? validated ?? ValidatedCredential.Of(scheme, principal) : null, http.GetEndpoint(),
            properties.Parameters.Where(p => p.Key != LeveeEvidence.Validated).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal));
    }
}

/// <summary>
/// A cookie of Levee's as its handler read it, before any validation event ran: its data format and session store watched,
/// within the handler's own authentication, for the ticket they hand it. Watched once its options are final, so a format or
/// store the app set is the one watched.
/// </summary>
internal static class PresentedTickets
{
    private static readonly AsyncLocal<Reading?> Current = new();
    private static readonly Lock Gate = new();

    /// <summary>The ticket's principal and items, copied as they were read.</summary>
    public sealed record Ticket(ClaimsPrincipal Principal, IDictionary<string, string?> Items);

    public static Reading Begin(CookieAuthenticationOptions options)
    {
        lock (Gate)
        {
            if (options.TicketDataFormat is { } format and not Format)
            {
                options.TicketDataFormat = new Format(format);
            }
            if (options.SessionStore is { } store and not Store)
            {
                options.SessionStore = new Store(store);
            }
        }
        return Current.Value = new Reading(options.SessionStore is not null);
    }

    public static void End() => Current.Value = null;

    /// <summary>
    /// One authentication's read: the cookie's own ticket, or with a session store the one it keeps. The first of each is the
    /// handler's; any read after (one an event makes) is not the cookie's.
    /// </summary>
    public sealed class Reading(bool stored)
    {
        private Ticket? _unprotected;
        private Ticket? _retrieved;

        public Ticket? Read => stored ? _retrieved : _unprotected;

        public void Unprotected(AuthenticationTicket ticket) => _unprotected ??= Copy(ticket);

        public void Retrieved(AuthenticationTicket ticket) => _retrieved ??= Copy(ticket);

        private static Ticket Copy(AuthenticationTicket ticket) => new(EvidenceCapture.Copy(ticket.Principal), new Dictionary<string, string?>(ticket.Properties.Items));
    }

    private sealed class Format(ISecureDataFormat<AuthenticationTicket> inner) : ISecureDataFormat<AuthenticationTicket>
    {
        public string Protect(AuthenticationTicket data) => inner.Protect(data);

        public string Protect(AuthenticationTicket data, string? purpose) => inner.Protect(data, purpose);

        public AuthenticationTicket? Unprotect(string? protectedText) => Read(inner.Unprotect(protectedText));

        public AuthenticationTicket? Unprotect(string? protectedText, string? purpose) => Read(inner.Unprotect(protectedText, purpose));

        private static AuthenticationTicket? Read(AuthenticationTicket? ticket)
        {
            if (ticket is not null)
            {
                Current.Value?.Unprotected(ticket);
            }
            return ticket;
        }
    }

    private sealed class Store(ITicketStore inner) : ITicketStore
    {
        public Task<string> StoreAsync(AuthenticationTicket ticket) => inner.StoreAsync(ticket);

        public Task<string> StoreAsync(AuthenticationTicket ticket, CancellationToken cancellationToken) => inner.StoreAsync(ticket, cancellationToken);

        public Task<string> StoreAsync(AuthenticationTicket ticket, HttpContext httpContext, CancellationToken cancellationToken) =>
            inner.StoreAsync(ticket, httpContext, cancellationToken);

        public Task RenewAsync(string key, AuthenticationTicket ticket) => inner.RenewAsync(key, ticket);

        public Task RenewAsync(string key, AuthenticationTicket ticket, CancellationToken cancellationToken) => inner.RenewAsync(key, ticket, cancellationToken);

        public Task RenewAsync(string key, AuthenticationTicket ticket, HttpContext httpContext, CancellationToken cancellationToken) =>
            inner.RenewAsync(key, ticket, httpContext, cancellationToken);

        public async Task<AuthenticationTicket?> RetrieveAsync(string key) => Read(await inner.RetrieveAsync(key));

        public async Task<AuthenticationTicket?> RetrieveAsync(string key, CancellationToken cancellationToken) => Read(await inner.RetrieveAsync(key, cancellationToken));

        public async Task<AuthenticationTicket?> RetrieveAsync(string key, HttpContext httpContext, CancellationToken cancellationToken) =>
            Read(await inner.RetrieveAsync(key, httpContext, cancellationToken));

        public Task RemoveAsync(string key) => inner.RemoveAsync(key);

        public Task RemoveAsync(string key, CancellationToken cancellationToken) => inner.RemoveAsync(key, cancellationToken);

        public Task RemoveAsync(string key, HttpContext httpContext, CancellationToken cancellationToken) => inner.RemoveAsync(key, httpContext, cancellationToken);

        private static AuthenticationTicket? Read(AuthenticationTicket? ticket)
        {
            if (ticket is not null)
            {
                Current.Value?.Retrieved(ticket);
            }
            return ticket;
        }
    }
}

/// <summary>A wrapped handler that answers requests of its own (OpenIddict's validation).</summary>
internal sealed class CapturedRequestHandler<THandler>(IServiceProvider services) : CapturedHandler<THandler>(services), IAuthenticationRequestHandler
    where THandler : IAuthenticationRequestHandler
{
    public Task<bool> HandleRequestAsync() => Inner.HandleRequestAsync();
}

/// <summary>A wrapped handler that signs in and out (a cookie's).</summary>
internal sealed class CapturedSignInHandler<THandler>(IServiceProvider services) : CapturedHandler<THandler>(services), IAuthenticationSignInHandler
    where THandler : IAuthenticationSignInHandler
{
    public Task SignInAsync(ClaimsPrincipal user, AuthenticationProperties? properties) => WatchedAsync(async () =>
    {
        await Inner.SignInAsync(user, properties);
        return true;
    });

    public Task SignOutAsync(AuthenticationProperties? properties) => WatchedAsync(async () =>
    {
        await Inner.SignOutAsync(properties);
        return true;
    });
}


/// <summary>
/// The Host refuses to start where an authentication service or a policy evaluator was registered after Levee's: what decides a
/// request's authentication would then be something Levee can't see. Where Identity composed, so too an antiforgery data
/// provider, which would replace the provider's form binding.
/// </summary>
internal sealed class EvidenceAtStart(EvidenceRegistration registration, IOptions<AuthenticationOptions> options) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var keysDefault = (options.Value.DefaultAuthenticateScheme ?? options.Value.DefaultScheme) == ApiKeyText.Scheme;
        if (After(typeof(IAuthenticationService), registration.Observers) is { } authentication)
        {
            throw new InvalidOperationException(EvidenceChecks.AuthenticationRegisteredAfter.Format(authentication, EvidenceChecks.Above(registration.Composed, keysDefault)));
        }
        if (After(typeof(IPolicyEvaluator), registration.Evaluators) is { } evaluator)
        {
            throw new InvalidOperationException(EvidenceChecks.EvaluatorRegisteredAfter.Format(evaluator, EvidenceChecks.Above(registration.Composed, keysDefault)));
        }
        if (registration.Forms.Count > 0 && After(typeof(Microsoft.AspNetCore.Antiforgery.IAntiforgeryAdditionalDataProvider), registration.Forms) is { } forms)
        {
            throw new InvalidOperationException(EvidenceChecks.FormsRegisteredAfter.Format(forms, EvidenceChecks.Above([EvidenceComposed.Identity])));
        }
        return Task.CompletedTask;

        string? After(Type type, List<object> ours) =>
            ((IServiceCollection)registration.Services).LastOrDefault(d => d.ServiceType == type && !d.IsKeyedService) is { } last && !ours.Contains(last)
                ? last.ImplementationType?.Name ?? last.ImplementationInstance?.GetType().Name ?? "a factory"
                : null;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
