using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Levee;

/// <summary>
/// An endpoint of the app's that answers what Levee answers: one routing would choose over an endpoint Levee maps
/// (<see cref="LeveeRoute"/> its metadata), or tie with it (an ambiguous match), for a request Levee's is there to answer;
/// or one at a path Levee answers before routing (a handler's callback, Vite's prefix), which it never reaches. Read from the
/// endpoints of the builder the Levee call mapped on (a branch's own <c>UseEndpoints</c> is a table of its own), a group's
/// prefix in each.
/// </summary>
internal static class RouteClashes
{
    /// <summary>A path Levee answers before any endpoint is matched, on every method: every path beneath it too where <paramref name="Subtree"/>.</summary>
    public readonly record struct Answered(LeveeRoute Route, string Path, bool Subtree);

    /// <summary>Stands for a parameter's value where a route of Levee's names none it's asked with: no route's literal.</summary>
    private const string Any = "levee-any-value";

    /// <summary>
    /// <see cref="StartedChecks"/> and a runner of this package's, for a composition (a web, sign-in) whose Host may have no unit
    /// of work to run them: whichever runner the Host has runs them, once.
    /// </summary>
    public static void Register(IServiceCollection services)
    {
        StartedChecks.Register(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, Runner>());
    }

    /// <summary>
    /// Adds the check of what <paramref name="endpoints"/> holds once the Host has built it, with what <paramref name="mapping"/>
    /// answers before routing; false where nothing composed registered the checks, which nothing registers once the app is
    /// built, so the caller refuses to map. A group's builder holds only the group: it's read against every endpoint the Host has.
    /// </summary>
    public static bool CheckOnceStarted(IEndpointRouteBuilder endpoints, string mapping, Func<IServiceProvider, IEnumerable<Answered>> answered)
    {
        if (endpoints.ServiceProvider.GetService<StartedChecks>() is not { } checks)
        {
            return false;
        }
        checks.Add($"{mapping}:{RuntimeHelpers.GetHashCode(endpoints)}", services =>
            Problems(services, endpoints is RouteGroupBuilder
                ? services.GetService<EndpointDataSource>()?.Endpoints ?? []
                : endpoints.DataSources.SelectMany(d => d.Endpoints), answered(services)));
        return true;
    }

    private static IEnumerable<string> Problems(IServiceProvider services, IEnumerable<Endpoint> all, IEnumerable<Answered> answered)
    {
        var endpoints = all.OfType<RouteEndpoint>().Where(e => e.Metadata.GetMetadata<ISuppressMatchingMetadata>()?.SuppressMatching != true).ToList();
        var apps = endpoints.Where(e => e.Metadata.GetMetadata<LeveeRoute>() is null).ToList();
        var policies = services.GetService<ParameterPolicyFactory>();
        foreach (var levee in endpoints.Where(e => e.Metadata.GetMetadata<LeveeRoute>() is not null))
        {
            var route = levee.Metadata.GetMetadata<LeveeRoute>()!;
            var asked = Asked(levee, route, services).ToList();
            foreach (var app in apps)
            {
                if (asked.FirstOrDefault(a => Takes(app, levee, a.Path, policies)) is { Shown: not null } taken)
                {
                    yield return route.Refusal(taken.Shown, Named(app));
                }
            }
        }
        foreach (var path in answered)
        {
            foreach (var app in apps.Where(a => Reaches(a, path)))
            {
                yield return path.Route.Refusal(path.Path, Named(app));
            }
        }
    }

    /// <summary>
    /// The paths <paramref name="levee"/> is asked at: its route as it's written, or with each set of values it names (an
    /// operation's), shown as the path; a parameter it names none for stands for any value, shown as its route.
    /// </summary>
    private static IEnumerable<(string Path, string Shown)> Asked(RouteEndpoint levee, LeveeRoute route, IServiceProvider services)
    {
        var pattern = levee.RoutePattern;
        foreach (var values in route.Values(services) ?? [new Dictionary<string, string>()])
        {
            var segments = pattern.PathSegments.Select(s => string.Concat(s.Parts.Select(p => p switch
            {
                RoutePatternLiteralPart literal => literal.Content,
                RoutePatternSeparatorPart separator => separator.Content,
                RoutePatternParameterPart parameter => values.TryGetValue(parameter.Name, out var value) ? value : Any,
                _ => "",
            })));
            var path = "/" + string.Join('/', segments);
            yield return (path, path.Contains(Any, StringComparison.Ordinal) ? "/" + pattern.RawText?.TrimStart('/') : path);
        }
    }

