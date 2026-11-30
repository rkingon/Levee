using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace Levee.Web;

/// <summary>
/// Each component marked [Fragment] in the web and the shared Web projects it references, mapped at its route: its route's
/// values bound to the [Parameter]s of their names, a post's form fields to its others, and the component rendered alone,
/// whole before it's sent, as <see cref="LeveeResults.Fragment{TComponent}(object?)"/> renders one.
/// </summary>
internal static class FragmentEndpoints
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    public static void Map(IEndpointRouteBuilder app, Assembly web)
    {
        foreach (var type in Fragments(web))
        {
            var fragment = type.GetCustomAttribute<FragmentAttribute>()!;
            var parameters = type.GetProperties(Declared).Where(p => p.IsDefined(typeof(ParameterAttribute)) && p.CanWrite).ToList();
            var route = FragmentRoute.Parameters(fragment.Route).Select(name =>
                parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) is { } parameter
                    ? new Bound(name, parameter, Binder(parameter.PropertyType)
                        ?? throw new InvalidOperationException(WebChecks.FragmentUnbound.Format(type.FullName, fragment.Route, name, $"is a {parameter.PropertyType.Name}, which a route can't carry")))
                    : throw new InvalidOperationException(WebChecks.FragmentUnbound.Format(type.FullName, fragment.Route, name, "has no [Parameter] of that name"))).ToList();
            var post = fragment.Method == FragmentMethod.Post;
            var fields = post
                ? parameters.Where(p => route.All(r => r.Parameter != p)).Select(p => Binder(p.PropertyType) is { } bind ? new Bound(p.Name, p, bind) : null)
                    .OfType<Bound>().ToList()
                : [];
            var endpoint = app.MapMethods(fragment.Route, [post ? HttpMethods.Post : HttpMethods.Get], (HttpContext http) => RenderAsync(http, type, route, fields));
            // A page answers a post to its own route too (Blazor's form handling), which a fragment's post means instead.
            if (post)
            {
                endpoint.Add(b => ((RouteEndpointBuilder)b).Order = -1);
            }
        }
    }

    private static async Task RenderAsync(HttpContext http, Type type, IReadOnlyList<Bound> route, IReadOnlyList<Bound> fields)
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
                if (!bound.Bind(form[field].ToString(), out var value))
                {
                    await LeveeResults.Failure(Error.Validation(LeveeErrors.InvalidInput, $"The form's {field} isn't a {bound.Parameter.PropertyType.Name}.",
                        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [field] = [$"Not a {bound.Parameter.PropertyType.Name}."] })).ExecuteAsync(http);
                    return;
                }
                values[bound.Parameter.Name] = value;
            }
        }
        await new RazorComponentResult(type, values) { PreventStreamingRendering = true }.ExecuteAsync(http);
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
