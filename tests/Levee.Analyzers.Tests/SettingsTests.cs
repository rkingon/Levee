using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A settings record is its schema: held to the one shape its registration binds (LEVEE120), bound by the project's
/// generated registration, printed without its secrets, and its secrets kept out of every committed appsettings file (LEVEE037).
/// </summary>
public sealed class SettingsTests
{
    private static Task<Probe.Output> Compile(string role, string code, string assembly = "App", params MetadataReference[] more) =>
        Probe.CompileAsync(role, Usings + code, assembly + "." + role, [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, .. more]);

    private static Task<Probe.Output> Compile(Probe.Settings settings, string code, string assembly = "App", params MetadataReference[] more) =>
        Probe.CompileAsync(settings, Usings + code, assembly + "." + settings.Role, [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, .. more]);

    private const string Usings = "using System;\nusing Levee;\n";

    private static string Message(Diagnostic d) => d.GetMessage(CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("[Settings(\"Acme\")] public sealed record AcmeSettings(Uri Url, int? Region, string Name = \"acme\", bool Live = false);")]
    [InlineData("[Settings(\"Acme\")] internal sealed partial record AcmeSettings(Uri Url, [property: Secret] string Key);")]
    [InlineData("public enum Mode { Off, On }\n[Settings(\"Acme:Calls\")] internal sealed record AcmeSettings(Mode Mode, TimeSpan Wait, Guid Id, long Count, double Ratio, decimal Rate, Mode? Fallback = Mode.On);")]
    public async Task A_sealed_record_of_settings_binds_clean(string declaration)
    {
        var output = await Compile("Application", "namespace App;\n" + declaration);

        Assert.Empty(output.Errors);
        var registration = output.Generated("Levee.Assembly.g.cs");
        Assert.Contains("global::Levee.SettingsBinding.Add(services, configuration,", registration, StringComparison.Ordinal);
        Assert.Contains("[assembly: global::Levee.LeveeSettings(\"Acme", registration, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Its_parameters_are_its_schema_required_unless_nullable_or_defaulted()
    {
        var output = await Compile("Application", "namespace App;\n[Settings(\"Acme\")] internal sealed partial record AcmeSettings(Uri Url, [property: Secret] string Key, int? Region, int Port = 443);");

        var registration = output.Generated("Levee.Assembly.g.cs");
        Assert.Contains("[assembly: global::Levee.LeveeSettings(\"Acme\", \"Key\")]", registration, StringComparison.Ordinal);
        Assert.Contains("new global::Levee.Setting(\"Url\", typeof(global::System.Uri), true, false)", registration, StringComparison.Ordinal);
        Assert.Contains("new global::Levee.Setting(\"Key\", typeof(string), true, true)", registration, StringComparison.Ordinal);
        Assert.Contains("new global::Levee.Setting(\"Region\", typeof(int), false, false)", registration, StringComparison.Ordinal);
        Assert.Contains("new global::Levee.Setting(\"Port\", typeof(int), false, false, 443)", registration, StringComparison.Ordinal);
        Assert.Contains("static v => new global::App.AcmeSettings((global::System.Uri)v[0]!, (string)v[1]!, (int?)v[2], (int)v[3]!)", registration, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_record_holding_a_secret_prints_it_as_secret()
    {
        var output = await Compile("Adapter", "namespace App;\n[Settings(\"Acme\")] internal sealed partial record AcmeSettings(Uri Url, [property: Secret] string Key);");

        Assert.Empty(output.Errors);
        var printed = output.Generated("Levee.Settings.g.cs");
        Assert.Contains("builder.Append(\", Key = [secret]\");", printed, StringComparison.Ordinal);
        Assert.DoesNotContain("this.Key", printed, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[Settings(\"Acme\")] public record AcmeSettings(Uri Url);", "isn't a sealed record class of its own")]
    [InlineData("[Settings(\"Acme\")] public sealed class AcmeSettings(Uri Url) { public Uri Url { get; } = Url; }", "isn't a sealed record class of its own")]
    [InlineData("[Settings(\"Acme\")] public sealed record AcmeSettings<T>(Uri Url);", "isn't a sealed record class of its own")]
    [InlineData("public static class Outer { [Settings(\"Acme\")] public sealed record AcmeSettings(Uri Url); }", "isn't a sealed record class of its own")]
    [InlineData("[Settings(\"Acme\")] public sealed record AcmeSettings;", "it has no parameters")]
    [InlineData("[Settings(\"Acme Key\")] public sealed record AcmeSettings(Uri Url);", "isn't a configuration path")]
    [InlineData("[Settings(\"\")] public sealed record AcmeSettings(Uri Url);", "isn't a configuration path")]
    [InlineData("[Settings(\"Acme\")] public sealed record AcmeSettings(string[] Hosts);", "its Hosts is a string[], which no one setting holds")]
    [InlineData("[Settings(\"Acme\")] public sealed record AcmeSettings(object Value);", "its Value is a object, which no one setting holds")]
    [InlineData("[Settings(\"Acme\")] public sealed record AcmeSettings(Uri Url) { public string Key { get; init; } = \"\"; }", "its Key isn't one of its parameters")]
    [InlineData("[Settings(\"Acme\")] public sealed record AcmeSettings(Uri Url, [property: Secret] string Key);", "its Key is a [Secret]")]
    public async Task A_settings_record_its_registration_cant_bind_is_refused(string declaration, string problem)
    {
        var output = await Compile("Application", "namespace App;\n" + declaration);

        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE120");
        Assert.Contains(problem, Message(error), StringComparison.Ordinal);
        Assert.Contains("Fix: ", Message(error), StringComparison.Ordinal);
        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Domain")]
    [InlineData("Contracts")]
    [InlineData("Kernel")]
    [InlineData("Projection")]
    public async Task Settings_in_a_role_no_composition_binds_from_are_refused(string role)
    {
        var output = await Compile(role, "namespace App;\n[Settings(\"Acme\")] public sealed record AcmeSettings(Uri Url);");

        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE120");
        Assert.Contains($"it's in a {role} project, which no composition binds settings from", Message(error), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Hosts_own_settings_are_refused_where_a_Composition_composes_it()
    {
        var composition = await Compile("Composition", "namespace App;\npublic static class Wiring { }", "Shared");

        var output = await Compile("Host", "namespace App;\n[Settings(\"Acme\")] public sealed record AcmeSettings(Uri Url);", "App", composition.Compilation.ToMetadataReference());

        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE120");
        Assert.Contains("this Host is composed by the Composition project", Message(error), StringComparison.Ordinal);
    }

    private const string Ports = """
        namespace App;
        [Port(SelectedBy = "Providers:Prices")]
        public interface IPrices { }
        """;

    [Fact]
    public async Task An_adapters_settings_are_bound_only_where_its_port_chose_it()
    {
        var application = await Compile("Application", Ports, "Market");

        var output = await Compile("Adapter", """
            namespace App.Adapters;
            [Adapter("acme")] internal sealed class AcmePrices(AcmeSettings settings) : App.IPrices { }
            [Adapter("none")] internal sealed class NoPrices : App.IPrices { }
            [Settings("Acme", Adapter = typeof(AcmePrices))] internal sealed partial record AcmeSettings(Uri Url, [property: Secret] string Key);
            """, "Market", application.Reference());

        Assert.Empty(output.Errors);
        // Chosen only where the setting names it: unset, it names none, and the port's own refusal comes first.
        Assert.Contains(", chosen: global::Levee.PortSelection.Chooses(configuration, \"Providers:Prices\", \"acme\", null))",
            output.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sets_adapters_settings_are_bound_only_where_the_deployment_offers_it()
    {
        var application = await Compile("Application", """
            namespace App;
            [Port(Many = true, OfferedBy = "Offered:Texting")]
            public interface ITexting { }
            """, "Market");

        var output = await Compile("Adapter", """
            namespace App.Adapters;
            [Adapter("acme")] internal sealed class AcmeTexting(AcmeSettings settings) : App.ITexting { }
            [Adapter("sandbox")] internal sealed class SandboxTexting : App.ITexting { }
            [Settings("Acme", Adapter = typeof(AcmeTexting))] internal sealed partial record AcmeSettings(Uri Url, [property: Secret] string Key);
            """, "Market", application.Reference());

        Assert.Empty(output.Errors);
        Assert.Contains(", chosen: global::Levee.PortSelection.Offers(configuration, \"Offered:Texting\", \"acme\"))",
            output.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_adapter_of_two_sets_is_registered_for_each_only_where_that_set_offers_it()
    {
        var application = await Compile("Application", """
            namespace App;
            [Port(Many = true, OfferedBy = "Offered:Texting")]
            public interface ITexting { }
            [Port(Many = true, OfferedBy = "Offered:Mail")]
            public interface IMail { }
            """, "Market");

        var output = await Compile("Adapter", """
            namespace App.Adapters;
            [Adapter("acme")] internal sealed class Acme : App.ITexting, App.IMail { }
            """, "Market", application.Reference());

        Assert.Empty(output.Errors);
        var generated = output.Generated("Levee.Assembly.g.cs");
        foreach (var (port, setting) in new[] { ("ITexting", "Offered:Texting"), ("IMail", "Offered:Mail") })
        {
            var gate = $"if (global::Levee.PortSelection.Offers(configuration, \"{setting}\", \"acme\")) ";
            Assert.Contains($"{gate}global::Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddScoped<global::App.{port}>(", generated, StringComparison.Ordinal);
            Assert.Contains($"{gate}global::Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddKeyedScoped<global::App.{port}>(", generated, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_settings_Adapter_that_isnt_one_of_its_projects_is_refused()
    {
        var output = await Compile("Adapter", """
            namespace App.Adapters;
            internal sealed class Helper { }
            [Settings("Acme", Adapter = typeof(Helper))] internal sealed record AcmeSettings(Uri Url);
            """);

        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE120");
        Assert.Contains("its Adapter, Helper, isn't an adapter of this project", Message(error), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_records_under_one_section_are_refused_in_a_project_and_across_the_root()
    {
        var own = await Compile("Application", """
            namespace App;
            [Settings("Acme")] public sealed record AcmeSettings(Uri Url);
            [Settings("acme")] public sealed record MoreAcmeSettings(int Region);
            """);
        Assert.Contains("its section, acme, is AcmeSettings's too", Message(Assert.Single(own.Errors, e => e.Id == "LEVEE120")), StringComparison.Ordinal);

        var application = await Compile("Application", "namespace App;\n[Settings(\"Acme\")] public sealed record AcmeSettings(Uri Url);", "Market");
        var root = await Compile("Composition", "namespace Wiring;\n[Settings(\"Acme\")] public sealed record RootSettings(int Region);", "Market", application.Reference());

        Assert.Contains("is read by a record of Market.Application too", Message(Assert.Single(root.Errors, e => e.Id == "LEVEE120")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Binding_settings_by_hand_is_refused()
    {
        var output = await Compile("Composition", """
            using Microsoft.Extensions.DependencyInjection;
            namespace App;
            public sealed record AcmeSettings(Uri Url);
            public static class Wiring
            {
                public static void Add(IServiceCollection services) =>
                    SettingsBinding.Add(services, null, new SettingsRecord(typeof(AcmeSettings), "Acme", [new Setting("Url", typeof(Uri), true, false)], v => new AcmeSettings((Uri)v[0]!)));
            }
            """);

        Assert.Equal(3, output.Errors.Count(e => e.Id == "LEVEE020" && Message(e).Contains("binds settings by hand", StringComparison.Ordinal)
            && Message(e).Contains("Fix: mark the sealed record [Settings(\"<YourSection>\")]", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task An_assemblys_settings_written_by_hand_are_refused()
    {
        var output = await Compile("Application", "[assembly: LeveeSettings(\"Acme\", \"Key\")]\nnamespace App;");

        Assert.Contains("LEVEE020", output.Ids);
    }

    [Theory]
    [InlineData("public interface IKeyed { [Secret] string Key { get; } }\n[Settings(\"Acme\")] internal sealed record AcmeSettings(Uri Url, string Key) : IKeyed;", "its Key is a [Secret]")]
    [InlineData("[Settings(\"Acme\")] internal sealed partial record AcmeSettings([property: Secret] string Key, int key);", "its Key and key are one key, Acme:Key")]
    [InlineData("[Settings(\"Acme\")] internal sealed partial record AcmeSettings([property: Secret] string Key = \"acme-test-1\");", "its Key is a [Secret] with a default")]
    [InlineData("[Settings(\"Acme\")] internal sealed partial record AcmeSettings([property: Secret] Guid Key = default);", "its Key is a [Secret] with a default")]
    [InlineData("[Settings(\"Acme\")] internal sealed partial record AcmeSettings([property: Secret] string Key = null!);", "its Key is a [Secret] with a default")]
    [InlineData("[Settings(\"Acme\")] internal sealed partial record AcmeSettings([property: Secret] string Auth__Key, int Region = 1);", "its Auth__Key holds __, which the environment reads as ':', so Acme__Auth__Key would set Acme:Auth:Key")]
    [InlineData("[Settings(\"Acme\")] internal sealed partial record AcmeSettings([property: Secret] string Key) { public override string ToString() => Key; }", "its own ToString prints it")]
    [InlineData("[Settings(\"Acme\")] internal sealed partial record AcmeSettings([property: Secret] string Key) { private bool PrintMembers(System.Text.StringBuilder b) { b.Append(Key); return true; } }", "its own PrintMembers prints it")]
    public async Task A_record_that_would_show_its_secret_is_refused(string declaration, string problem)
    {
        var output = await Compile("Adapter", "namespace App;\n" + declaration);

        Assert.Contains(problem, Message(Assert.Single(output.Errors, e => e.Id == "LEVEE120")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_secret_marked_on_the_interface_it_implements_is_printed_and_published_as_one()
    {
        var output = await Compile("Adapter", "namespace App;\npublic interface IKeyed { [Secret] string Key { get; } }\n[Settings(\"Acme\")] internal sealed partial record AcmeSettings(Uri Url, string Key) : IKeyed;");

        Assert.Empty(output.Errors);
        Assert.Contains("builder.Append(\", Key = [secret]\");", output.Generated("Levee.Settings.g.cs"), StringComparison.Ordinal);
        Assert.Contains("[assembly: global::Levee.LeveeSettings(\"Acme\", \"Key\")]", output.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_secret_that_may_be_left_out_is_nullable_not_defaulted()
    {
        var output = await Compile("Adapter", "namespace App;\n[Settings(\"Acme\")] internal sealed partial record AcmeSettings([property: Secret] string? Key = null, [property: Secret] Guid? Token = null);");

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_port_chosen_by_a_secret_key_is_refused_whatever_its_case()
    {
        var application = await Compile("Application", "namespace App;\n[Port(SelectedBy = \"acme:KEY\")] public interface IPrices { }", "Market");
        var adapters = await Compile("Adapter", """
            namespace App.Adapters;
            [Adapter("acme")] internal sealed class AcmePrices : App.IPrices { }
            [Settings("Acme")] internal sealed partial record AcmeSettings([property: Secret] string Key);
            """, "Market", application.Reference());

        var root = await Compile("Composition", "namespace Wiring;\npublic static class Root { }", "Market", application.Reference(), adapters.Reference());

        var error = Assert.Single(root.Errors, e => e.Id == "LEVEE120");
        Assert.Contains("App.IPrices is chosen by acme:KEY, which is a [Secret] of a settings record", Message(error), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Tool")]
    [InlineData("Host")]
    public async Task A_process_composing_no_application_is_told_nothing_binds_its_settings(string role)
    {
        var output = await Compile(role, "namespace App;\n[Settings(\"Owner\")] internal sealed record OwnerSettings(string Connection);");

        Assert.Contains($"this {role} composes no application, so no AddLeveeOperations is written to bind it",
            Message(Assert.Single(output.Errors, e => e.Id == "LEVEE120")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Defaults_and_names_C_sharp_allows_are_written_as_C_sharp()
    {
        var output = await Compile("Adapter", "namespace App.@class;\n[Settings(\"Acme\")] internal sealed partial record @record(double Ratio = double.NaN, double Cap = double.PositiveInfinity, [property: Secret] string? Key = null);");

        Assert.Empty(output.Errors);
        Assert.Contains("double.NaN", output.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
    }

    // --- LEVEE037: no committed file holds a secret ---

    private static async Task<MetadataReference> Acme() =>
        (await Compile("Adapter", "namespace App.Adapters;\n[Settings(\"Acme\")] internal sealed partial record AcmeSettings(Uri Url, [property: Secret] string Key);", "Market")).Reference();

    [Theory]
    [InlineData("appsettings.json", """{ "Acme": { "Url": "https://acme.example/", "Key": "sk_live_1" } }""", true)]
    [InlineData("appsettings.Development.json", """{ "acme": { "key": "sk_test_1" } }""", true)]
    [InlineData("appsettings.Production.json", """{ "Acme:Key": "sk_live_1" }""", true)]
    [InlineData("appsettings.json", """
        {
          // The key comes from the environment.
          "Acme": { "Url": "https://acme.example/", "Key": "", },
        }
        """, false)]
    [InlineData("appsettings.json", """{ "Acme": { "Url": "https://acme.example/", "Key": null } }""", false)]
    [InlineData("appsettings.json", """{ "Other": { "Key": "not acme's" }, "Acme": { "Url": "https://acme.example/" } }""", false)]
    [InlineData("settings.json", """{ "Acme": { "Key": "not read by the configuration" } }""", false)]
    [InlineData("appsettingsLocal.json", """{ "Acme": { "Key": "acme-test-1" } }""", true)]
    public async Task A_secret_set_in_a_committed_appsettings_file_fails_the_build(string file, string json, bool refused)
    {
        var path = $"/src/App.Host/{file}";
        var output = await Compile(new Probe.Settings("Host", AdditionalFiles: new Dictionary<string, string> { [path] = json }), "namespace App;\npublic static class Program { }",
            "Market", await Acme());

        Assert.Equal(refused, output.Ids.Contains("LEVEE037"));
        if (refused)
        {
            var error = Assert.Single(output.Errors, e => e.Id == "LEVEE037");
            Assert.Equal(path, error.Location.GetLineSpan().Path);
            Assert.Contains("a [Secret] of the app's settings, in a file committed with the code", Message(error), StringComparison.Ordinal);
            Assert.Contains("set it in the environment (Acme__Key)", Message(error), StringComparison.Ordinal);
            Assert.Contains("dotnet user-secrets set Acme:Key <YourValue>", Message(error), StringComparison.Ordinal);
            // The value is the location's, never the message's: the build log is shared too.
            Assert.DoesNotContain("sk_", Message(error), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_tests_committed_file_is_held_too()
    {
        var output = await Compile(new Probe.Settings("PipelineTest", AdditionalFiles: new Dictionary<string, string> { ["/tests/App.Tests/appsettings.json"] = """{ "Acme": { "Key": "acme-test-1" } }""" }),
            "namespace App.Tests;\npublic static class Fixture { }", "Market", await Acme());

        Assert.Single(output.Errors, e => e.Id == "LEVEE037");
    }

    [Fact]
    public async Task A_projects_own_secret_is_held_in_its_own_files_too()
    {
        var output = await Compile(new Probe.Settings("Composition", AdditionalFiles: new Dictionary<string, string> { ["/src/App/appsettings.json"] = """{ "Root": { "Token": "t" } }""" }),
            "namespace App;\n[Settings(\"Root\")] internal sealed partial record RootSettings([property: Secret] string Token);");

        Assert.Single(output.Errors, e => e.Id == "LEVEE037");
    }

    private static readonly MetadataReference Http = MetadataReference.CreateFromFile(typeof(Levee.Http.ProviderClient<>).Assembly.Location);

    private const string Mail = """
        namespace App;
        [Levee.Http.Provider("acme_mail")]
        internal sealed class AcmeMailApi;
        [Settings("AcmeMail")] internal sealed record AcmeMailSettings(Uri Url);
        [Settings("AcmeMail", KeyOf = typeof(AcmeMailApi))] internal sealed partial record AcmeMailKey([property: Secret] string Key);
        """;

    [Fact]
    public async Task A_providers_key_shares_its_settings_section_each_bound_its_key_marked_whose()
    {
        var output = await Compile("Adapter", Mail, "Market", Http);

        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE120");
        var registration = output.Generated("Levee.Assembly.g.cs");
        Assert.Contains("new global::Levee.SettingsRecord(typeof(global::App.AcmeMailSettings), \"AcmeMail\"", registration, StringComparison.Ordinal);
        Assert.Contains("static v => new global::App.AcmeMailKey((string)v[0]!)) { KeyOf = typeof(global::App.AcmeMailApi) }", registration, StringComparison.Ordinal);
        Assert.Contains("[assembly: global::Levee.LeveeSettings(\"AcmeMail\", \"Key\")]", registration, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_providers_key_set_in_a_committed_file_still_fails_the_build()
    {
        var adapter = await Compile("Adapter", Mail, "Market", Http);
        var output = await Compile(new Probe.Settings("Host", AdditionalFiles: new Dictionary<string, string> { ["/src/App.Host/appsettings.json"] = """{ "AcmeMail": { "Key": "sk_1" } }""" }),
            "namespace App;\npublic static class Program { }", "Market", adapter.Reference(), Http);

        Assert.Single(output.Errors, e => e.Id == "LEVEE037");
    }

    [Theory]
    [InlineData("""[Settings("AcmeMail", KeyOf = typeof(AcmeMailApi))] internal sealed partial record AcmeMailKey(Uri Url, [property: Secret] string Key);""",
        "and so is its key AcmeMail:Url")]
    [InlineData("""[Settings("AcmeMail")] internal sealed partial record AcmeMailKey([property: Secret] string Key);""", "is AcmeMailSettings's too, so one key would be two records'")]
    [InlineData("""[Settings("AcmeMail:Key", KeyOf = typeof(AcmeMailSettings))] internal sealed partial record AcmeMailKey([property: Secret] string Key);""",
        "its KeyOf, AcmeMailSettings, isn't a typed provider client")]
    public async Task A_providers_key_that_shares_a_key_or_names_no_provider_is_refused(string declaration, string problem)
    {
        var output = await Compile("Adapter", """
            namespace App;
            [Levee.Http.Provider("acme_mail")]
            internal sealed class AcmeMailApi;
            [Settings("AcmeMail")] internal sealed record AcmeMailSettings(Uri Url);

            """ + declaration, "Market", Http);

        Assert.Contains(problem, Message(Assert.Single(output.Errors, e => e.Id == "LEVEE120")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("internal sealed class AcmeKeyHandler(AcmeMailKey key) { public AcmeMailKey Key => key; }", true)]
    [InlineData("internal sealed class AcmeKeyHandler { public AcmeKeyHandler(AcmeMailKey key) => Key = key; public AcmeMailKey Key { get; } }", true)]
    [InlineData("internal static class Reads { public static AcmeMailKey Read(IServiceProvider s) => Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<AcmeMailKey>(s); }", true)]
    [InlineData("internal static class Reads { public static object? Read(IServiceProvider s) => s.GetService(typeof(AcmeMailKey)); }", true)]
    [InlineData("internal sealed class AcmeAddress(AcmeMailSettings settings) { public Uri Url => settings.Url; }", false)]
    [InlineData("internal static class Made { public static AcmeMailKey Make() => new(\"k\"); }", false)]
    public async Task A_providers_key_taken_from_the_container_is_refused(string code, bool refused)
    {
        var output = await Compile("Adapter", Mail + code, "Market", Http);

        Assert.Equal(refused, output.Ids.Contains("LEVEE260"));
        if (refused)
        {
            Assert.Contains("takes AcmeMailKey, AcmeMailApi's key (KeyOf = typeof(AcmeMailApi)), from the container", Message(output.Errors.First(e => e.Id == "LEVEE260")),
                StringComparison.Ordinal);
        }
    }
}
