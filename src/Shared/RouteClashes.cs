using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Levee;

/// <summary>
/// An endpoint of the app's that answers what Levee answers: one that would take every request of an endpoint Levee maps
/// (<see cref="LeveeRoute"/> its metadata), or a path Levee answers before routing (a handler's callback, Vite's prefix), so
/// one of them never runs, or neither does (routing's ambiguous match). Read from the endpoints as the Host built them, a
/// group's prefix in each.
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

    public static IEnumerable<string> Problems(IServiceProvider services, IEnumerable<Answered> answered)
    {
        var endpoints = services.GetService<EndpointDataSource>()?.Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<ISuppressMatchingMetadata>()?.SuppressMatching != true).ToList() ?? [];
        var apps = endpoints.Where(e => e.Metadata.GetMetadata<LeveeRoute>() is null).ToList();
        foreach (var levee in endpoints.Where(e => e.Metadata.GetMetadata<LeveeRoute>() is not null))
        {
            foreach (var app in apps.Where(a => Takes(a, levee)))
            {
                yield return levee.Metadata.GetMetadata<LeveeRoute>()!.Refusal("/" + levee.RoutePattern.RawText?.TrimStart('/'), Named(app));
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
    /// Whether <paramref name="app"/> matches every request <paramref name="levee"/> does, and is chosen first or as well: the
    /// same segments (a literal, or a parameter of the same kind held to the same constraints), the same precedence, an order
    /// no later, and a method and a host they share.
    /// </summary>
    private static bool Takes(RouteEndpoint app, RouteEndpoint levee)
    {
        var (a, l) = (app.RoutePattern, levee.RoutePattern);
        return app.Order <= levee.Order && a.InboundPrecedence == l.InboundPrecedence && a.PathSegments.Count == l.PathSegments.Count
            && a.PathSegments.Zip(l.PathSegments).All(s => Same(s.First, s.Second))
            && Share(app.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods, levee.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods)
            && Share(app.Metadata.GetMetadata<IHostMetadata>()?.Hosts, levee.Metadata.GetMetadata<IHostMetadata>()?.Hosts);
    }

    private static bool Same(RoutePatternPathSegment a, RoutePatternPathSegment b) => (a.Parts, b.Parts) switch
    {
        ([RoutePatternLiteralPart x], [RoutePatternLiteralPart y]) => string.Equals(x.Content, y.Content, StringComparison.OrdinalIgnoreCase),
        ([RoutePatternParameterPart x], [RoutePatternParameterPart y]) => x.IsCatchAll == y.IsCatchAll && x.IsOptional == y.IsOptional
            && x.ParameterPolicies.Select(p => p.Content).SequenceEqual(y.ParameterPolicies.Select(p => p.Content), StringComparer.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>Whether two lists of what an endpoint is held to (its methods, its hosts) leave a request both take: none is any.</summary>
    private static bool Share(IReadOnlyList<string>? a, IReadOnlyList<string>? b) =>
        a is not { Count: > 0 } || b is not { Count: > 0 } || a.Contains("*") || b.Contains("*") || a.Intersect(b, StringComparer.OrdinalIgnoreCase).Any();

    /// <summary>
    /// Whether <paramref name="app"/> takes a request at <paramref name="answered"/>'s path, which never reaches it: its route
    /// that literal path, or for a subtree, its leading literal segments the path or beneath it.
    /// </summary>
    private static bool Reaches(RouteEndpoint app, Answered answered)
    {
        var literal = app.RoutePattern.PathSegments.TakeWhile(s => s.Parts is [RoutePatternLiteralPart]).Select(s => ((RoutePatternLiteralPart)s.Parts[0]).Content).ToList();
        var path = "/" + string.Join('/', literal);
        return answered.Subtree
            ? AppPaths.Within(path, answered.Path)
            : literal.Count == app.RoutePattern.PathSegments.Count && string.Equals(path, answered.Path, StringComparison.OrdinalIgnoreCase);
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
