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
    /// built, so the caller refuses to map. Only the endpoints the builder it's mapped on reaches are read: a branch's own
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
        var endpoints = all.OfType<RouteEndpoint>().Where(e => e.Metadata.GetMetadata<ISuppressMatchingMetadata>()?.SuppressMatching != true).ToList();
        var apps = endpoints.Where(e => e.Metadata.GetMetadata<LeveeRoute>() is null).ToList();
        var policies = services.GetService<ParameterPolicyFactory>();
        foreach (var levee in endpoints.Where(e => e.Metadata.GetMetadata<LeveeRoute>() is not null))
        {
            var route = levee.Metadata.GetMetadata<LeveeRoute>()!;
            var asked = Asked(levee, route, services).ToList();
            foreach (var app in apps)
            {
                if (asked.FirstOrDefault(a => Takes(app, levee, a.Parts, policies)) is { Shown: not null } taken)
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

    /// <summary>A segment of a request Levee's route is asked: a value, or a parameter it names no value for, which may be any it takes.</summary>
    private readonly record struct Part(string? Value, RoutePatternParameterPart? Parameter);

    /// <summary>
    /// The requests <paramref name="levee"/> is asked: its route as it's written, or with each set of values it names (an
    /// operation's), shown as the path; a parameter it names no value for may be any it takes, shown as its route.
    /// </summary>
    private static IEnumerable<(IReadOnlyList<Part> Parts, string Shown)> Asked(RouteEndpoint levee, LeveeRoute route, IServiceProvider services)
    {
        var pattern = levee.RoutePattern;
        foreach (var values in route.Values(services) ?? [new Dictionary<string, string>()])
        {
            var parts = pattern.PathSegments.Select(s => s.Parts switch
            {
                [RoutePatternLiteralPart literal] => new Part(literal.Content, null),
                [RoutePatternParameterPart parameter] => values.TryGetValue(parameter.Name, out var value) ? new Part(value, null) : new Part(null, parameter),
                _ => new Part(null, null),
            }).ToList();
            yield return (parts, parts.Any(p => p.Value is null) ? "/" + pattern.RawText?.TrimStart('/') : "/" + string.Join('/', parts.Select(p => p.Value)));
        }
    }

    /// <summary>
    /// Whether routing would send a request <paramref name="levee"/> is asked (<paramref name="parts"/>) to <paramref name="app"/>,
    /// or find them both (an ambiguous match): the app's route may match it, they share a method and a host, and the app's ranks
    /// no lower, as routing ranks them: order, then precedence, then an endpoint held to methods, then to hosts, over one that isn't.
    /// </summary>
    private static bool Takes(RouteEndpoint app, RouteEndpoint levee, IReadOnlyList<Part> parts, ParameterPolicyFactory? policies)
    {
        var (appMethods, leveeMethods) = (app.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods, levee.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods);
        var (appHosts, leveeHosts) = (app.Metadata.GetMetadata<IHostMetadata>()?.Hosts, levee.Metadata.GetMetadata<IHostMetadata>()?.Hosts);
        if (!Share(appMethods, leveeMethods) || !Hosts(appHosts, leveeHosts) || !Matches(app.RoutePattern, parts, policies))
        {
            return false;
        }
        int[] ranks =
        [
            app.Order.CompareTo(levee.Order),
            app.RoutePattern.InboundPrecedence.CompareTo(levee.RoutePattern.InboundPrecedence),
            Held(leveeMethods).CompareTo(Held(appMethods)),
            Held(leveeHosts).CompareTo(Held(appHosts)),
            Specific(leveeHosts).CompareTo(Specific(appHosts)),
        ];
        return ranks.FirstOrDefault(r => r != 0) <= 0;
    }

    private static int Held(IReadOnlyList<string>? to) => to is { Count: > 0 } ? 1 : 0;

    /// <summary>How narrowly a list of hosts holds an endpoint, as a request's host picks the narrower: a host named over a wildcard, a port over any.</summary>
    private static int Specific(IReadOnlyList<string>? hosts) => hosts is { Count: > 0 }
        ? hosts.Max(h => Split(h) is var (host, port) ? (host == "*" ? 0 : host.StartsWith("*.", StringComparison.Ordinal) ? 2 : 4) + (port == "*" ? 0 : 1) : 0)
        : 0;

    /// <summary>Whether two lists of methods leave a request both take: none is any.</summary>
    private static bool Share(IReadOnlyList<string>? a, IReadOnlyList<string>? b) =>
        a is not { Count: > 0 } || b is not { Count: > 0 } || a.Intersect(b, StringComparer.OrdinalIgnoreCase).Any();

    /// <summary>
    /// Whether two lists of hosts leave a request both take, read as routing reads them: none is any, a host with no port is
    /// any port (<c>example.test</c> is <c>example.test:*</c>), <c>*</c> any host, <c>*.example.test</c> any beneath it.
    /// </summary>
    private static bool Hosts(IReadOnlyList<string>? a, IReadOnlyList<string>? b) =>
        a is not { Count: > 0 } || b is not { Count: > 0 } || a.Any(x => b.Any(y => Host(x, y)));

    private static bool Host(string a, string b)
    {
        var ((aHost, aPort), (bHost, bPort)) = (Split(a), Split(b));
        return (aPort == "*" || bPort == "*" || aPort == bPort) && (Covers(aHost, bHost) || Covers(bHost, aHost));
    }

    private static (string Host, string Port) Split(string host)
    {
        var colon = host.LastIndexOf(':');
        return colon > host.LastIndexOf(']') && colon >= 0 ? (host[..colon], host[(colon + 1)..]) : (host, "*");
    }

    private static bool Covers(string wide, string host) =>
        wide == "*" || string.Equals(wide, host, StringComparison.OrdinalIgnoreCase)
        || wide.StartsWith("*.", StringComparison.Ordinal) && host.EndsWith(wide[1..], StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether <paramref name="pattern"/> matches a request <paramref name="parts"/> stands for, segment by segment as routing
    /// does: a value as the app's segment and its constraints judge it, a parameter Levee names no value for wherever the two
    /// may take one value (a literal it allows, a parameter whose constraints share one).
    /// </summary>
    private static bool Matches(RoutePattern pattern, IReadOnlyList<Part> parts, ParameterPolicyFactory? policies)
    {
        var segments = pattern.PathSegments;
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            if (segment.Parts is [RoutePatternParameterPart { IsCatchAll: true } rest])
            {
                var after = parts.Skip(i).ToList();
                return after.All(p => p.Value is not null) ? Allows(rest, string.Join('/', after.Select(p => p.Value)), policies) : true;
            }
            if (i >= parts.Count)
            {
                if (segment.Parts is [RoutePatternParameterPart optional] && (optional.IsOptional || pattern.Defaults.ContainsKey(optional.Name)))
                {
                    continue;
                }
                return false;
            }
            var part = parts[i];
            if (part.Parameter is { IsCatchAll: true })
            {
                return true;
            }
            var matched = (segment.Parts, part) switch
            {
                (_, { Value: { } value }) => Segment(segment, value, policies),
                ([RoutePatternLiteralPart literal], { Parameter: { } theirs }) => Allows(theirs, literal.Content, policies),
                ([RoutePatternParameterPart ours], { Parameter: { } theirs }) => Samples.Any(v => Allows(ours, v, policies) && Allows(theirs, v, policies)),
                // A segment of several parts beside a parameter of Levee's: it may take one of its values.
                (_, { Parameter: not null }) => true,
                _ => false,
            };
            if (!matched)
            {
                return false;
            }
        }
        return parts.Count <= segments.Count;
    }

    /// <summary>Values the constraints routing ships take, one or more each: two parameters that both take one of them may take one value.</summary>
    private static readonly string[] Samples =
        ["0", "1", "-1", "2147483648", "1.5", "a", "abc", "true", "2026-01-01", "00000000-0000-0000-0000-000000000001", "a-b", "a.b", "0x1"];

    /// <summary>Whether one segment of the app's route (a literal, a parameter, several parts) matches <paramref name="value"/>.</summary>
    private static bool Segment(RoutePatternPathSegment segment, string value, ParameterPolicyFactory? policies)
    {
        if (segment.Parts is [RoutePatternLiteralPart literal])
        {
            return string.Equals(value, literal.Content, StringComparison.OrdinalIgnoreCase);
        }
        if (segment.Parts is [RoutePatternParameterPart parameter])
        {
            return value.Length > 0 && Allows(parameter, value, policies);
        }
        var alone = RoutePatternFactory.Pattern(segment);
        var values = new RouteValueDictionary();
        return new TemplateMatcher(new RouteTemplate(alone), new RouteValueDictionary()).TryMatch("/" + value, values)
            && segment.Parts.OfType<RoutePatternParameterPart>().All(p => !values.TryGetValue(p.Name, out var v) || v is not string text || Allows(p, text, policies));
    }

    /// <summary>Whether <paramref name="parameter"/>'s constraints take <paramref name="value"/>; one that reads the request is taken as taking it.</summary>
    private static bool Allows(RoutePatternParameterPart parameter, string value, ParameterPolicyFactory? policies)
    {
        var values = new RouteValueDictionary { [parameter.Name] = value };
        foreach (var reference in parameter.ParameterPolicies)
        {
            try
            {
                if (policies?.Create(parameter, reference) is IRouteConstraint constraint && !constraint.Match(null, null, parameter.Name, values, RouteDirection.IncomingRequest))
                {
                    return false;
                }
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or NullReferenceException)
            {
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
