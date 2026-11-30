namespace Levee.Web.Tests;

public sealed class ThemeTests
{
    private static LeveeTheme Theme(string primary = "#4f46e5", IReadOnlyDictionary<string, ThemeColor>? colors = null) => new()
    {
        Background = new ThemeColor("#fff", "#000"),
        Foreground = "#111",
        Muted = "#eee",
        MutedForeground = "#666",
        Card = "#fff",
        CardForeground = "#111",
        Primary = primary,
        PrimaryForeground = "#fff",
        Secondary = "#ddd",
        SecondaryForeground = "#111",
        Accent = "#eef",
        AccentForeground = "#33a",
        Destructive = "#b00",
        DestructiveForeground = "#fff",
        Border = "#ddd",
        Input = "#ccc",
        Ring = "#66f",
        RadiusControl = "0.5rem",
        RadiusCard = "1rem",
        FontSans = "system-ui, sans-serif",
        Colors = colors ?? new Dictionary<string, ThemeColor>(),
    };

    [Fact]
    public void Its_roles_are_the_variables_theme_css_reads_and_dark_mode_changes_only_what_differs()
    {
        var css = Theme(colors: new Dictionary<string, ThemeColor> { ["chart-1"] = new("#f00", "#0f0") }).Css;

        Assert.StartsWith(":root{--theme-color-background:#fff;--theme-color-foreground:#111;", css, StringComparison.Ordinal);
        Assert.Contains("--theme-color-primary:#4f46e5;", css, StringComparison.Ordinal);
        Assert.Contains("--theme-color-chart-1:#f00;", css, StringComparison.Ordinal);
        Assert.Contains("--theme-radius-card:1rem;--theme-font-sans:system-ui, sans-serif;--theme-font-heading:system-ui, sans-serif;--theme-shadow-card:none;", css, StringComparison.Ordinal);
        Assert.EndsWith("@media (prefers-color-scheme: dark){:root{--theme-color-background:#000;--theme-color-chart-1:#0f0;}}", css, StringComparison.Ordinal);

        // Every role theme.css maps is one the theme emits.
        var mapped = System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Repo.Path("src", "Levee.Web", "ui", "theme.css")), @"var\((--theme-[a-z0-9-]+)\)")
            .Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal);
        Assert.All(mapped, variable => Assert.Contains(variable + ":", css, StringComparison.Ordinal));
    }

    [Fact]
    public void A_brand_derived_from_another_with_with_changes_what_it_says_and_keeps_the_rest()
    {
        var store = Theme();
        _ = store.Css;

        var admin = store with { Primary = new ThemeColor("#0f766e", "#14b8a6") };

        Assert.Contains("--theme-color-primary:#0f766e;", admin.Css, StringComparison.Ordinal);
        Assert.Contains("--theme-color-primary:#14b8a6;", admin.Css, StringComparison.Ordinal);
        Assert.Contains("--theme-color-primary:#4f46e5;", store.Css, StringComparison.Ordinal);
        Assert.Equal(store.Css.Replace("--theme-color-primary:#4f46e5;", "--theme-color-primary:#0f766e;", StringComparison.Ordinal),
            admin.Css.Replace("@media (prefers-color-scheme: dark){:root{--theme-color-background:#000;--theme-color-primary:#14b8a6;}}", "@media (prefers-color-scheme: dark){:root{--theme-color-background:#000;}}", StringComparison.Ordinal));
        Assert.NotEqual(store, admin);
        Assert.Equal(admin, admin with { });
    }

    [Theory]
    [InlineData("red;} body{display:none")]
    [InlineData("</style><script>")]
    [InlineData("")]
    public void A_value_that_could_end_its_declaration_or_the_style_element_is_refused(string value)
    {
        Assert.Throws<ArgumentException>(() => Theme(primary: value).Css);
    }

    [Fact]
    public void A_role_of_the_apps_own_is_named_as_a_role()
    {
        Assert.Throws<ArgumentException>(() => Theme(colors: new Dictionary<string, ThemeColor> { ["Chart One"] = "#f00" }).Css);
    }
}
