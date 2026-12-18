using System.Runtime.CompilerServices;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

// Compiled into Levee.Web and Levee.AspNetCore from this one file: a consent is mapped the same way in a web and a Host part,
// each side saying how its browser's session is read and sent as.

/// <summary>How one side reads the browser's session a consent acts for, and sends as it.</summary>
internal interface IConsentSide
{
    /// <summary>The checks this side's mapping refuses with, each naming its own shape.</summary>
    ConsentMappingChecks Checks { get; }

    /// <summary>The session the form is rendered for and the begin acts for, else null.</summary>
    Task<ClaimsPrincipal?> SessionAsync(HttpContext http);

    /// <summary>The form's page asked for with no session: the session's own sign-in.</summary>
    Task ChallengeAsync(HttpContext http);

    /// <summary>The form's page held to the session as routing authorizes it, whatever the app's fallback or group policy names.</summary>
    void RequireSession(IEndpointConventionBuilder form);

    /// <summary>What marks the form's and the begin's endpoints as this side's.</summary>
    object[] Metadata { get; }

    Task<Result<OAuthConsentRequest>> BeginAsync(HttpContext http, IOperation<OAuthConsentRequest> begin);

    Task<Result<Unit>> FinishAsync(HttpContext http, IOperation<Unit> finish);
}

/// <summary>What a consent's mapping refuses as it's mapped or built, each in the words of the side that maps it.</summary>
internal sealed record ConsentMappingChecks(Func<string, string, string> BeginNotAConsent, Func<string, string> NoAntiforgery, Func<string, string> CallbackNotLiteral,
    Func<string, string> CallbackTwice);

/// <summary>
/// One consent's callback, its finish and its caller, with each form that begins it beneath: every endpoint it maps takes
/// every convention the app adds to it, whenever it adds it.
/// </summary>
internal sealed class ConsentMapping : IEndpointConventionBuilder
{
    // Each routing table's consent callbacks, as built: one path (and host) answered by two would leave the vendor's return ambiguous.
    private static readonly ConditionalWeakTable<IServiceProvider, List<(ConsentMapping Mapping, string Path, IReadOnlyCollection<string> Hosts)>> Built = [];

    private readonly IEndpointRouteBuilder _endpoints;
    private readonly IConsentSide _side;
    private readonly Func<OAuthConsentCallback, IOperation<Unit>> _finish;
    private readonly List<IEndpointConventionBuilder> _mapped = [];
    private readonly List<Action<EndpointBuilder>> _conventions = [];
    private readonly List<Action<EndpointBuilder>> _finally = [];

    /// <summary>The callback's path as built (its group's prefix in it), escaped, beneath the mount; null until the endpoints are built.</summary>
    private string? _callback;

    public ConsentMapping(IEndpointRouteBuilder endpoints, string callback, Func<OAuthConsentCallback, IOperation<Unit>> finish, IConsentSide side)
    {
        // The begin is a form's POST checked by antiforgery: a host without it would refuse every begin, so it doesn't map.
        if (endpoints.ServiceProvider.GetService<IAntiforgery>() is null)
        {
            throw new InvalidOperationException(side.Checks.NoAntiforgery(callback));
        }
        (_endpoints, _side, _finish) = (endpoints, side, finish);
        var mapped = endpoints.MapGet(callback, (RequestDelegate)CallbackAsync).ExcludeFromDescription();
        ((IEndpointConventionBuilder)mapped).Finally(built => _callback = Held(built));
        Keep(mapped);
    }

