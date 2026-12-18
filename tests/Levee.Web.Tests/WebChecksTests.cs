using System.Reflection;
using System.Text.RegularExpressions;

namespace Levee.Web.Tests;

public sealed partial class WebChecksTests
{
    /// <summary>
    /// A type the app names inside a generic's own brackets is written as a name (<c>Pages.ConsentRefused&lt;YourConsentRefusedPage&gt;()</c>),
    /// never a placeholder's brackets doubled, and the message says what goes in place of it first.
    /// </summary>
    [Fact]
    public void A_placeholder_a_check_nests_in_a_generics_brackets_is_named_before_it()
    {
        var messages = typeof(WebChecks).GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(f => f.FieldType.GetProperty("Message") is not null)
            .Select(f => (f.Name, Message: (string)f.FieldType.GetProperty("Message")!.GetValue(f.GetValue(null))!))
            .ToList();
        var nesting = messages.Where(m => Nested().IsMatch(m.Message)).ToList();

        Assert.NotEmpty(nesting);
        Assert.DoesNotContain(messages, m => m.Message.Contains("<<Your", StringComparison.Ordinal));
        Assert.All(nesting, m => Assert.All(Nested().Matches(m.Message), nested =>
        {
            var named = m.Message.IndexOf($"in place of {nested.Groups["placeholder"].Value}", StringComparison.Ordinal);
            Assert.True(named >= 0 && named < nested.Index, $"{m.Name} nests {nested.Groups["placeholder"].Value} without naming it first.");
        }));
    }

    [GeneratedRegex(@"(?<=[\w}])<(?<placeholder>Your[\w{}]*)>")]
    private static partial Regex Nested();
}
