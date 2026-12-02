using Microsoft.Extensions.Configuration;
using Levee.Generated;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>Bound by this project's own registration: everything it holds may be left unset, as the other tests here leave it.</summary>
[Settings("Probe")]
internal sealed partial record ProbeSettings(Uri? Url, [property: Secret] string? Key, int Retries = 3);

/// <summary>A settings record bound as its registration binds it: converted, checked whole, and never printing a secret.</summary>
public sealed class SettingsTests
{
    public enum Region { Eu, Us }

    public sealed record Vendor(Uri Url, string Key, int? Retries, Region Region);

    public sealed record Limits(int Notes, TimeSpan Window);

    private static readonly SettingsRecord VendorRecord = new(typeof(Vendor), "Vendor",
        [new Setting("Url", typeof(Uri), true, false), new Setting("Key", typeof(string), true, true), new Setting("Retries", typeof(int), false, false),
            new Setting("Region", typeof(Region), false, false, Region.Eu)],
        v => new Vendor((Uri)v[0]!, (string)v[1]!, (int?)v[2], (Region)v[3]!));

    private static readonly SettingsRecord LimitsRecord = new(typeof(Limits), "App:Limits",
        [new Setting("Notes", typeof(int), true, false), new Setting("Window", typeof(TimeSpan), true, false)],
        v => new Limits((int)v[0]!, (TimeSpan)v[1]!));

    private static ServiceProvider Bound(Dictionary<string, string?>? settings)
    {
        var services = new ServiceCollection();
        SettingsBinding.Add(services, settings is null ? null : new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), VendorRecord, LimitsRecord);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Each_setting_is_converted_to_its_parameters_type_and_an_unset_optional_one_takes_its_default()
    {
        using var provider = Bound(new()
        {
            ["Vendor:Url"] = "https://acme.example/",
            ["Vendor:Key"] = "sk_1",
            ["App:Limits:Notes"] = " 40 ",
            ["App:Limits:Window"] = "00:05:00",
        });

        Assert.Equal(new Vendor(new Uri("https://acme.example/"), "sk_1", null, Region.Eu), provider.GetRequiredService<Vendor>());
        Assert.Equal(new Limits(40, TimeSpan.FromMinutes(5)), provider.GetRequiredService<Limits>());
        Assert.Null(BoundSettings.Problem(provider.GetServices<BoundSettings>()));
    }

