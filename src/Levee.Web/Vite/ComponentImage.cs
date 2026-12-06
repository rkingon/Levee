using System.ComponentModel;

namespace Levee.Web;

/// <summary>
/// An image beside a component, as the build names it: <c>TicketCard.Images.EmptyState</c>, its key and its intrinsic size.
/// The web's Vite builds it (a few widths in AVIF and WebP, hashed); <see cref="Picture"/> renders it.
/// </summary>
public sealed class ComponentImage
{
    private ComponentImage(string key, int width, int height)
    {
        Key = key;
        Width = width;
        Height = height;
    }

    /// <summary>Its project's assembly name and its path in the project: <c>Acme.Web/Features/Tickets/empty-state.png</c>.</summary>
    public string Key { get; }

    /// <summary>Its intrinsic width, in CSS pixels.</summary>
    public int Width { get; }

    /// <summary>Its intrinsic height, in CSS pixels.</summary>
    public int Height { get; }

    /// <summary>
    /// The image the build lists at <paramref name="key"/>: what the generated member of a component's <c>Images</c> is made
    /// of. Written by hand, it's refused (LEVEE042): use the component's member.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static ComponentImage FromBuild(string key, int width, int height)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        return new ComponentImage(key, width, height);
    }

    public override string ToString() => Key;
}
