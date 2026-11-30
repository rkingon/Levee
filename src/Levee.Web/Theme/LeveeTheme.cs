using System.Text;
using System.Text.RegularExpressions;

namespace Levee.Web;

/// <summary>A color role: its value, and its value in dark mode when it changes there.</summary>
public sealed record ThemeColor(string Light, string? Dark = null)
{
    public static implicit operator ThemeColor(string light) => new(light);
}

/// <summary>
/// A brand, as the roles every page's markup is styled by: set here, emitted by the server as CSS variables
/// (<c>&lt;ThemeVariables&gt;</c>, <c>--theme-color-primary</c>), which Levee's theme.css maps onto Tailwind's
/// (<c>bg-primary</c>). One stylesheet serves every brand; a brand is this object. Every role is required, so a brand that
/// leaves one out doesn't compile. A role of the app's own goes in <see cref="Colors"/>, mapped in its main.css's
/// <c>@theme</c> as theme.css maps these. A record, so a web's brand that differs in a role derives it:
/// <c>Brand.Theme with { Primary = "#0f766e" }</c>.
/// </summary>
[Brief("A brand's look (colors, fonts, corners), for one web or several",
    Shape = "A LeveeTheme, every role required, rendered by <ThemeVariables Theme=\"...\" /> in the layout's head before <ViteAssets />. Markup says what a thing is by role (bg-primary, text-muted-foreground, rounded-card), never a palette color or a raw value; one stylesheet serves every brand, so another brand is another LeveeTheme. A role of the app's own goes in Colors, mapped in its main.css.",
    Index = "a `LeveeTheme`, rendered by `<ThemeVariables>`",
    Doc = "docs/web.md#Styles and the theme")]
public sealed partial record LeveeTheme
{
    public required ThemeColor Background { get; init; }
    public required ThemeColor Foreground { get; init; }
    public required ThemeColor Muted { get; init; }
    public required ThemeColor MutedForeground { get; init; }
    public required ThemeColor Card { get; init; }
    public required ThemeColor CardForeground { get; init; }
    public required ThemeColor Primary { get; init; }
    public required ThemeColor PrimaryForeground { get; init; }
    public required ThemeColor Secondary { get; init; }
    public required ThemeColor SecondaryForeground { get; init; }
    public required ThemeColor Accent { get; init; }
    public required ThemeColor AccentForeground { get; init; }
    public required ThemeColor Destructive { get; init; }
    public required ThemeColor DestructiveForeground { get; init; }
    public required ThemeColor Border { get; init; }
    public required ThemeColor Input { get; init; }
    public required ThemeColor Ring { get; init; }

    /// <summary>A control's corners: a button, an input.</summary>
    public required string RadiusControl { get; init; }

    /// <summary>A card's corners, a dialog's.</summary>
    public required string RadiusCard { get; init; }

    public required string FontSans { get; init; }

    /// <summary>Headings' font; the sans font's when it's the same.</summary>
    public string? FontHeading { get; init; }

    public string ShadowCard { get; init; } = "none";

    /// <summary>The app's own color roles, by name (<c>chart-1</c>): <c>--theme-color-chart-1</c>.</summary>
    public IReadOnlyDictionary<string, ThemeColor> Colors { get; init; } = new Dictionary<string, ThemeColor>(StringComparer.Ordinal);

    /// <summary>The theme as CSS: its roles on <c>:root</c>, and what changes in dark mode.</summary>
    public string Css => Render();

    private string Render()
    {
        var light = new List<(string Name, string Value)>();
        var dark = new List<(string Name, string Value)>();
        void Color(string role, ThemeColor color)
        {
            light.Add(($"--theme-color-{role}", Checked(role, color.Light)));
            if (color.Dark is { } d)
            {
                dark.Add(($"--theme-color-{role}", Checked(role, d)));
            }
        }
        Color("background", Background);
        Color("foreground", Foreground);
        Color("muted", Muted);
        Color("muted-foreground", MutedForeground);
        Color("card", Card);
        Color("card-foreground", CardForeground);
        Color("primary", Primary);
        Color("primary-foreground", PrimaryForeground);
        Color("secondary", Secondary);
        Color("secondary-foreground", SecondaryForeground);
        Color("accent", Accent);
        Color("accent-foreground", AccentForeground);
        Color("destructive", Destructive);
        Color("destructive-foreground", DestructiveForeground);
        Color("border", Border);
        Color("input", Input);
        Color("ring", Ring);
        foreach (var (role, color) in Colors.OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            Color(RoleName().IsMatch(role) ? role : throw new ArgumentException($"'{role}' isn't a role's name: lowercase words joined by '-', like chart-1.", nameof(Colors)), color);
        }
        light.Add(("--theme-radius-control", Checked("radius-control", RadiusControl)));
        light.Add(("--theme-radius-card", Checked("radius-card", RadiusCard)));
        light.Add(("--theme-font-sans", Checked("font-sans", FontSans)));
        light.Add(("--theme-font-heading", Checked("font-heading", FontHeading ?? FontSans)));
        light.Add(("--theme-shadow-card", Checked("shadow-card", ShadowCard)));
        var css = new StringBuilder(":root{");
        foreach (var (name, value) in light)
        {
            css.Append(name).Append(':').Append(value).Append(';');
        }
        css.Append('}');
        if (dark.Count > 0)
        {
            css.Append("@media (prefers-color-scheme: dark){:root{");
            foreach (var (name, value) in dark)
            {
                css.Append(name).Append(':').Append(value).Append(';');
            }
            css.Append("}}");
        }
        return css.ToString();
    }

    /// <summary>A value is written into a <c>&lt;style&gt;</c> as it is, so nothing in it may end a declaration or the element.</summary>
    private static string Checked(string role, string value) =>
        value.Length > 0 && value.IndexOfAny(['<', '>', '{', '}', ';', '\\']) < 0
            ? value
            : throw new ArgumentException($"The theme's {role} is '{value}', which isn't a CSS value it can emit: no <, >, braces, ';' or '\\'.", nameof(value));

    [GeneratedRegex("^[a-z][a-z0-9]*(-[a-z0-9]+)*$")]
    private static partial Regex RoleName();
}