    /// <summary>
    /// Whether routing would send a request at <paramref name="path"/> that <paramref name="levee"/> takes to
    /// <paramref name="app"/>, or find them both (an ambiguous match): the app's route matches it (its constraints too), they
    /// share a method and a host, and the app's ranks no lower, as routing ranks them: order, then precedence, then an
    /// endpoint held to methods, then to hosts, over one that isn't.
    /// </summary>
    private static bool Takes(RouteEndpoint app, RouteEndpoint levee, string path, ParameterPolicyFactory? policies)
    {
        var (appMethods, leveeMethods) = (app.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods, levee.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods);
        var (appHosts, leveeHosts) = (app.Metadata.GetMetadata<IHostMetadata>()?.Hosts, levee.Metadata.GetMetadata<IHostMetadata>()?.Hosts);
        if (!Share(appMethods, leveeMethods) || !Share(appHosts, leveeHosts) || !Matches(app.RoutePattern, path, policies))
        {
            return false;
        }
        int[] ranks =
        [
            app.Order.CompareTo(levee.Order),
            app.RoutePattern.InboundPrecedence.CompareTo(levee.RoutePattern.InboundPrecedence),
            Held(leveeMethods).CompareTo(Held(appMethods)),
            Held(leveeHosts).CompareTo(Held(appHosts)),
        ];
        return ranks.FirstOrDefault(r => r != 0) <= 0;
    }

    private static int Held(IReadOnlyList<string>? to) => to is { Count: > 0 } ? 1 : 0;

    /// <summary>Whether two lists of what an endpoint is held to (its methods, its hosts) leave a request both take: none is any.</summary>
    private static bool Share(IReadOnlyList<string>? a, IReadOnlyList<string>? b) =>
        a is not { Count: > 0 } || b is not { Count: > 0 } || a.Contains("*") || b.Contains("*") || a.Intersect(b, StringComparer.OrdinalIgnoreCase).Any();

    /// <summary>Whether <paramref name="pattern"/> matches <paramref name="path"/>, as routing reads a request's path, its constraints held.</summary>
    private static bool Matches(RoutePattern pattern, string path, ParameterPolicyFactory? policies)
    {
        var values = new RouteValueDictionary();
        if (!new TemplateMatcher(new RouteTemplate(pattern), new RouteValueDictionary(pattern.Defaults)).TryMatch(path, values))
        {
            return false;
        }
        foreach (var (name, references) in pattern.ParameterPolicies)
        {
            // Any value at all: a constrained parameter takes some of them, which needn't be one Levee's is asked at.
            if (values.TryGetValue(name, out var value) && value is string text && text.Contains(Any, StringComparison.Ordinal))
            {
                return false;
            }
            foreach (var reference in references)
            {
                try
                {
                    if (policies?.Create(pattern.GetParameter(name), reference) is IRouteConstraint constraint
                        && !constraint.Match(null, null, name, values, RouteDirection.IncomingRequest))
                    {
                        return false;
                    }
                }
                catch (Exception e) when (e is InvalidOperationException or ArgumentException or NullReferenceException)
                {
                    // One that reads the request can't be judged without one: taken as matching, as it may.
                }
            }
        }
        return true;
    }

    /// <summary>
    /// Whether <paramref name="app"/> takes a request at <paramref name="answered"/>'s path, which never reaches it: its route
    /// that literal path (one trailing slash the same), or for a subtree, its leading literal segments the path or beneath it.
    /// </summary>
    private static bool Reaches(RouteEndpoint app, Answered answered)
    {
        var literal = app.RoutePattern.PathSegments.TakeWhile(s => s.Parts is [RoutePatternLiteralPart]).Select(s => ((RoutePatternLiteralPart)s.Parts[0]).Content).ToList();
        var path = "/" + string.Join('/', literal);
        var at = answered.Path.Length > 1 ? answered.Path.TrimEnd('/') : answered.Path;
        return answered.Subtree
            ? AppPaths.Within(path, at)
            : literal.Count == app.RoutePattern.PathSegments.Count && string.Equals(path, at, StringComparison.OrdinalIgnoreCase);
    }

    private static string Named(RouteEndpoint app) => $"the app's own endpoint '{app.DisplayName ?? app.RoutePattern.RawText}'";

    private sealed class Runner(IServiceProvider services) : IHostedLifecycleService
    {
        public Task StartedAsync(CancellationToken cancellationToken) => StartedChecks.RunAsync(services);

        public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
