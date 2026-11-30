using Levee.Web;

namespace Examples.Web;

internal static class Brand
{
    // begin-snippet: web-theme
    // The brand, as the roles every page's markup is styled by (bg-primary, rounded-card); a role left out doesn't compile.
    public static LeveeTheme Theme { get; } = new()
    {
        Background = new ThemeColor("#ffffff", "#0b0b0f"),
        Foreground = new ThemeColor("#111827", "#f3f4f6"),
        Muted = "#f3f4f6",
        MutedForeground = "#6b7280",
        Card = new ThemeColor("#ffffff", "#16161d"),
        CardForeground = new ThemeColor("#111827", "#f3f4f6"),
        Primary = "#4f46e5",
        PrimaryForeground = "#ffffff",
        Secondary = "#e5e7eb",
        SecondaryForeground = "#111827",
        Accent = "#eef2ff",
        AccentForeground = "#3730a3",
        Destructive = "#b91c1c",
        DestructiveForeground = "#ffffff",
        Border = "#e5e7eb",
        Input = "#d1d5db",
        Ring = "#6366f1",
        RadiusControl = "0.5rem",
        RadiusCard = "0.75rem",
        FontSans = "ui-sans-serif, system-ui, sans-serif",
    };
    // end-snippet
}
