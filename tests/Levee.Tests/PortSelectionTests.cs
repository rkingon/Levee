using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

public sealed class PortSelectionTests
{
    public interface IMail;

    private sealed class NoMail : IMail;

    private sealed class SesMail : IMail;

    private static IConfigurationRoot With(string? mail) =>
        new ConfigurationBuilder().AddInMemoryCollection(mail is null ? [] : [new("App:Mail", mail)]).Build();

    private static ServiceProvider Bound(IConfiguration configuration, string? fallback = null)
    {
        var services = new ServiceCollection()
            .AddKeyedSingleton<IMail, NoMail>("none")
            .AddKeyedSingleton<IMail, SesMail>("ses");
        PortSelection.Bind<IMail>(services, configuration, "App:Mail", "IMail",
            new Dictionary<string, AdapterLifetime> { ["none"] = AdapterLifetime.Singleton, ["ses"] = AdapterLifetime.Singleton }, fallback);
        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData(null, typeof(NoMail))]
    [InlineData("", typeof(NoMail))]
    [InlineData("ses", typeof(SesMail))]
    public void An_unset_setting_takes_the_ports_default(string? configured, Type chosen)
    {
        using var provider = Bound(With(configured), fallback: "none");

        Assert.IsType(chosen, provider.GetRequiredService<IMail>());
        Assert.Empty(PortChoice.Problems(provider.GetServices<PortChoice>(), entry: null));
        Assert.True(PortSelection.Wants(With(configured), "App:Mail", configured is "ses" ? "ses" : "none", "none"));
        Assert.False(PortSelection.Wants(With(configured), "App:Mail", configured is "ses" ? "none" : "ses", "none"));
    }

    [Fact]
    public void Without_a_default_an_unset_setting_is_refused_as_the_port_resolves_and_not_before()
    {
        using var provider = Bound(With(null));

        var refused = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IMail>());

        Assert.Equal("App:Mail chooses the adapter for IMail: one of none, ses, not nothing.", refused.Message);
    }

    [Fact]
    public void The_setting_is_read_once_as_the_port_is_bound()
    {
        var configuration = With("ses");
        using var provider = Bound(configuration);
        configuration["App:Mail"] = "shouty";

        Assert.IsType<SesMail>(provider.GetRequiredService<IMail>());
        Assert.Empty(PortChoice.Problems(provider.GetServices<PortChoice>(), entry: null));
    }

    [Theory]
    [InlineData(null, null, "ses", false)]
    [InlineData(null, "none", "none", true)]
    [InlineData("ses", "none", "ses", true)]
    [InlineData("ses", null, "none", false)]
    public void An_unset_setting_chooses_no_adapters_settings(string? configured, string? fallback, string adapter, bool chosen)
    {
        Assert.Equal(chosen, PortSelection.Chooses(With(configured), "App:Mail", adapter, fallback));
        // Registration still takes every adapter while it's unset, for the port's own refusal to name them.
        Assert.True(configured is not null || fallback is not null || PortSelection.Wants(With(configured), "App:Mail", adapter));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("Host", true)]
    [InlineData("Tool", false)]
    public void A_Hosts_start_checks_every_ports_setting_and_a_Tools_none(string? role, bool refused)
    {
        var entry = System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(new($"Entry.{role ?? "None"}"), System.Reflection.Emit.AssemblyBuilderAccess.Run,
            role is null ? [] : [new(typeof(LeveeRoleAttribute).GetConstructor([typeof(string)])!, [role])]);
        using var unset = Bound(With(null));
        using var set = Bound(With("ses"));

        var problems = PortChoice.Problems([.. unset.GetServices<PortChoice>(), .. set.GetServices<PortChoice>()], entry);

        Assert.Equal(refused ? ["App:Mail chooses the adapter for IMail: one of none, ses, not nothing."] : [], problems);
    }
}
