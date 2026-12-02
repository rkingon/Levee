namespace Levee;

/// <summary>
/// Which term describes a member, compiled into the generator (reading the source) and the schemas (reading metadata), so
/// <c>catalog.json</c> and every schema take the same term from the same <c>[assembly: Vocabulary]</c>.
/// </summary>
internal static class Vocabularies
{
    /// <summary>
    /// The terms by the wire name each is for, read whatever its case, as the wire reads a member's name. A field that isn't
    /// a const string, says nothing or names no wire name is no term (LEVEE122 refuses either), and of two for one name the first is kept.
    /// </summary>
    /// <param name="fields">Each field of the vocabulary: the wire name it's named for, and its text when it's a const string.</param>
    public static Dictionary<string, string> Terms(IEnumerable<(string? Wire, string? Text)> fields)
    {
        var terms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (wire, text) in fields)
        {
            if (wire is not null && !string.IsNullOrWhiteSpace(text) && !terms.ContainsKey(wire))
            {
                terms[wire] = text!;
            }
        }
        return terms;
    }
}
