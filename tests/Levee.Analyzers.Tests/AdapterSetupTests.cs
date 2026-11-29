using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// An adapter's own setup (a provider's typed client) is called by its project's generated registration wherever the app
/// composes, so a Host that composes itself registers it without calling anything of the adapter's (LEVEE013), and nothing
/// else can call it (LEVEE118).
/// </summary>
public sealed class AdapterSetupTests
{
    private static Task<Probe.Output> Compile(string role, string code, string assembly = "App", params MetadataReference[] more) =>
        Probe.CompileAsync(role, code, assembly + "." + role, [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, .. more]);

    private const string Usings = "using Levee;\nusing Microsoft.Extensions.Configuration;\nusing Microsoft.Extensions.DependencyInjection;\n";

    [Theory]
    [InlineData("internal static class Setup { [AdapterSetup] internal static void AddAcme(IServiceCollection services, IConfiguration configuration) { } }", false)]
    [InlineData("internal static class Setup { [AdapterSetup] internal static IServiceCollection AddAcme(this IServiceCollection services, IConfiguration? configuration) => services; }", false)]
    [InlineData("public static class Setup { [AdapterSetup] internal static void AddAcme(IServiceCollection services, IConfiguration configuration) { } }", false)]
    [InlineData("public static class Setup { [AdapterSetup] public static void AddAcme(IServiceCollection services, IConfiguration configuration) { } }", true)]
    [InlineData("internal sealed class Setup { [AdapterSetup] internal void AddAcme(IServiceCollection services, IConfiguration configuration) { } }", true)]
    [InlineData("internal static class Setup { [AdapterSetup] internal static void AddAcme<T>(IServiceCollection services, IConfiguration configuration) { } }", true)]
    [InlineData("internal static class Setup { [AdapterSetup] internal static void AddAcme(IServiceCollection services) { } }", true)]
    [InlineData("internal static class Setup { [AdapterSetup] internal static void AddAcme(IServiceCollection services, ref IConfiguration configuration) { } }", true)]
    [InlineData("internal static class Setup { [AdapterSetup] internal static int AddAcme(IServiceCollection services, IConfiguration configuration) => 0; }", true)]
    [InlineData("internal static class Outer { private static class Setup { [AdapterSetup] internal static void AddAcme(IServiceCollection services, IConfiguration configuration) { } } }", true)]
    [InlineData("internal static class Setup<T> { [AdapterSetup] internal static void AddAcme(IServiceCollection services, IConfiguration configuration) { } }", true)]
    [InlineData("file static class Setup { [AdapterSetup] internal static void AddAcme(IServiceCollection services, IConfiguration configuration) { } }", true)]
    [InlineData("internal static class Setup { [AdapterSetup] internal static async void AddAcme(IServiceCollection services, IConfiguration configuration) => await Task.Yield(); }", true)]
    [InlineData("internal static class Setup { [AdapterSetup] internal static void @class(IServiceCollection services, IConfiguration configuration) { } }", false)]
    public async Task A_setup_is_internal_static_and_takes_what_its_registration_hands_it(string declaration, bool refused)
    {
        var output = await Compile("Adapter", Usings + "using System.Threading.Tasks;\nnamespace App;\n" + declaration);

        // What the registration calls is what compiles: a setup it can't name is refused, not written into code that fails.
        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Ids.Contains("LEVEE118"));
    }

    [Theory]
    [InlineData("Composition")]
    [InlineData("Application")]
    [InlineData("Host")]
    public async Task A_setup_outside_an_Adapter_project_is_called_by_nothing_and_refused(string role)
    {
        var output = await Compile(role, Usings + "namespace App;\ninternal static class Setup { [AdapterSetup] internal static void AddAcme(IServiceCollection services, IConfiguration configuration) { } }");

        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE118");
        Assert.Contains($"Setup.AddAcme is marked [AdapterSetup], but it's in a {role} project", error.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_adapters_registration_calls_its_setup_with_the_roots_configuration()
    {
        var output = await Compile("Adapter", Usings + """
            namespace App;
            internal static class Setup
            {
                [AdapterSetup]
                internal static void AddAcme(IServiceCollection services, IConfiguration configuration) { }

                [AdapterSetup]
                internal static void AddOther(IServiceCollection services, IConfiguration? configuration) { }
            }
            """);

        Assert.Empty(output.Errors);
        var registration = output.Generated("Levee.Assembly.g.cs");
        Assert.Contains("[assembly: global::Levee.LeveeRegistration(", registration, StringComparison.Ordinal);
        // A setup that needs the configuration is told so before anything is registered, so nothing is left half-done.
        var told = registration.IndexOf("if (configuration is null)", StringComparison.Ordinal);
        Assert.True(told >= 0 && told < registration.IndexOf("AddSingleton", StringComparison.Ordinal), registration);
        Assert.Contains("Setup.AddAcme sets up App.Adapter's adapters from the configuration: pass it to AddLeveeOperations, or take IConfiguration? and read it as the adapter is resolved.",
            registration, StringComparison.Ordinal);
        // Once per collection, however many roots compose it.
        Assert.Contains("if (!global::System.Linq.Enumerable.Any(services, static d => d.ServiceType == typeof(SetUp)))", registration, StringComparison.Ordinal);
        Assert.Contains("global::App.Setup.AddAcme(services, configuration!);", registration, StringComparison.Ordinal);
        Assert.Contains("global::App.Setup.AddOther(services, configuration);", registration, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("AddAcme(services, configuration);", true)]
    [InlineData("System.Action<IServiceCollection, IConfiguration> later = AddAcme;", true)]
    [InlineData("services.AddSingleton<object>(new object());", false)]
    public async Task A_setup_is_called_by_its_registration_alone(string call, bool refused)
    {
        var output = await Compile("Adapter", Usings + $$"""
            namespace App;
            internal static class Setup
            {
                [AdapterSetup]
                internal static void AddAcme(IServiceCollection services, IConfiguration configuration) { }

                [AdapterSetup]
                internal static void AddOther(IServiceCollection services, IConfiguration configuration)
                {
                    {{call}}
                }
            }
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Ids.Contains("LEVEE118"));
    }

    private const string Adapter = Usings + """
        namespace App.Adapters;
        internal static class Setup
        {
            [AdapterSetup]
            internal static void AddRates(IServiceCollection services, IConfiguration configuration) { }
        }
        public static class Rates
        {
            // Work run at startup, in the shape of a registration.
            public static void RefreshRates(this IServiceCollection services) => System.IO.File.WriteAllText("rates.txt", "");
            public static IServiceCollection AddRates(this IServiceCollection services) => services;
        }
        """;

    [Theory]
    [InlineData("", false)]
    [InlineData("services.RefreshRates();", true)]
    [InlineData("services.AddRates();", true)]
    public async Task A_host_registers_an_adapters_setup_by_composing_and_calls_nothing_of_the_adapters(string call, bool refused)
    {
        var adapter = await Compile("Adapter", Adapter);
        Assert.Empty(adapter.Errors);
        var composition = await Compile("Composition", "namespace App; internal static class Wiring;", "App", adapter.Reference());
        Assert.Empty(composition.Errors);
        var host = $$"""
            using App.Adapters;
            using Microsoft.Extensions.DependencyInjection;
            public static class Program
            {
                public static void Compose(IServiceCollection services)
                {
                    {{call}}
                }
            }
            """;

        var composing = await Compile("Host", host, "App", adapter.Reference());
        var composed = await Compile("Host", host, "App", adapter.Reference(), composition.Reference());

        Assert.Equal(refused, composing.Ids.Contains("LEVEE013"));
        Assert.Equal(refused, composed.Ids.Contains("LEVEE013"));
    }

    [Fact]
    public async Task A_client_an_Infrastructure_project_shares_is_registered_by_its_own_extension_which_a_host_calls()
    {
        var infrastructure = await Compile("Infrastructure", Usings + """
            namespace App.Transport;
            public static class AcmeTransport
            {
                public static IServiceCollection AddAcmeTransport(this IServiceCollection services, IConfiguration configuration) => services;
            }
            """);
        Assert.Empty(infrastructure.Errors);

        var host = await Compile("Host", """
            using App.Transport;
            using Microsoft.Extensions.Configuration;
            using Microsoft.Extensions.DependencyInjection;
            public static class Program
            {
                public static void Compose(IServiceCollection services, IConfiguration configuration) => services.AddAcmeTransport(configuration);
            }
            """, "App", infrastructure.Reference());

        Assert.Empty(host.Errors);
    }
}
