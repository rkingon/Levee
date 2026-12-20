using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A setting is read from its record, never by name (LEVEE039), but where the app composes: an [AdapterSetup], and the
/// static code of a Composition, Host or Tool.
/// </summary>
public sealed class ConfigurationTests
{
    private static Task<Probe.Output> Compile(string role, string code, string assembly = "App") =>
        Probe.CompileAsync(role, Usings + code, assembly + "." + role, [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, Binder]);

    private static readonly MetadataReference Binder =
        MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.Configuration.ConfigurationBinder).Assembly.Location);

    private const string Usings = "using System;\nusing Levee;\nusing Microsoft.Extensions.Configuration;\nusing Microsoft.Extensions.DependencyInjection;\n";

    [Theory]
    [InlineData("Application", "configuration[\"Trials:Days\"]", "[Settings(\"Trials\")] internal sealed record <YourSettings>(<YourType> Days)")]
    [InlineData("Application", "configuration.GetSection(\"Acme\")[\"Key\"]", "[Settings(\"Acme\")] internal sealed record <YourSettings>(<YourType> Key)")]
    [InlineData("Application", "configuration.GetSection(\"Acme:Calls\").Value", "[Settings(\"Acme\")] internal sealed record <YourSettings>(<YourType> Calls)")]
    [InlineData("Application", "configuration.GetValue<int>(\"Trials:Days\").ToString()", "[Settings(\"Trials\")] internal sealed record <YourSettings>(<YourType> Days)")]
    [InlineData("Application", "configuration.GetConnectionString(\"Reports\")", "[Settings(\"ConnectionStrings\")] internal sealed record <YourSettings>(<YourType> Reports)")]
    [InlineData("Infrastructure", "Environment.GetEnvironmentVariable(\"Acme__Key\")", "[Settings(\"Acme\")] internal sealed record <YourSettings>(<YourType> Key)")]
    [InlineData("Domain", "configuration[name]", "[Settings(\"<YourSection>\")] internal sealed record <YourSettings>(<YourType> <YourSetting>)")]
    [InlineData("Infrastructure", "configuration[\"Acme:Key\"]", "[Settings(\"Acme\")] internal sealed record <YourSettings>(<YourType> Key)")]
    [InlineData("Application", "configuration[\"Auth:api-key\"]", "[Settings(\"Auth\")] internal sealed record <YourSettings>(<YourType> <YourSetting>)")]
    [InlineData("Infrastructure", "Environment.ExpandEnvironmentVariables(\"%ACME_KEY%\")", "[Settings(\"<YourSection>\")] internal sealed record <YourSettings>(<YourType> <YourSetting>)")]
    public async Task A_setting_read_by_name_where_nothing_composes_is_refused_with_its_record(string role, string read, string record)
    {
        var output = await Compile(role, $$"""
            namespace App;
            public sealed class Reader(IConfiguration configuration)
            {
                public string? Read(string name) => {{read}};
            }
            """);

        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE039");
        var message = error.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains($"in a {role} project, which composes nothing", message, StringComparison.Ordinal);
        Assert.Contains($"Fix: declare it as a settings record, {record}", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sections_bind_is_one_read_naming_its_section()
    {
        var output = await Compile("Application", """
            namespace App;
            public sealed class Limits { public int Notes { get; set; } }
            public sealed class Reader(IConfiguration configuration)
            {
                public Limits Read() { var limits = new Limits(); configuration.GetSection("App:Limits").Bind(limits); return limits; }
            }
            """);

        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE039");
        Assert.Contains("[Settings(\"App:Limits\")] internal sealed record <YourSettings>(<YourType> <YourSetting>)", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_adapter_reads_only_in_its_setup()
    {
        var output = await Compile("Adapter", """
            namespace App.Adapters;
            internal sealed class Calls { public int Retries { get; set; } }
            internal static class AcmeSetup
            {
                [AdapterSetup]
                internal static void AddAcme(IServiceCollection services, IConfiguration configuration) =>
                    services.AddSingleton(_ => { var calls = new Calls(); configuration.GetSection("Acme:Calls").Bind(calls); return calls; });
            }
            internal sealed class AcmeKey(IConfiguration configuration)
            {
                public string? Key => configuration["Acme:Key"];
            }
            """);

        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE039");
        Assert.Contains("AcmeKey.Key.get reads configuration[\"Acme:Key\"] by name outside an [AdapterSetup]", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Composition")]
    [InlineData("Host")]
    [InlineData("Tool")]
    public async Task A_composing_role_reads_as_it_composes_and_not_after(string role)
    {
        var output = await Compile(role, """
            namespace App;
            public static class Wiring
            {
                public static IServiceCollection AddAgents(this IServiceCollection services, IConfiguration configuration) =>
                    services.AddSingleton(_ => new Agent(configuration["Agent:Name"] ?? "agent", configuration.GetConnectionString("Agents")));
            }
            public sealed record Agent(string Name, string? Connection);
            public sealed class Poller(IConfiguration configuration)
            {
                public string? Every() => configuration["Poll:Every"];
            }
            """);

        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE039");
        Assert.Contains("Poller.Every() reads configuration[\"Poll:Every\"] by name outside the entry point and the methods that take what the app composes with",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private const string FeatureManagement = """
        namespace Microsoft.FeatureManagement
        {
            public sealed class FeatureFilterEvaluationContext { public IConfiguration Parameters { get; set; } = null!; }
            public interface IFeatureFilterMetadata { }
            public interface IFeatureFilter : IFeatureFilterMetadata { System.Threading.Tasks.Task<bool> EvaluateAsync(FeatureFilterEvaluationContext context); }
            public interface IContextualFeatureFilter<TContext> : IFeatureFilterMetadata
            {
                System.Threading.Tasks.Task<bool> EvaluateAsync(FeatureFilterEvaluationContext featureFilterContext, TContext appContext);
            }
            public interface IFilterParametersBinder { object BindParameters(IConfiguration parameters); }
        }
        """;

    [Fact]
    public async Task A_feature_filters_own_parameters_are_its_definition_and_the_apps_settings_still_its_record()
    {
        var output = await Compile("Infrastructure", FeatureManagement + """
            namespace App
            {
                using System.Linq;
                using System.Threading.Tasks;
                using Microsoft.FeatureManagement;
                public sealed class TenantFilter(IConfiguration configuration) : IContextualFeatureFilter<string>, IFilterParametersBinder
                {
                    public Task<bool> EvaluateAsync(FeatureFilterEvaluationContext context, string tenant) =>
                        Task.FromResult(context.Parameters.GetSection("Tenants").Get<string[]>()?.Contains(tenant) == true && configuration["Rollout:Open"] == "yes");

                    public object BindParameters(IConfiguration settings) => settings.Get<string[]>() ?? [];

                    // Not the filter's evaluation: the context it's handed is anyone's.
                    public bool Other(FeatureFilterEvaluationContext context) => context.Parameters["On"] == "true";
                }
                public sealed class OnFilter : IFeatureFilter
                {
                    public Task<bool> EvaluateAsync(FeatureFilterEvaluationContext c) => Task.FromResult(c.Parameters["On"] == "true");
                }
                // A contextual filter whose app context is an evaluation context too: only the filter's own is its definition.
                public sealed class NestedFilter : IContextualFeatureFilter<FeatureFilterEvaluationContext>
                {
                    public Task<bool> EvaluateAsync(FeatureFilterEvaluationContext context, FeatureFilterEvaluationContext app) =>
                        Task.FromResult(context.Parameters["On"] == "true" && app.Parameters["Acme:Key"] == "yes");
                }
                // An extension that hands back some other configuration isn't the filter's parameters read on.
                public static class Elsewhere
                {
                    public static IConfiguration Settings(this IConfiguration parameters) => parameters;
                }
                public sealed class SettingsFilter : IFeatureFilter
                {
                    public Task<bool> EvaluateAsync(FeatureFilterEvaluationContext context) => Task.FromResult(context.Parameters.Settings()["Acme:Key"] == "yes");
                }
            }
            """);

        var refused = output.Errors.Where(e => e.Id == "LEVEE039").Select(e => e.GetMessage(CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal).ToList();
        Assert.Collection(refused,
            m => Assert.Matches(@"NestedFilter\.EvaluateAsync\(.*\) reads app\.Parameters\[""Acme:Key""\] by name", m),
            m => Assert.Matches(@"SettingsFilter\.EvaluateAsync\(.*\) reads context\.Parameters\.Settings\(\)\[""Acme:Key""\] by name", m),
            m => Assert.Matches(@"TenantFilter\.EvaluateAsync\(.*\) reads configuration\[""Rollout:Open""\] by name", m),
            m => Assert.Matches(@"TenantFilter\.Other\(.*\) reads context\.Parameters\[""On""\] by name", m));
    }

    private const string Routes = """
        namespace Microsoft.AspNetCore.Routing
        {
            public interface IEndpointRouteBuilder { }
            public static class Endpoints { public static void MapGet(this IEndpointRouteBuilder app, string pattern, System.Func<string?> answer) { } }
        }
        """;

    [Fact]
    public async Task Composing_is_what_takes_a_builder_not_what_is_static()
    {
        var output = await Compile("Host", Routes + """
            namespace App
            {
                using Microsoft.AspNetCore.Routing;
                public sealed class Startup(IConfiguration configuration)
                {
                    // An instance startup wiring the configuration composes.
                    public void ConfigureServices(IServiceCollection services) => services.AddSingleton(new Agent(configuration.GetConnectionString("Agents")));

                    // A route's callback runs per request, though it's written where the app composes.
                    public static void Map(IEndpointRouteBuilder app, IConfiguration configuration) => app.MapGet("/", () => configuration["Banner:Text"]);

                    // Static, and composes nothing: what it reads, it reads at run time.
                    public static string? Banner(IConfiguration configuration) => configuration["Banner:Text"];
                }
                public sealed record Agent(string? Connection);
            }
            """);

        var refused = output.Errors.Where(e => e.Id == "LEVEE039").Select(e => e.GetMessage(CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(2, refused.Count);
        Assert.Contains(refused, m => m.Contains("in a callback that runs once the app is serving", StringComparison.Ordinal));
        Assert.Contains(refused, m => m.Contains("Startup.Banner(IConfiguration configuration) reads", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Levees_options_are_what_the_app_composes_with()
    {
        var output = await Compile("Composition", """
            namespace App;
            internal static class Composing
            {
                // Inside AddLeveeOperations(configuration, o => o.Drains(configuration)): configured as the app composes.
                public static LeveeOptions Drains(this LeveeOptions options, IConfiguration configuration) =>
                    configuration["Events:S3:Bucket"] is { Length: > 0 } ? options : options;

                // Static, and composes nothing.
                public static string? Bucket(IConfiguration configuration) => configuration["Events:S3:Bucket"];
            }
            """);

        var refused = Assert.Single(output.Errors, e => e.Id == "LEVEE039");
        Assert.Contains("Composing.Bucket(IConfiguration configuration) reads", refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_read_is_held_however_it_is_reached()
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Infrastructure", Files: new Dictionary<string, string>
        {
            // A file of the app's own marked generated is the app's still.
            ["Generated.cs"] = "// <auto-generated/>\nnamespace App;\npublic static class Marked { public static string? Key(Microsoft.Extensions.Configuration.IConfiguration c) => c[\"Acme:Key\"]; }",
        }), Usings + """
            namespace App;
            public static class Reads
            {
                public static Func<string, string?> Variable() => Environment.GetEnvironmentVariable;
                public static string? Provider(IConfigurationProvider provider) => provider.TryGet("Acme:Key", out var key) ? key : null;
            }
            """, "App.Infrastructure", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, Binder);

        Assert.Equal(3, output.Errors.Count(e => e.Id == "LEVEE039"));
    }

    [Fact]
    public async Task Watching_the_configuration_reads_no_setting()
    {
        var output = await Compile("Application", """
            namespace App;
            public static class Watching
            {
                public static void Watch(this IConfiguration configuration, Action changed) => configuration.GetReloadToken().RegisterChangeCallback(_ => changed(), null);
            }
            public sealed class Settings(IConfiguration configuration)
            {
                public void Watch() => configuration.Watch(() => { });
            }
            """);

        Assert.DoesNotContain("LEVEE039", output.Ids);
    }

    [Fact]
    public async Task A_programs_top_level_statements_compose()
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Tool", Exe: true), Usings + """
            var configuration = new ConfigurationManager();
            configuration["Roles:App"] = "app";
            Console.WriteLine(configuration["Roles:App"] ?? Environment.GetEnvironmentVariable("ConnectionStrings__Owner"));
            """, "App.Tool", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, Binder);

        Assert.DoesNotContain("LEVEE039", output.Ids);
    }

    [Theory]
    [InlineData("Web")]
    [InlineData("Client")]
    [InlineData("Projection")]
    [InlineData("PipelineTest")]
    public async Task A_web_a_client_and_a_test_arent_held_to_it(string role)
    {
        var output = await Compile(role, """
            namespace App;
            public sealed class Reader(IConfiguration configuration)
            {
                public string? Read() => configuration["Levee:Platform"] ?? Environment.GetEnvironmentVariable("TOKEN");
            }
            """);

        Assert.DoesNotContain("LEVEE039", output.Ids);
    }

    [Fact]
    public async Task Setting_a_value_reads_none()
    {
        var output = await Compile("Application", """
            namespace App;
            public sealed class Writer(IConfiguration configuration)
            {
                public void Write() => configuration["Trials:Days"] = "14";
            }
            """);

        Assert.DoesNotContain("LEVEE039", output.Ids);
    }
}