    [Fact]
    public void Every_problem_of_every_record_is_named_at_once_with_its_key_and_its_environment_variable()
    {
        using var provider = Bound(new()
        {
            ["Vendor:Url"] = "acme.example",
            ["Vendor:Key"] = "   ",
            ["Vendor:Region"] = "mars",
            ["App:Limits:Notes"] = "forty",
        });

        var problem = BoundSettings.Problem(provider.GetServices<BoundSettings>());

        Assert.Equal("""
            The app's settings aren't what their records declare:
              Vendor:Url (Vendor__Url), Vendor.Url: 'acme.example' isn't an absolute URI
              Vendor:Key (Vendor__Key), Vendor.Key: unset
              Vendor:Region (Vendor__Region), Vendor.Region: 'mars' isn't one of Eu, Us
              App:Limits:Notes (App__Limits__Notes), Limits.Notes: 'forty' isn't a whole number
              App:Limits:Window (App__Limits__Window), Limits.Window: unset
            Each is read by its key, or by the environment variable after it (Vendor__Url for Vendor:Url). Fix: set each, in appsettings.json if it isn't a secret; a [Secret] one in the environment or the secret store the configuration reads (Key Vault, Secrets Manager), in Development with dotnet user-secrets set Vendor:Url <YourValue>, never in a committed appsettings file. One the app can do without is nullable in its record, or has a default.
            """.ReplaceLineEndings("\n"), problem);
        // Resolving one, outside a Tool, is refused with the same whole message.
        Assert.Equal(problem, Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<Limits>()).Message);
    }

    [Theory]
    [InlineData("Region", "7")]
    [InlineData("Retries", "1.5")]
    public void A_number_is_never_read_as_what_it_isnt(string key, string value)
    {
        using var provider = Bound(new() { ["Vendor:Url"] = "https://acme.example/", ["Vendor:Key"] = "k", [$"Vendor:{key}"] = value, ["App:Limits:Notes"] = "1", ["App:Limits:Window"] = "1" });

        Assert.Contains($"Vendor.{key}: '{value}' isn't", BoundSettings.Problem(provider.GetServices<BoundSettings>()), StringComparison.Ordinal);
    }

    [Fact]
    public void A_secrets_value_is_never_written_into_the_message()
    {
        var record = new SettingsRecord(typeof(Limits), "Vault", [new Setting("Pin", typeof(int), true, true)], v => new Limits((int)v[0]!, TimeSpan.Zero));
        var services = new ServiceCollection();
        SettingsBinding.Add(services, new ConfigurationBuilder().AddInMemoryCollection([new("Vault:Pin", "hunter2")]).Build(), record);
        using var provider = services.BuildServiceProvider();

        var refused = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<Limits>());

        Assert.Contains("Vault:Pin (Vault__Pin), Limits.Pin: isn't a whole number (it's a secret, so its value isn't shown)", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_configuration_a_record_binds_what_it_can_do_without_and_one_that_needs_a_setting_says_to_pass_it()
    {
        using var provider = Bound(null);

        Assert.Equal("Vendor, Limits read their settings from the configuration, but AddLeveeOperations was passed none. Fix: pass it, "
            + "services.AddLeveeOperations(builder.Configuration), as every root that composes the app does.", BoundSettings.Problem(provider.GetServices<BoundSettings>()));
        var probe = new ServiceCollection().AddLeveeOperations().BuildServiceProvider().GetRequiredService<ProbeSettings>();
        Assert.Equal(new ProbeSettings(null, null, 3), probe);
    }

    [Fact]
    public void A_record_taken_before_the_start_check_still_names_every_setting_the_process_lacks()
    {
        // A hosted service that takes one is made before the start's own check runs: its refusal is the whole one.
        var services = new ServiceCollection();
        SettingsBinding.Add(services, new ConfigurationBuilder().AddInMemoryCollection([new("App:Limits:Notes", "forty")]).Build(), VendorRecord, LimitsRecord);
        PortSelection.Bind<IDisposable>(services, new ConfigurationBuilder().Build(), "App:Store", "IStore",
            new Dictionary<string, AdapterLifetime> { ["memory"] = AdapterLifetime.Singleton }, null);
        using var provider = services.BuildServiceProvider();

        var refused = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<Limits>());

        Assert.Contains("App:Store chooses the adapter for IStore", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Vendor:Key (Vendor__Key), Vendor.Key: unset", refused.Message, StringComparison.Ordinal);
        Assert.Contains("App:Limits:Notes (App__Limits__Notes), Limits.Notes: 'forty' isn't a whole number", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_record_registered_by_hand_first_is_refused_rather_than_taken_unchecked()
    {
        var services = new ServiceCollection().AddSingleton(new Limits(1, TimeSpan.Zero));

        var refused = Assert.Throws<InvalidOperationException>(() => SettingsBinding.Add(services, null, LimitsRecord));

        Assert.StartsWith("Limits is a settings record, bound from App:Limits by its project's generated registration, but it's registered by hand too", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_record_registered_by_hand_after_its_binding_is_refused_before_the_first_operation(bool composedTwice)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddLevee(new OperationCatalog([]));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("App:Limits:Notes", "2"), new("App:Limits:Window", "1")]).Build();
        SettingsBinding.Add(services, configuration, LimitsRecord);
        services.AddSingleton(new Limits(99, TimeSpan.Zero));
        if (composedTwice)
        {
            SettingsBinding.Add(services, configuration, LimitsRecord);
        }
        using var provider = services.BuildServiceProvider();

        var refused = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<Dispatcher>());

        Assert.StartsWith("Limits is a settings record, bound from App:Limits by its project's generated registration, but it's registered by hand too", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_keyed_registration_of_the_records_type_is_another_service()
    {
        var services = new ServiceCollection().AddKeyedSingleton("old", new Limits(1, TimeSpan.Zero));
        SettingsBinding.Add(services, new ConfigurationBuilder().AddInMemoryCollection([new("App:Limits:Notes", "2"), new("App:Limits:Window", "1")]).Build(), LimitsRecord);
        using var provider = services.BuildServiceProvider();

        Assert.Equal(new Limits(2, TimeSpan.FromDays(1)), provider.GetRequiredService<Limits>());
    }

    [Fact]
    public void An_unchosen_adapters_record_is_registered_and_never_asked_for()
    {
        var services = new ServiceCollection();
        SettingsBinding.Add(services, new ConfigurationBuilder().Build(),
            new SettingsRecord(typeof(Limits), "App:Limits", [new Setting("Notes", typeof(int), true, false)], v => new Limits((int)v[0]!, TimeSpan.Zero), chosen: false));
        using var provider = services.BuildServiceProvider();

        Assert.Null(BoundSettings.Problem(provider.GetServices<BoundSettings>()));
        Assert.Contains("didn't choose here", Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<Limits>()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_is_bound_as_written_and_an_enum_only_by_one_of_its_names()
    {
        var bound = Bound(new() { ["Vendor:Url"] = "https://acme.example/", ["Vendor:Key"] = " pass word ", ["Vendor:Region"] = "us", ["App:Limits:Notes"] = "1", ["App:Limits:Window"] = "1" });
        Assert.Equal((" pass word ", Region.Us), (bound.GetRequiredService<Vendor>().Key, bound.GetRequiredService<Vendor>().Region));

        foreach (var region in new[] { "1", "+1", "Eu, Us" })
        {
            using var refused = Bound(new() { ["Vendor:Url"] = "https://acme.example/", ["Vendor:Key"] = "k", ["Vendor:Region"] = region, ["App:Limits:Notes"] = "1", ["App:Limits:Window"] = "1" });
            Assert.Contains($"Vendor.Region: '{region}' isn't one of Eu, Us", BoundSettings.Problem(refused.GetServices<BoundSettings>()), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_record_composed_twice_is_bound_once()
    {
        var services = new ServiceCollection();
        SettingsBinding.Add(services, null, LimitsRecord);
        SettingsBinding.Add(services, null, LimitsRecord);

        Assert.Single(services, d => d.ServiceType == typeof(Limits));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("Host", true)]
    [InlineData("Tool", false)]
    public void A_Hosts_start_checks_every_record_and_a_Tools_checks_them_as_it_resolves_them(string? role, bool refused)
    {
        var entry = System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(new($"Entry.{role ?? "None"}"), System.Reflection.Emit.AssemblyBuilderAccess.Run,
            role is null ? [] : [new(typeof(LeveeRoleAttribute).GetConstructor([typeof(string)])!, [role])]);
        using var provider = Bound([]);

        Assert.Equal(refused, BoundSettings.Problem(provider.GetServices<BoundSettings>(), entry) is not null);
    }

    [Fact]
    public void The_dispatcher_isnt_made_until_every_setting_holds()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddLevee(new OperationCatalog([]));
        SettingsBinding.Add(services, new ConfigurationBuilder().Build(), LimitsRecord);
        using var provider = services.BuildServiceProvider();

        var refused = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<Dispatcher>());

        Assert.Contains("App:Limits:Notes (App__Limits__Notes), Limits.Notes: unset", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_record_holding_a_secret_prints_it_as_secret()
    {
        var printed = new ProbeSettings(new Uri("https://acme.example/"), "sk_live_1", 2).ToString();

        Assert.Equal("ProbeSettings { Url = https://acme.example/, Key = [secret], Retries = 2 }", printed);
    }
}
