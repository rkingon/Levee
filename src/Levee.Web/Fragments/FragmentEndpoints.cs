using System.Reflection;
using Levee.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Constraints;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;

namespace Levee.Web;

/// <summary>
/// Each component marked [Fragment] in the web and the shared Web projects it references, mapped at its route: its route's
/// values bound to the [Parameter]s of their names, a post's form fields to its others, and the component rendered alone,
/// whole before it's sent, as <see cref="LeveeResults.Fragment{TComponent}(object?)"/> renders one.
/// </summary>
internal static class FragmentEndpoints
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    public static void Map(IEndpointRouteBuilder app, Assembly web) => Map(app, () => Fragments(web));

    internal static FragmentSource Map(IEndpointRouteBuilder app, IEnumerable<Type> fragments) => Map(app, () => fragments);

    internal static FragmentSource Map(IEndpointRouteBuilder app, Func<IEnumerable<Type>> fragments)
    {
        var source = new FragmentSource(app.ServiceProvider, fragments);
        app.DataSources.Add(source);
        return source;
    }

    internal static void MapEach(IEndpointRouteBuilder app, IEnumerable<Type> fragments)
    {
        foreach (var type in fragments)
        {
            var fragment = type.GetCustomAttribute<FragmentAttribute>()!;
            Routable(app.ServiceProvider, type, fragment.Route);
            var parameters = type.GetProperties(Declared).Where(p => p.IsDefined(typeof(ParameterAttribute)) && p.CanWrite).ToList();
            var route = FragmentRoute.Parameters(fragment.Route).Select(name =>
                parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) is { } parameter
                    ? new Bound(name, parameter, Binder(parameter.PropertyType)
                        ?? throw new InvalidOperationException(WebChecks.FragmentUnbound.Format(type.FullName, fragment.Route, name, $"is a {Display(parameter.PropertyType)}, which a route can't carry")))
                    : throw new InvalidOperationException(WebChecks.FragmentUnbound.Format(type.FullName, fragment.Route, name, "has no [Parameter] of that name"))).ToList();
            var post = fragment.Method == FragmentMethod.Post;
            var fields = post
                ? Inherited(type).Where(p => route.All(r => r.Parameter.Name != p.Name)).Select(p => new Field(p.Name, p, Fields(p.PropertyType)
                    ?? throw new InvalidOperationException(WebChecks.FragmentFieldUnbound.Format(type.FullName, fragment.Route, p.Name, Display(p.PropertyType)))))
                    .ToList()
                : [];
            var endpoint = app.MapMethods(fragment.Route, [post ? HttpMethods.Post : HttpMethods.Get], (HttpContext http) => RenderAsync(http, type, route, fields));
            // A page answers a post to its own route too (Blazor's form handling), which a fragment's post means instead.
            if (post)
            {
                endpoint.Add(b => ((RouteEndpointBuilder)b).Order = -1);
            }
        }
    }

    /// <summary>
    /// The route parsed and each constraint made as the matcher makes them, which it does only once the endpoints are
    /// published: a hot reload's refusal then would leave the endpoints swapped and the matcher on the last.
    /// </summary>
    private static void Routable(IServiceProvider services, Type type, string route)
    {
        var policies = services.GetRequiredService<ParameterPolicyFactory>();
        try
        {
            var pattern = RoutePatternFactory.Parse(route);
            foreach (var (name, references) in pattern.ParameterPolicies)
            {
                foreach (var reference in references)
                {
                    // A regex is parsed only once the matcher tries it on a sibling's literal segment.
                    if (policies.Create(pattern.GetParameter(name), reference) is RegexRouteConstraint regex)
                    {
                        _ = regex.Constraint;
                    }
                }
            }
        }
        catch (Exception refused) when (refused is RoutePatternException or RouteCreationException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidOperationException(WebChecks.FragmentRouteRefused.Format(type.FullName, route, refused.Message), refused);
        }
    }

    /// <summary>The [Parameter]s a component and its bases declare, each name once, as the most derived declares it.</summary>
    private static IEnumerable<PropertyInfo> Inherited(Type type)
    {
        var named = new HashSet<string>(StringComparer.Ordinal);
        for (var at = type; at is not null; at = at.BaseType)
        {
            foreach (var property in at.GetProperties(Declared).Where(p => p.IsDefined(typeof(ParameterAttribute)) && p.CanWrite && named.Add(p.Name)))
            {
                yield return property;
            }
        }
    }

    private static async Task RenderAsync(HttpContext http, Type type, IReadOnlyList<Bound> route, IReadOnlyList<Field> fields)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var bound in route)
        {
            // Kestrel decodes a path but for an escaped slash, which a value of the fragment's own URL may hold.
            var text = (http.GetRouteValue(bound.Name) as string)?.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase);
            if (text is null || !bound.Bind(text, out var value))
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            values[bound.Parameter.Name] = value;
        }
        if (fields.Count > 0 && http.Request.HasFormContentType)
        {
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            foreach (var bound in fields)
            {
                var field = form.Keys.FirstOrDefault(k => string.Equals(k, bound.Name, StringComparison.OrdinalIgnoreCase));
                if (field is null)
                {
                    continue;
                }
                if (!bound.Bind(form[field], out var value))
                {
                    var expected = Named(bound.Parameter.PropertyType);
                    await LeveeResults.Failure(Error.Validation(LeveeErrors.InvalidInput, $"The form's {field} isn't a {expected}.",
                        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [field] = [$"Not a {expected}."] })).ExecuteAsync(http);
                    return;
                }
                values[bound.Parameter.Name] = value;
            }
        }
        var key = await PostedKey.ReadAsync(http, type, route.ToDictionary(b => b.Name, b => values[b.Parameter.Name], StringComparer.OrdinalIgnoreCase));
        // Whoever is signed in as each write is sent, a guest the component itself started included: the client asks then,
        // and sends no key as no one, whom the platform refuses one.
        using (key is not null ? FormKey.Use(key) : null)
        {
            await new RazorComponentResult(type, values) { PreventStreamingRendering = true }.ExecuteAsync(http);
        }
    }

    /// <summary>The web's own fragments, and those of each shared Web project it references (an assembly with Levee.Web).</summary>
    private static IEnumerable<Type> Fragments(Assembly web)
    {
        var levee = typeof(FragmentEndpoints).Assembly.GetName().Name;
        var shared = web.GetReferencedAssemblies().Select(Load).OfType<Assembly>()
            .Where(a => a.GetReferencedAssemblies().Any(r => r.Name == levee));
        return new[] { web }.Concat(shared).Distinct().SelectMany(a => a.GetTypes())
            .Where(t => t.IsDefined(typeof(FragmentAttribute), inherit: false) && typeof(IComponent).IsAssignableFrom(t) && !t.IsAbstract && !t.ContainsGenericParameters);
    }

    private static Assembly? Load(AssemblyName name)
    {
        try
        {
            return Assembly.Load(name);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private delegate bool BindText(string text, out object? value);

    private sealed record Bound(string Name, PropertyInfo Parameter, BindText Bind);

    private delegate bool BindValues(StringValues values, out object? value);

    private sealed record Field(string Name, PropertyInfo Parameter, BindValues Bind);

    /// <summary>
    /// How a form's field becomes a parameter: one value as a route's would, or each of a repeated field's (T[], IReadOnlyList&lt;T&gt;) in order;
    /// a nullable value type's empty value is null.
    /// </summary>
    private static BindValues? Fields(Type type)
    {
        if (FieldBinder(type) is { } one)
        {
            return (StringValues values, out object? value) => one(values.ToString(), out value);
        }
        var element = Repeated(type);
        if (element is null || FieldBinder(element) is not { } each)
        {
            return null;
        }
        return (StringValues values, out object? value) =>
        {
            var read = Array.CreateInstance(element, values.Count);
            for (var i = 0; i < values.Count; i++)
            {
                if (!each(values[i] ?? "", out var item))
                {
                    value = null;
                    return false;
                }
                read.SetValue(item, i);
            }
            value = read;
            return true;
        };
    }

    /// <summary>
    /// As <see cref="Binder"/>, and a nullable value type as its own: a form sends an empty field for no value, which a route
    /// never carries.
    /// </summary>
    private static BindText? FieldBinder(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is not { } underlying)
        {
            return Binder(type);
        }
        if (Binder(underlying) is not { } bind)
        {
            return null;
        }
        return (string text, out object? value) =>
        {
            if (text.Length == 0)
            {
                value = null;
                return true;
            }
            return bind(text, out value);
        };
    }

    /// <summary>What a repeated field's parameter (T[], IReadOnlyList&lt;T&gt;) holds each of; null for one that isn't.</summary>
    private static Type? Repeated(Type type)
    {
        Type[] lists = [typeof(IReadOnlyList<>), typeof(IReadOnlyCollection<>), typeof(IEnumerable<>)];
        return type.IsSZArray ? type.GetElementType()
            : type.IsGenericType && lists.Contains(type.GetGenericTypeDefinition()) ? type.GetGenericArguments()[0] : null;
    }

    /// <summary>What a field's value is read as, as a refusal names it: a repeated field's each, a nullable value type's underlying type.</summary>
    private static string Named(Type type)
    {
        var each = Repeated(type) ?? type;
        return (Nullable.GetUnderlyingType(each) ?? each).Name;
    }

    /// <summary>A parameter's type as its refusal names it, in C#'s own words (<c>int?</c>, <c>RenderFragment</c>, <c>IReadOnlyDictionary&lt;string, object&gt;</c>).</summary>
    private static string Display(Type type) => Nullable.GetUnderlyingType(type) is { } underlying ? $"{Display(underlying)}?"
        : type.IsArray ? $"{Display(type.GetElementType()!)}[{new string(',', type.GetArrayRank() - 1)}]"
        : type.IsGenericType && type.Name.IndexOf('`', StringComparison.Ordinal) is > 0 and var tick
            ? $"{type.Name[..tick]}<{string.Join(", ", type.GetGenericArguments().Select(Display))}>"
        : type.Name;

    /// <summary>How text becomes a parameter's type: as itself, or by the type's own parse (<see cref="IParsable{TSelf}"/>), invariant.</summary>
    private static BindText? Binder(Type type)
    {
        if (type == typeof(string))
        {
            return (string text, out object? value) =>
            {
                value = text;
                return true;
            };
        }
        if (!type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IParsable<>) && i.GetGenericArguments()[0] == type))
        {
            return null;
        }
        return typeof(FragmentEndpoints).GetMethod(nameof(Parse), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type).CreateDelegate<BindText>();
    }

    private static bool Parse<T>(string text, out object? value) where T : IParsable<T>
    {
        var parsed = T.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var read);
        value = read;
        return parsed;
    }
}
