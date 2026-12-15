using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Levee;

/// <summary>
/// An endpoint of the app's at the very path one of Levee's answers, on a method both take: its route a literal path (a
/// group's prefix in it), the same as Levee's (made literal by the values it's asked with) or one Levee answers before
/// routing (a handler's callback, the assets' prefix), which it never reaches. Nothing else is judged: a route with a
/// parameter, a constraint or a catch-all, or an endpoint held to a host, a group's prefix or host included, is left to
/// routing. Read from the endpoints of the builder the Levee call mapped on (a branch's own <c>UseEndpoints</c> is a table
/// of its own).
/// </summary>
internal static class RouteClashes
{
    /// <summary>A path Levee answers before any endpoint is matched, on every method: every path beneath it too where <paramref name="Subtree"/>.</summary>
    public readonly record struct Answered(LeveeRoute Route, string Path, bool Subtree);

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
    /// built, so the caller refuses to map. Only the endpoints of the builder it's mapped on are read: a branch's own
    /// <c>UseEndpoints</c> is a routing table of its own, and a group names no builder it's in.
    /// </summary>
    public static bool CheckOnceStarted(IEndpointRouteBuilder endpoints, string mapping, Func<IServiceProvider, IEnumerable<Answered>> answered)
    {
        if (endpoints.ServiceProvider.GetService<StartedChecks>() is not { } checks)
        {
            return false;
        }
        checks.Add($"{mapping}:{RuntimeHelpers.GetHashCode(endpoints)}", services =>
            Problems(services, endpoints.DataSources.SelectMany(d => d.Endpoints), answered(services)));
        return true;
    }

    private static IEnumerable<string> Problems(IServiceProvider services, IEnumerable<Endpoint> all, IEnumerable<Answered> answered)
    {
        var mapped = all.OfType<RouteEndpoint>().ToList();
        if (Prefix(services, mapped) is not { } prefix)
        {
            yield break;
        }
        var endpoints = mapped.Where(e => e.Metadata.GetMetadata<ISuppressMatchingMetadata>()?.SuppressMatching != true && Hosts(e) == 0).ToList();
        var apps = endpoints.Where(e => e.Metadata.GetMetadata<LeveeRoute>() is null)
            .Select(e => (Endpoint: e, Path: e.RoutePattern.ParameterPolicies.Count == 0 ? Literal(prefix, e.RoutePattern, null) : null))
            .Where(a => a.Path is not null).Select(a => (a.Endpoint, Path: a.Path!)).ToList();
        foreach (var levee in endpoints)
        {
            if (levee.Metadata.GetMetadata<LeveeRoute>() is not { } route)
            {
                continue;
            }
            var paths = (route.Values(services) ?? []).Select(v => Literal(prefix, levee.RoutePattern, v)).Append(Literal(prefix, levee.RoutePattern, null)).OfType<string>().ToList();
            foreach (var (app, path) in apps)
            {
                if (paths.FirstOrDefault(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) is { } taken && Share(app, levee))
                {
                    yield return route.Refusal(taken, Named(app));
                }
            }
        }
        foreach (var path in answered)
        {
            var at = path.Path.Length > 1 ? path.Path.TrimEnd('/') : path.Path;
            foreach (var (app, reached) in apps.Where(a => path.Subtree ? AppPaths.Within(a.Path, at) : string.Equals(a.Path, at, StringComparison.OrdinalIgnoreCase)))
            {
                yield return path.Route.Refusal(path.Subtree ? reached : path.Path, Named(app));
            }
        }
    }

    /// <summary>
    /// The literal path routing puts before every route in a builder's own table (<paramref name="mapped"/>), read from the
    /// Host's built table, which holds one of Levee's endpoints there whole: none for the app's own builder, a group's prefix,
    /// which its own table leaves out. Null where that's no literal path, the group holds its endpoints to a host, or the
    /// builder is never routed: nothing in it is then a literal path the Host answers.
    /// </summary>
    private static string? Prefix(IServiceProvider services, IReadOnlyList<RouteEndpoint> mapped)
    {
        var built = services.GetService<EndpointDataSource>()?.Endpoints.OfType<RouteEndpoint>().ToList() ?? [];
        foreach (var own in mapped)
        {
            if (own.Metadata.GetMetadata<LeveeRoute>() is not { } route || mapped.Count(e => ReferenceEquals(e.Metadata.GetMetadata<LeveeRoute>(), route)) != 1
                || built.Where(e => ReferenceEquals(e.Metadata.GetMetadata<LeveeRoute>(), route)).ToList() is not [var whole])
            {
                continue;
            }
            var before = whole.RoutePattern.PathSegments.SkipLast(own.RoutePattern.PathSegments.Count).ToList();
            return before.All(s => s.Parts is [RoutePatternLiteralPart]) && whole.RoutePattern.ParameterPolicies.Count == own.RoutePattern.ParameterPolicies.Count
                && Hosts(whole) == Hosts(own)
                ? string.Concat(before.Select(s => "/" + ((RoutePatternLiteralPart)s.Parts[0]).Content))
                : null;
        }
        return null;
    }

    private static int Hosts(RouteEndpoint endpoint) => endpoint.Metadata.GetMetadata<IHostMetadata>()?.Hosts.Count ?? 0;

    /// <summary>The one path <paramref name="pattern"/> matches beneath <paramref name="prefix"/>, each parameter one <paramref name="values"/> names; null where it matches others.</summary>
    private static string? Literal(string prefix, RoutePattern pattern, IReadOnlyDictionary<string, string>? values)
    {
        var segments = new List<string>();
        foreach (var segment in pattern.PathSegments)
        {
            switch (segment.Parts)
            {
                case [RoutePatternLiteralPart literal]:
                    segments.Add(literal.Content);
                    break;
                case [RoutePatternParameterPart parameter] when values?.TryGetValue(parameter.Name, out var value) == true:
                    segments.Add(value);
                    break;
                default:
                    return null;
            }
        }
        var path = (prefix + "/" + string.Join('/', segments)).TrimEnd('/');
        return path.Length > 0 ? path : "/";
    }

    /// <summary>Whether a request's method reaches both: one held to no method takes every one.</summary>
    private static bool Share(RouteEndpoint app, RouteEndpoint levee) =>
        Methods(app) is not { Count: > 0 } a || Methods(levee) is not { Count: > 0 } b || a.Intersect(b, StringComparer.OrdinalIgnoreCase).Any();

    private static IReadOnlyList<string>? Methods(RouteEndpoint endpoint) => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;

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