    /// <summary>
    /// The form's page at <paramref name="path"/> (<paramref name="page"/>, or Levee's plain one where null), and its begin, a POST
    /// there answered by the operation <paramref name="begin"/> returns from what the request binds.
    /// </summary>
    public void Form(string path, Delegate begin, Type? page)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(begin);
        if (!typeof(IOperation<OAuthConsentRequest>).IsAssignableFrom(begin.Method.ReturnType))
        {
            throw new InvalidOperationException(_side.Checks.BeginNotAConsent(path, Named(begin.Method.ReturnType)));
        }
        var form = _endpoints.MapGet(path, (HttpContext http) => ConsentRoutes.FormAsync(http, _side, page)).ExcludeFromDescription().WithMetadata(_side.Metadata);
        _side.RequireSession(form);
        // The begin checks the token itself, for the session it acts for, so an expired form reaches the app's page rather
        // than the host's own check against another scheme's caller.
        var post = _endpoints.MapPost(path, begin).DisableAntiforgery().ExcludeFromDescription().WithMetadata(_side.Metadata);
        // Only the begin's own answer is sent: a binding's refusal or a filter of the app's that answered first stands as it is.
        post.AddEndpointFilter(async (context, next) => await next(context) is var answered && (answered is null || answered is IOperation<OAuthConsentRequest>)
            ? await ConsentRoutes.BegunAsync(context.HttpContext, answered as IOperation<OAuthConsentRequest>, _side, _callback)
            : answered);
        // Admitted before anything is bound: a form that expired is the app's page even where what it posts no longer binds.
        ((IEndpointConventionBuilder)post).Finally(built =>
        {
            var bound = built.RequestDelegate!;
            built.RequestDelegate = async http =>
            {
                if (await ConsentRoutes.AdmitAsync(http, _side) is { } refused)
                {
                    await refused.ExecuteAsync(http);
                    return;
                }
                await bound(http);
            };
        });
        Keep(form);
        Keep(post);
    }

    private async Task CallbackAsync(HttpContext http) =>
        await (await ConsentRoutes.CallbackAsync(http, received => _side.FinishAsync(http, _finish(received)))).ExecuteAsync(http);

    private static string Named(Type type) => type.IsGenericType
        ? $"{type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)]}<{string.Join(", ", type.GetGenericArguments().Select(Named))}>"
        : type.Name;

    public void Add(Action<EndpointBuilder> convention)
    {
        _conventions.Add(convention);
        foreach (var mapped in _mapped)
        {
            mapped.Add(convention);
        }
    }

    public void Finally(Action<EndpointBuilder> finallyConvention)
    {
        _finally.Add(finallyConvention);
        foreach (var mapped in _mapped)
        {
            mapped.Finally(finallyConvention);
        }
    }

    private void Keep(IEndpointConventionBuilder mapped)
    {
        foreach (var convention in _conventions)
        {
            mapped.Add(convention);
        }
        foreach (var convention in _finally)
        {
            mapped.Finally(convention);
        }
        _mapped.Add(mapped);
    }

    /// <summary>
    /// The callback as the host built it: a literal path, so the begin can hold the vendor's redirect URI to it exactly, and the
    /// only one of its routing table's consent callbacks at that path and host.
    /// </summary>
    private string Held(EndpointBuilder built)
    {
        var pattern = ((RouteEndpointBuilder)built).RoutePattern;
        var path = RouteClashes.Literal(pattern, null) ?? throw new InvalidOperationException(_side.Checks.CallbackNotLiteral(pattern.RawText ?? ""));
        var hosts = built.Metadata.OfType<IHostMetadata>().LastOrDefault()?.Hosts ?? [];
        var held = Built.GetOrCreateValue(built.ApplicationServices);
        lock (held)
        {
            if (held.FirstOrDefault(h => h.Mapping != this && string.Equals(h.Path, path, StringComparison.OrdinalIgnoreCase)
                && (h.Hosts.Count == 0 || hosts.Count == 0 || h.Hosts.Intersect(hosts, StringComparer.OrdinalIgnoreCase).Any())) is { Mapping: not null })
            {
                throw new InvalidOperationException(_side.Checks.CallbackTwice(path));
            }
            held.RemoveAll(h => h.Mapping == this);
            held.Add((this, path, hosts));
        }
        return new PathString(path).ToUriComponent();
    }
}
