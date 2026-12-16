using System.Reflection;
using System.Text.RegularExpressions;

namespace Levee.Web.Tests;

public sealed partial class WebChecksTests
{
    /// <summary>
    /// A placeholder inside a generic's own brackets reads doubled (<c>&lt;&lt;YourPage&gt;&gt;</c>), which is taken for a typo
    /// unless the message has said what goes in place of it first.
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
        Assert.All(nesting, m =>
        {
            var nested = Nested().Match(m.Message);
            var named = m.Message.IndexOf($"in place of {nested.Groups["placeholder"].Value}", StringComparison.Ordinal);
            Assert.True(named >= 0 && named < nested.Index, $"{m.Name} nests {nested.Groups["placeholder"].Value} without naming it first.");
        });
    }

    [GeneratedRegex(@"<(?<placeholder><Your[^<>]*>)>")]
    private static partial Regex Nested();
}
