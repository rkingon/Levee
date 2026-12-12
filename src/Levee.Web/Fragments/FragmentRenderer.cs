using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Web;

/// <summary>
/// A fragment rendered where no endpoint renders it, as the request's caller: what a live page's stream pushes. It's the
/// component its URL names, its route's values its [Parameter]s of those names, and the request's <c>HttpContext</c>
/// cascaded to it as an endpoint's rendering cascades it, so the fragment sends through the <c>LeveeClient</c> as it does
/// when htmx fetches it. Its digest is of the data it loaded, as a page's first paint says it (<see cref="FirstPaint"/>).
/// </summary>
internal static class FragmentRenderer
{
    public static async Task<(string Html, string? Digest)> RenderAsync(HttpContext http, FragmentUrl url, CancellationToken ct)
    {
        var fragment = Component(url);
        ct.ThrowIfCancellationRequested();
        // One renderer per render: an HtmlRenderer keeps each root it rendered until it's disposed, which a long stream would pile up.
        await using var renderer = new HtmlRenderer(http.RequestServices, http.RequestServices.GetRequiredService<ILoggerFactory>());
        string? digest = null;
        var load = new FragmentLoad(url.Component, loaded => digest = loaded);
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            void Fragment(RenderTreeBuilder builder)
            {
                builder.OpenComponent<CascadingValue<FragmentLoad>>(0);
                builder.AddComponentParameter(1, nameof(CascadingValue<FragmentLoad>.Value), load);
                builder.AddComponentParameter(2, nameof(CascadingValue<FragmentLoad>.IsFixed), true);
                builder.AddComponentParameter(3, nameof(CascadingValue<FragmentLoad>.ChildContent), fragment);
                builder.CloseComponent();
            }
            var root = await renderer.RenderComponentAsync<CascadingValue<HttpContext>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(CascadingValue<HttpContext>.Value)] = http,
                [nameof(CascadingValue<HttpContext>.IsFixed)] = true,
                [nameof(CascadingValue<HttpContext>.ChildContent)] = (RenderFragment)Fragment,
            }));
            return root.ToHtmlString();
        });
        return (html, digest);
    }

    /// <summary>
    /// The component <paramref name="url"/> names, each value its <c>For</c> was given set on the [Parameter] of its name:
    /// what a stream pushes and what a rendered <see cref="HxRegion"/> paints first.
    /// </summary>
    public static RenderFragment Component(FragmentUrl url)
    {
        var type = url.Component ?? throw new InvalidOperationException($"{url.Path} names no fragment: give the URL the build writes, NoteList.For(tenant).");
        var parameters = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.IsDefined(typeof(ParameterAttribute)) && p.CanWrite)
            .ToList();
        var values = new List<KeyValuePair<string, object?>>();
        foreach (var (name, value) in url.Values)
        {
            var parameter = parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException(WebChecks.FragmentUnbound.Format(type.FullName, url.Path, name, "has no [Parameter] of that name"));
            values.Add(new(parameter.Name, value));
        }
        return builder =>
        {
            builder.OpenComponent(0, type);
            foreach (var (name, value) in values)
            {
                builder.AddComponentParameter(1, name, value);
            }
            builder.CloseComponent();
        };
    }
}
