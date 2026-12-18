using System.Buffers;
using System.Globalization;
using System.Text;

namespace Levee;

/// <summary>
/// A third-party client's id, as the identity provider takes one and staff read it back from the audit: each character one a
/// person reads as written (no control, format, separator, private or unassigned character, no broken surrogate), so the name
/// a staff member reads for a client is the whole of it, in its order.
/// </summary>
internal static class ClientIds
{
    /// <summary>The longest id the provider takes (its applications' client id column).</summary>
    public const int Issued = 100;

    /// <summary>
    /// The longest id the audit reads back: an app's own delegate names its client without the provider's bound, and the audit
    /// has always shown one this long.
    /// </summary>
    public const int Recorded = 200;

    /// <summary>Whether the audit shows <paramref name="id"/> as its client: readable, and no longer than <see cref="Recorded"/>.</summary>
    public static bool Readable(string id)
    {
        if (id.Length is 0 or > Recorded)
        {
            return false;
        }
        var rest = id.AsSpan();
        while (!rest.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(rest, out var rune, out var used) != OperationStatus.Done
                || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.SpaceSeparator
                    or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse
                    or UnicodeCategory.OtherNotAssigned or UnicodeCategory.Surrogate)
            {
                return false;
            }
            rest = rest[used..];
        }
        return true;
    }
}
