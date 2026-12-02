using Levee.Generated;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Sample.Application;

namespace Levee.IntegrationTests;

/// <summary>
/// A set's adapters (<c>[Port(Many = true, OfferedBy = ...)]</c>) as a deployment offers them: one it doesn't offer is neither
/// registered nor asked for its settings, and one it does is held to them as the Host starts.
/// </summary>
public sealed class OfferedSetTests
{
    private static (ServiceProvider Provider, IReadOnlyList<string> Problems) Composed(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Sample:BannedWords"] = "none" }
                .Concat(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value))))
            .Build();
        var provider = new ServiceCollection().AddLogging().AddLeveeOperations(configuration).BuildServiceProvider();
        return (provider, Configured.Problems(provider, entry: null));
    }

    [Fact]
    public void A_deployment_that_doesnt_offer_an_adapter_isnt_asked_for_its_settings()
    {
        var (provider, problems) = Composed(("Sample:Channels", "inbox"));
        using var _ = provider;

        Assert.DoesNotContain(problems, p => p.Contains("Pager", StringComparison.Ordinal));
        Assert.Equal(["inbox"], provider.GetRequiredService<IAdapters<INoteChannel>>().Names);
        Assert.Single(provider.GetServices<INoteChannel>());
    }

    [Fact]
    public void An_adapter_offered_is_held_to_its_settings_at_start()
    {
        var (provider, problems) = Composed(("Sample:Channels", "inbox, pager"));
        using var _ = provider;

        Assert.Contains(problems, p => p.Contains("Pager:Key (Pager__Key), PagerSettings.Key: unset", StringComparison.Ordinal));
    }

    [Fact]
    public void An_adapter_offered_and_set_is_registered()
    {
        var (provider, problems) = Composed(("Sample:Channels:0", "pager"), ("Pager:Url", "https://pager.example/"), ("Pager:Key", "k"));
        using var _ = provider;

        Assert.Empty(problems);
        Assert.Equal(["pager"], provider.GetRequiredService<IAdapters<INoteChannel>>().Names);
        Assert.NotNull(provider.GetRequiredService<IAdapters<INoteChannel>>().Get("pager"));
    }

    [Fact]
    public void Unset_it_offers_none_and_a_name_the_set_doesnt_have_is_refused()
    {
        var (unset, none) = Composed();
        using var _ = unset;
        var (typo, problems) = Composed(("Sample:Channels", "inbox, pagr"));
        using var __ = typo;

        Assert.Empty(none);
        Assert.Empty(unset.GetRequiredService<IAdapters<INoteChannel>>().Names);
        Assert.Contains(problems, p => p.StartsWith("Sample:Channels offers 'pagr' of Sample.Application.INoteChannel, which has no adapter of that name", StringComparison.Ordinal));
        Assert.Throws<KeyNotFoundException>(() => typo.GetRequiredService<IAdapters<INoteChannel>>().Get("pager"));
    }
}
