using Microsoft.Extensions.Configuration;

namespace Levee.Tests;

public sealed class PortSelectionTests
{
    private static IConfiguration With(string? mail) =>
        new ConfigurationBuilder().AddInMemoryCollection(mail is null ? [] : [new("App:Mail", mail)]).Build();

    [Theory]
    [InlineData(null, "none")]
    [InlineData("", "none")]
    [InlineData("ses", "ses")]
    public void An_unset_setting_takes_the_ports_default(string? configured, string chosen)
    {
        Assert.Equal(chosen, new PortChoice(With(configured), "App:Mail", "IMail", ["none", "ses"], "none").Select());
        Assert.True(PortSelection.Wants(With(configured), "App:Mail", chosen, "none"));
        Assert.False(PortSelection.Wants(With(configured), "App:Mail", chosen == "ses" ? "none" : "ses", "none"));
    }

    [Fact]
    public void Without_a_default_an_unset_setting_is_refused()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => new PortChoice(With(null), "App:Mail", "IMail", ["none", "ses"], null).Select());

        Assert.Contains("App:Mail chooses the adapter for IMail", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("Host", true)]
    [InlineData("Tool", false)]
    public void A_Hosts_start_checks_every_ports_setting_and_a_Tools_none(string? role, bool refused)
    {
        var entry = System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(new($"Entry.{role ?? "None"}"), System.Reflection.Emit.AssemblyBuilderAccess.Run,
            role is null ? [] : [new(typeof(LeveeRoleAttribute).GetConstructor([typeof(string)])!, [role])]);
        var choices = new[] { new PortChoice(With(null), "App:Mail", "IMail", ["none", "ses"], null), new PortChoice(With("ses"), "App:Mail", "IMail", ["none", "ses"], null) };

        var problems = PortChoice.Problems(choices, entry);

        Assert.Equal(refused ? ["App:Mail chooses the adapter for IMail: one of none, ses, not nothing."] : [], problems);
    }
}
