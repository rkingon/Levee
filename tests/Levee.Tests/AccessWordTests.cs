using Microsoft.Extensions.DependencyInjection;

// The probes' word, in the line the catalog carries to consent and OpenAPI.
[assembly: Levee.AccessWord("member", "Act as a member of your tenant.")]

namespace Levee.Tests;

/// <summary>An access word's line, carried by the generated catalog and judged again wherever a catalog is made (LEVEE154).</summary>
public sealed class AccessWordTests
{
    private static OperationDescriptor Echoing(string access) => OperationDescriptor.Create<Echo, EchoView>("probe.rule", "", access, Effects.Read, Idempotency.Safe, platform: true);

    private static KeyValuePair<string, string> Line(string word, string line) => new(word, line);

    [Fact]
    public void The_generated_catalog_carries_each_words_line() =>
        Assert.Equal("Act as a member of your tenant.", Levee.Generated.LeveeComposition.Catalog.AccessWords["member"]);

    [Fact]
    public void A_catalog_made_without_lines_is_as_it_was() =>
        Assert.Empty(new OperationCatalog([Echoing("member")], ["access.tenant"]).AccessWords);

    [Fact]
    public void A_word_described_twice_is_refused_where_the_catalog_is_made()
    {
        var refused = Assert.Throws<InvalidOperationException>(() =>
            new OperationCatalog([Echoing("member")], words: [Line("member", "Read your notes."), Line("member", "Read and write your notes.")]));

        Assert.Equal("The access word 'member' is described 2 times, and a person consenting reads one line for it. "
            + "Fix: keep one [assembly: AccessWord(\"member\", \"<YourLine>\")], in the Contracts project whose operations declare it (LEVEE154).", refused.Message);
    }

    [Fact]
    public void A_line_for_a_word_no_operation_declares_is_refused_where_the_catalog_is_made()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => new OperationCatalog([Echoing("member")], words: [Line("notes.read", "Read your notes.")]));

        Assert.StartsWith("The access word 'notes.read' is described, and no operation of the catalog declares it", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(" ", "its line says nothing")]
    [InlineData("Read your notes.\u2028And write them.", "its line breaks across lines")]
    public void A_line_that_isnt_one_is_refused_where_the_catalog_is_made(string line, string why)
    {
        var refused = Assert.Throws<InvalidOperationException>(() => new OperationCatalog([Echoing("member")], words: [Line("member", line)]));

        Assert.StartsWith($"The access word 'member' is described by an [assembly: AccessWord] that can't be shown to a person consenting: {why}.", refused.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_parts_line_describes_another_parts_operation_and_one_described_in_two_parts_fails_as_the_catalog_resolves()
    {
        var app = new OperationCatalog([Echoing("member")], words: [Line("member", "Read your notes.")]);
        var described = new ServiceCollection().AddLevee(app)
            .AddLeveePart([OperationDescriptor.Create<Hello, Caller>("probe.part", "", "member", Effects.Read, Idempotency.Safe, platform: true)])
            .BuildServiceProvider();
        var twice = new ServiceCollection().AddLevee(app)
            .AddLeveePart([OperationDescriptor.Create<Hello, Caller>("probe.part", "", "member", Effects.Read, Idempotency.Safe, platform: true)],
                [Line("member", "Read and write your notes.")])
            .BuildServiceProvider();

        Assert.Equal("Read your notes.", described.GetRequiredService<OperationCatalog>().AccessWords["member"]);
        Assert.StartsWith("The access word 'member' is described 2 times", Assert.Throws<InvalidOperationException>(() => twice.GetRequiredService<OperationCatalog>()).Message,
            StringComparison.Ordinal);
    }
}
