using System.Globalization;
using Levee.Web.Vite;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Levee.Web;

/// <summary>
/// A component's image, as its <c>&lt;picture&gt;</c>: AVIF and WebP at the widths the build made, the browser choosing by
/// <see cref="Sizes"/>, and an <c>&lt;img&gt;</c> in its own format with its intrinsic <c>width</c> and <c>height</c>, so the
/// page keeps its place as it loads. In Development, Vite serves the file as it is, at the same size.
/// </summary>
public sealed class Picture : IComponent
{
    /// <summary>What <see cref="Picture"/> writes itself, from its image and its parameters.</summary>
    private static readonly HashSet<string> Owned = new(StringComparer.OrdinalIgnoreCase)
    {
        "src", "srcset", "sizes", "width", "height", "alt", "loading", "decoding", "fetchpriority",
    };

    private RenderHandle _handle;

    /// <summary>The image: its component's generated member, <c>TicketCard.Images.EmptyState</c>.</summary>
    [Parameter, EditorRequired] public ComponentImage Image { get; set; } = null!;

    /// <summary>What it shows, said for a reader who can't see it; <c>""</c> for an image that only decorates.</summary>
    [Parameter, EditorRequired] public string Alt { get; set; } = null!;

    /// <summary>How wide it shows, as <c>sizes</c> says it (<c>(min-width: 40rem) 20rem, 100vw</c>): the page's width unless it says otherwise.</summary>
    [Parameter] public string Sizes { get; set; } = "100vw";

    /// <summary>Loaded first, as the page's largest paint (a hero): fetched eagerly, at high priority. Otherwise it loads as it nears the view.</summary>
    [Parameter] public bool Priority { get; set; }

    /// <summary>The <c>&lt;img&gt;</c>'s other attributes (<c>class</c>, <c>id</c>); never those it writes itself.</summary>
    [Parameter(CaptureUnmatchedValues = true)] public IReadOnlyDictionary<string, object>? AdditionalAttributes { get; set; }

    [Inject] private IWebHostEnvironment Environment { get; set; } = null!;

    [Inject] private IServiceProvider Services { get; set; } = null!;

    public void Attach(RenderHandle renderHandle) => _handle = renderHandle;

    public Task SetParametersAsync(ParameterView parameters)
    {
        Sizes = "100vw";
        Priority = false;
        AdditionalAttributes = null;
        parameters.SetParameterProperties(this);
        if (Image is null)
        {
            throw new InvalidOperationException("<Picture> is given no Image. Fix: give it its component's generated member, <Picture Image=\"@<YourComponent>.Images.<YourImage>\" Alt=\"<YourAltText>\" />.");
        }
        if (Alt is null)
        {
            throw new InvalidOperationException($"<Picture> of {Image.Key} is given no Alt. Fix: say what it shows, Alt=\"<YourAltText>\", or Alt=\"\" for an image that only decorates.");
        }
        foreach (var name in AdditionalAttributes?.Keys ?? [])
        {
            if (Owned.Contains(name))
            {
                throw new InvalidOperationException($"<Picture> of {Image.Key} is given {name}, which it writes itself from its image and its parameters (Alt, Sizes, Priority).");
            }
        }
        _handle.Render(Render);
        return Task.CompletedTask;
    }

    private void Render(RenderTreeBuilder html)
    {
        html.OpenElement(0, "picture");
        if (Environment.IsDevelopment())
        {
            Img(html, Hx.Mounted(null, Services, $"{Paths.DevelopmentAssets}/@levee/images/" + string.Join("/", Image.Key.Split('/').Select(Uri.EscapeDataString))));
        }
        else
        {
            var built = Services.GetRequiredService<ViteImages>().Of(Image);
            foreach (var source in built.Sources ?? [])
            {
                html.OpenElement(1, "source");
                html.AddAttribute(2, "type", source.Type);
                html.AddAttribute(3, "srcset", string.Join(", ", source.Srcset.Select(c => string.Create(CultureInfo.InvariantCulture, $"{Url(c.File)} {c.Width}w"))));
                html.AddAttribute(4, "sizes", Sizes);
                html.CloseElement();
            }
            Img(html, Url(built.Src));
        }
        html.CloseElement();
    }

    /// <summary>A built file's URL, each segment escaped: a space in a name would split a srcset candidate from its width.</summary>
    private string Url(string file) => Hx.Mounted(null, Services, $"{Paths.Assets}/" + string.Join("/", file.Split('/').Select(Uri.EscapeDataString)));

    private LeveeWebPaths Paths => Services.GetService<IOptions<LeveeWebOptions>>()?.Value.Paths ?? new LeveeWebPaths();

    private void Img(RenderTreeBuilder html, string src)
    {
        html.OpenElement(10, "img");
        html.AddMultipleAttributes(11, AdditionalAttributes ?? new Dictionary<string, object>());
        html.AddAttribute(12, "src", src);
        html.AddAttribute(13, "width", Image.Width.ToString(CultureInfo.InvariantCulture));
        html.AddAttribute(14, "height", Image.Height.ToString(CultureInfo.InvariantCulture));
        html.AddAttribute(15, "alt", Alt);
        html.AddAttribute(16, "loading", Priority ? "eager" : "lazy");
        html.AddAttribute(17, "decoding", Priority ? "sync" : "async");
        if (Priority)
        {
            html.AddAttribute(18, "fetchpriority", "high");
        }
        html.CloseElement();
    }
}
