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
/// An endpoint that answers what Levee answers: one routing would choose over an endpoint Levee maps (<see cref="LeveeRoute"/>
/// its metadata), or tie with it (an ambiguous match), for a request Levee's is there to answer, whether it's the app's or
/// another of Levee's (a webhook's route beside the operations'); or one at a path Levee answers before routing (a handler's
/// callback, Vite's prefix), which it never reaches. The app's are read from the endpoints of the builder the Levee call mapped
/// on (a branch's own <c>UseEndpoints</c> is a table of its own), a group's prefix in each; Levee's against each other from the
/// Host's every endpoint, since a group names no builder it's in.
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
    /// answers before routing, and of Levee's endpoints against each other; false where nothing composed registered the checks,
    /// which nothing registers once the app is built, so the caller refuses to map. Only the endpoints the builder it's mapped on
    /// reaches are the app's it's held to: a branch's own <c>UseEndpoints</c> is a routing table of its own, and a group names
    /// no builder it's in.
    /// </summary>
    public static bool CheckOnceStarted(IEndpointRouteBuilder endpoints, string mapping, Func<IServiceProvider, IEnumerable<Answered>> answered)
    {
        if (endpoints.ServiceProvider.GetService<StartedChecks>() is not { } checks)
        {
            return false;
        }
        checks.Add($"{mapping}:{RuntimeHelpers.GetHashCode(endpoints)}", services =>
            Problems(services, Routed(endpoints.DataSources.SelectMany(d => d.Endpoints)), answered(services)));
        checks.Mapped(endpoints);
        // Two of Levee's mappings in two groups (the operations', a webhook's) meet only in the Host's every endpoint, every
        // branch's table among them: two known to be in two tables are never held against each other.
        checks.Add(nameof(RouteClashes), services => services.GetService<EndpointDataSource>() is { } all
            ? Between(services, Routed(all.Endpoints), Tables(checks.MappedOn.OfType<IEndpointRouteBuilder>()))
            : []);
        return true;
    }

    /// <summary>
    /// The routing table each of Levee's routes is in, where it's known: a whole table's builder holds its groups' too; a
    /// group's is the builder its branch's <c>UseRouting</c> made, which the application builder it creates carries. A group
    /// of the app's own, mapped before routing is used, names none.
    /// </summary>
    private static Dictionary<LeveeRoute, object> Tables(IEnumerable<IEndpointRouteBuilder> builders)
    {
        var tables = new Dictionary<LeveeRoute, object>(ReferenceEqualityComparer.Instance);
        foreach (var builder in builders.OrderBy(b => b is RouteGroupBuilder))
        {
            var table = builder is not RouteGroupBuilder ? builder
                : builder.CreateApplicationBuilder().Properties.TryGetValue("__EndpointRouteBuilder", out var routing) ? routing : null;
            foreach (var route in table is null ? [] : Routed(builder.DataSources.SelectMany(d => d.Endpoints)).Select(e => e.Metadata.GetMetadata<LeveeRoute>()).OfType<LeveeRoute>())
            {
                tables.TryAdd(route, table!);
            }
        }
        return tables;
    }

    private static List<RouteEndpoint> Routed(IEnumerable<Endpoint> all) =>
        [.. all.OfType<RouteEndpoint>().Where(e => e.Metadata.GetMetadata<ISuppressMatchingMetadata>()?.SuppressMatching != true)];

    private static IEnumerable<string> Problems(IServiceProvider services, List<RouteEndpoint> endpoints, IEnumerable<Answered> answered)
    {
        var apps = endpoints.Where(e => e.Metadata.GetMetadata<LeveeRoute>() is null).ToList();
        var policies = services.GetService<ParameterPolicyFactory>();
        var dynamic = Dynamic(endpoints);
        foreach (var levee in endpoints.Where(e => e.Metadata.GetMetadata<LeveeRoute>() is not null))
        {
            var route = levee.Metadata.GetMetadata<LeveeRoute>()!;
            var asked = Asked(levee, route, services).ToList();
            foreach (var app in apps)
            {
                if (Taken(app, levee, asked, policies, dynamic) is { } shown)
                {
                    yield return route.Refusal(shown, Named(app));
                }
            }
        }
        foreach (var path in answered)
        {
            // The same setting's endpoint answers its own path (the assets' beneath their prefix); one of Levee's that clashes with
            // it as endpoints do is refused by the check across Levee's, once.
            var routed = endpoints.Where(e => e.Metadata.GetMetadata<LeveeRoute>()?.Moved == path.Route.Moved).ToList();
            foreach (var other in endpoints.Where(e => e.Metadata.GetMetadata<LeveeRoute>()?.Moved != path.Route.Moved))
            {
                var theirs = other.Metadata.GetMetadata<LeveeRoute>();
                var asked = Asked(other, theirs, services).ToList();
                var refusedAsEndpoints = theirs is not null && routed.Any(r =>
                    Taken(r, other, asked, policies, dynamic) is not null || Taken(other, r, [.. Asked(r, r.Metadata.GetMetadata<LeveeRoute>(), services)], policies, dynamic) is not null);
                if (!refusedAsEndpoints && Reaches(other, asked, path, policies))
                {
                    yield return path.Route.Refusal(path.Path, Named(other));
                }
            }
        }
    }

    /// <summary>
    /// Each pair of Levee's endpoints where one takes a request the other is asked: refused once, by the one it's taken from;
    /// never a pair <paramref name="tables"/> puts in two routing tables, nor two endpoints of one route (a document at its path
    /// and beneath it).
    /// </summary>
    private static IEnumerable<string> Between(IServiceProvider services, List<RouteEndpoint> endpoints, Dictionary<LeveeRoute, object> tables)
    {
        var dynamic = Dynamic(endpoints);
        var policies = services.GetService<ParameterPolicyFactory>();
        var levees = endpoints.Where(e => e.Metadata.GetMetadata<LeveeRoute>() is not null)
            .Select(e => (Endpoint: e, Route: e.Metadata.GetMetadata<LeveeRoute>()!)).ToList();
        var asked = levees.Select(l => Asked(l.Endpoint, l.Route, services).ToList()).ToList();
        var met = new HashSet<(int, int)>();
        for (var i = 0; i < levees.Count; i++)
        {
            for (var j = 0; j < levees.Count; j++)
            {
                var (one, other) = (levees[i], levees[j]);
                if (i == j || one.Route == other.Route || met.Contains((j, i))
                    || tables.TryGetValue(one.Route, out var ours) && tables.TryGetValue(other.Route, out var theirs) && ours != theirs)
                {
                    continue;
                }
                if (Taken(other.Endpoint, one.Endpoint, asked[i], policies, dynamic) is { } shown)
                {
                    met.Add((i, j));
                    yield return one.Route.Refusal(shown, Named(other.Endpoint));
                }
            }
        }
    }

    /// <summary>The request of <paramref name="levee"/>'s, as shown, that <paramref name="other"/> takes; null where it takes none.</summary>
    private static string? Taken(RouteEndpoint other, RouteEndpoint levee, List<(IReadOnlyList<Part> Parts, string Shown)> asked, ParameterPolicyFactory? policies, bool dynamic) =>
        asked.FirstOrDefault(a => Takes(other, levee, a.Parts, policies, dynamic)).Shown;

    /// <summary>A table with a dynamic endpoint (a fallback to a page, a dynamic controller route), where routing ranks hosts as it ranks the rest.</summary>
    private static bool Dynamic(List<RouteEndpoint> endpoints) => endpoints.Any(e => e.Metadata.GetMetadata<IDynamicEndpointMetadata>()?.IsDynamic == true);

    /// <summary>
    /// A segment of a request an endpoint is asked: a value; a parameter it names no value for, which may be any it takes that
    /// Levee answers (<paramref name="Answers"/>, by parameter, where it answers fewer than the route takes); or a segment of
    /// several parts (<c>v{version:int}</c>).
    /// </summary>
    private readonly record struct Part(string? Value, RoutePatternParameterPart? Parameter, RoutePatternPathSegment? Several = null,
        IReadOnlyDictionary<string, Func<string, bool>>? Answers = null)
    {
        public bool Answered(string name, string value) => Answers?.GetValueOrDefault(name)?.Invoke(value) != false;
    }

    /// <summary>
    /// The requests <paramref name="endpoint"/> is asked: its route as it's written, or with each set of values it names (an
    /// operation's), shown as the path; a parameter it names no value for may be any it takes, shown as its route; and each
    /// without its trailing optional parameters, which a request may leave out.
    /// </summary>
    private static IEnumerable<(IReadOnlyList<Part> Parts, string Shown)> Asked(RouteEndpoint endpoint, LeveeRoute? route, IServiceProvider services)
    {
        var pattern = endpoint.RoutePattern;
        foreach (var values in route?.Values(services) ?? [new Dictionary<string, string>()])
        {
            var parts = pattern.PathSegments.Select(s => s.Parts switch
            {
                [RoutePatternLiteralPart literal] => new Part(literal.Content, null),
                [RoutePatternParameterPart parameter] => values.TryGetValue(parameter.Name, out var value) ? new Part(value, null)
                    : new Part(null, parameter, Answers: route?.Takes),
                _ => new Part(null, null, s, route?.Takes),
            }).ToList();
            var shown = parts.Any(p => p.Value is null) ? "/" + pattern.RawText?.TrimStart('/') : "/" + string.Join('/', parts.Select(p => p.Value));
            for (var count = parts.Count; ; count--)
            {
                yield return (parts[..count], shown);
                if (count == 0 || parts[count - 1].Parameter is not { } last || !(last.IsOptional || last.IsCatchAll || pattern.Defaults.ContainsKey(last.Name)))
                {
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Whether routing would send a request <paramref name="levee"/> is asked (<paramref name="parts"/>) to <paramref name="other"/>,
    /// or find them both (an ambiguous match): the other's route may match it, they share a method and a host, and the other ranks
    /// no lower, as routing ranks them. Where both are held to hosts, a request's is routed to the endpoints its most specific
    /// host names alone, before anything else ranks them, unless the table holds a <paramref name="dynamic"/> endpoint, where
    /// routing only drops those whose hosts don't match; then order, precedence, and an endpoint held to methods, then to
    /// hosts, over one that isn't.
    /// </summary>
    private static bool Takes(RouteEndpoint other, RouteEndpoint levee, IReadOnlyList<Part> parts, ParameterPolicyFactory? policies, bool dynamic)
    {
        var (otherMethods, leveeMethods) = (other.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods, levee.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods);
        var (otherHosts, leveeHosts) = (other.Metadata.GetMetadata<IHostMetadata>()?.Hosts, levee.Metadata.GetMetadata<IHostMetadata>()?.Hosts);
        if (!Share(otherMethods, leveeMethods) || !Matches(other.RoutePattern, parts, policies))
        {
            return false;
        }
        int[] ranks =
        [
            other.Order.CompareTo(levee.Order),
            other.RoutePattern.InboundPrecedence.CompareTo(levee.RoutePattern.InboundPrecedence),
            Held(leveeMethods).CompareTo(Held(otherMethods)),
            Held(leveeHosts).CompareTo(Held(otherHosts)),
        ];
        var ranked = ranks.FirstOrDefault(r => r != 0) <= 0;
        if (otherHosts is not { Count: > 0 } || leveeHosts is not { Count: > 0 })
        {
            return ranked;
        }
        return Requested(otherHosts, leveeHosts).Any(host => Narrowest(otherHosts, host).CompareTo(Narrowest(leveeHosts, host)) switch
        {
            > 0 => true,
            0 => ranked,
            _ => dynamic && ranked,
        });
    }

    private static int Held(IReadOnlyList<string>? to) => to is { Count: > 0 } ? 1 : 0;

    /// <summary>A request's host each pair of the two lists' hosts both answer, as narrow as the narrower of each part: <c>*:8081</c> and <c>a.test</c> meet at <c>a.test:8081</c>.</summary>
    private static IEnumerable<(string Host, string Port)> Requested(IReadOnlyList<string> a, IReadOnlyList<string> b) =>
        from x in a.Select(Split)
        from y in b.Select(Split)
        where (x.Port == "*" || y.Port == "*" || x.Port == y.Port) && (Covers(x.Host, y.Host) || Covers(y.Host, x.Host))
        select (Covers(x.Host, y.Host) ? y.Host : x.Host, x.Port == "*" ? y.Port : x.Port);

    /// <summary>
    /// How narrowly <paramref name="hosts"/> answer <paramref name="request"/>, by the most specific of them that does, as routing
    /// picks among hosts: a host named over a wildcard beneath one, over any, a port over any.
    /// </summary>
    private static int Narrowest(IReadOnlyList<string> hosts, (string Host, string Port) request) =>
        hosts.Select(Split).Where(h => (h.Port == "*" || h.Port == request.Port) && Covers(h.Host, request.Host))
            .Select(h => (h.Host == "*" ? 0 : h.Host.StartsWith("*.", StringComparison.Ordinal) ? 2 : 4) + (h.Port == "*" ? 0 : 1))
            .DefaultIfEmpty(-1).Max();

    /// <summary>Whether two lists of methods leave a request both take: none is any.</summary>
    private static bool Share(IReadOnlyList<string>? a, IReadOnlyList<string>? b) =>
        a is not { Count: > 0 } || b is not { Count: > 0 } || a.Intersect(b, StringComparer.OrdinalIgnoreCase).Any();

    private static (string Host, string Port) Split(string host)
    {
        var colon = host.LastIndexOf(':');
        if (colon <= host.LastIndexOf(']') || colon < 0)
        {
            return (host, "*");
        }
        // Routing reads a port as a number: 0443 is 443.
        var port = host[(colon + 1)..];
        return (host[..colon], int.TryParse(port, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
            ? number.ToString(System.Globalization.CultureInfo.InvariantCulture) : port);
    }

    private static bool Covers(string wide, string host) =>
        wide == "*" || string.Equals(wide, host, StringComparison.OrdinalIgnoreCase)
        || wide.StartsWith("*.", StringComparison.Ordinal) && host.EndsWith(wide[1..], StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether <paramref name="pattern"/> matches a request <paramref name="parts"/> stands for, segment by segment as routing
    /// does: a value as the pattern's segment and its constraints judge it, a parameter or a segment of several parts named no
    /// value wherever the two may take one value (a literal it takes, one of <see cref="Samples"/> both take, the same segment).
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
                _ when (part.Several ?? (part.Parameter is { } alone ? RoutePatternFactory.Segment(alone) : null)) is { } theirs && Same(segment, theirs)
                    && !(part.Parameter is { } named && part.Answers?.ContainsKey(named.Name) == true) => true,
                ([RoutePatternLiteralPart literal], _) => Takes(part, literal.Content, policies),
                // Any value Levee's takes: some value the segment takes is one of them. A segment of several parts beside a
                // parameter of Levee's may take one of its values, which no sample may show (9{tail:int} beside {tenant:int}).
                _ when part.Parameter is { } any && part.Answers?.ContainsKey(any.Name) != true
                    && (any.ParameterPolicies.Count == 0 || segment.Parts.Count > 1) => true,
                _ => Samples.Any(v => Takes(part, v, policies) && Segment(segment, v, policies)),
            };
            if (!matched)
            {
                return false;
            }
        }
        return parts.Count <= segments.Count;
    }

    /// <summary>Whether a part of a request named no value may be <paramref name="value"/>: a parameter's constraints and what Levee answers, a segment's parts.</summary>
    private static bool Takes(Part part, string value, ParameterPolicyFactory? policies) => part switch
    {
        { Parameter: { } parameter } => value.Length > 0 && Allows(parameter, value, policies) && part.Answered(parameter.Name, value),
        { Several: { } several } => Segment(several, value, policies, part),
        _ => false,
    };

    /// <summary>Two segments written alike, constraints and all, take the same values, whichever no sample shows.</summary>
    private static bool Same(RoutePatternPathSegment a, RoutePatternPathSegment b) =>
        a.Parts.Count == b.Parts.Count && a.Parts.Zip(b.Parts).All(p => p switch
        {
            (RoutePatternLiteralPart x, RoutePatternLiteralPart y) => string.Equals(x.Content, y.Content, StringComparison.OrdinalIgnoreCase),
            (RoutePatternSeparatorPart x, RoutePatternSeparatorPart y) => x.Content == y.Content,
            (RoutePatternParameterPart x, RoutePatternParameterPart y) => x.IsOptional == y.IsOptional && x.IsCatchAll == y.IsCatchAll
                && x.ParameterPolicies.Select(r => r.Content).SequenceEqual(y.ParameterPolicies.Select(r => r.Content)),
            _ => false,
        });

    /// <summary>
    /// Values a request may carry that the constraints routing ships take, several each and some at once (32 zeroes, an int and a
    /// Guid; a large int, past most <c>min</c>s): two parts that both take one of them may take one value. One no sample shows
    /// taking a value both take is missed; a constraint that reads the request takes every one.
    /// </summary>
    private static readonly string[] Samples =
    [
        "0", "1", "-1", "51", "1000000", "2147483648", "1.5", "a", "abc", "v1", "true", "2026-01-01", "a-b", "a.b", "0x1",
        "00000000-0000-0000-0000-000000000001", "00000000000000000000000000000000",
    ];

    /// <summary>Whether one segment of a route (a literal, a parameter, several parts) matches <paramref name="value"/>.</summary>
    private static bool Segment(RoutePatternPathSegment segment, string value, ParameterPolicyFactory? policies, Part answering = default)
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
            && segment.Parts.OfType<RoutePatternParameterPart>().All(p => !values.TryGetValue(p.Name, out var v) || v is not string text
                || Allows(p, text, policies) && answering.Answered(p.Name, text));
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
    /// Whether <paramref name="endpoint"/> is asked a request at <paramref name="answered"/>'s path, which never reaches it: one
    /// it's asked (<paramref name="asked"/>) is that path (one trailing slash the same), or for a subtree, its route's leading
    /// literal segments are the path or beneath it. The app's is asked that path only where its route is that literal path: a
    /// route of parameters (a fallback, a page's slug) isn't there for it; Levee's is wherever a value it answers is.
    /// </summary>
    private static bool Reaches(RouteEndpoint endpoint, IEnumerable<(IReadOnlyList<Part> Parts, string Shown)> asked, Answered answered, ParameterPolicyFactory? policies)
    {
        var at = answered.Path.Length > 1 ? answered.Path.TrimEnd('/') : answered.Path;
        if (answered.Subtree)
        {
            var literal = endpoint.RoutePattern.PathSegments.TakeWhile(s => s.Parts is [RoutePatternLiteralPart]).Select(s => ((RoutePatternLiteralPart)s.Parts[0]).Content);
            return AppPaths.Within("/" + string.Join('/', literal), at);
        }
        var segments = at.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (endpoint.Metadata.GetMetadata<LeveeRoute>() is null && !endpoint.RoutePattern.PathSegments.All(s => s.Parts is [RoutePatternLiteralPart]))
        {
            return false;
        }
        return asked.Any(a => a.Parts.Count == segments.Length
            && a.Parts.Zip(segments).All(p => p.First.Value is { } value ? string.Equals(value, p.Second, StringComparison.OrdinalIgnoreCase) : Takes(p.First, p.Second, policies)));
    }

    private static string Named(RouteEndpoint endpoint) => endpoint.Metadata.GetMetadata<LeveeRoute>() is { } route
        ? $"Levee's endpoint '{endpoint.DisplayName ?? endpoint.RoutePattern.RawText}' ({route.Moved})"
        : $"the app's own endpoint '{endpoint.DisplayName ?? endpoint.RoutePattern.RawText}'";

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
