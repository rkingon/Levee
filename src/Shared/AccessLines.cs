namespace Levee;

/// <summary>
/// An access word's line, as <c>[assembly: AccessWord]</c> declares it: judged alike by the generator, the catalog and the
/// CLI reading a published <c>catalog.json</c>, so no path admits a line another refuses.
/// </summary>
internal static class AccessLines
{
    private static readonly char[] Breaks = ['\r', '\n', '\v', '\f', (char)0x85, (char)0x2028, (char)0x2029];

    /// <summary>Why <paramref name="word"/>'s <paramref name="line"/> can't be shown as one line, or null when it can.</summary>
    public static string? Unfit(string? word, string? line) =>
        string.IsNullOrWhiteSpace(word) ? "it names no word"
        : string.IsNullOrWhiteSpace(line) ? "its line says nothing"
        : line!.IndexOfAny(Breaks) >= 0 ? "its line breaks across lines"
        : null;
}
