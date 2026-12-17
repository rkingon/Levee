using System.Buffers;
using System.Globalization;
using System.Text;

namespace Levee;

/// <summary>
/// A third-party client's id as the identity provider takes one and staff read it back from the audit: at most as long as the
/// provider keeps one, each character one a person reads as written (no control, format, separator, private or unassigned
/// character, no broken surrogate), so the name a staff member reads for a client is the whole of it, in its order.
/// </summary>
internal static class ClientIds
{
    /// <summary>The longest id the provider keeps (its applications' client id column).</summary>
    public const int Longest = 100;

    public static bool Readable(string id)
    {
        if (id.Length is 0 or > Longest)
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
