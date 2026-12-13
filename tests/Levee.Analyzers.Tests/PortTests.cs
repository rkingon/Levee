using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

public sealed class PortTests
{
    private static readonly MetadataReference Levee = MetadataReference.CreateFromFile(typeof(IOperation).Assembly.Location);
    private static readonly MetadataReference Di = MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly.Location);
    private static readonly MetadataReference Configuration = MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.Configuration.IConfiguration).Assembly.Location);

    private const string Usings = "using System;\nusing Levee;\n";

    private static Task<Probe.Output> Compile(string role, string source, string assembly, params MetadataReference[] more) =>
        Probe.CompileAsync(role, Usings + source, assembly, [Levee, Di, Configuration, .. more]);

    private static Task<Probe.Output> CompileAgainstLevee(string role, string source, string assembly = "App", params MetadataReference[] more) =>
        Probe.CompileAsync(role, "using System;\nusing Levee;\n" + source, assembly, [Levee, .. more]);

    private static Task<Probe.Output> CompileNamedByRole(string role, string code, string assembly = "App", params MetadataReference[] more) =>
        Probe.CompileAsync(role, code, assembly + "." + role, [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, .. more]);

    private static Task<Probe.Output> CompileWithTasks(string role, string source, string assembly, params MetadataReference[] more) =>
        Probe.CompileAsync(role, "using System;\nusing System.Threading;\nusing System.Threading.Tasks;\nusing Levee;\n" + source,
            assembly, [Levee, Di, Configuration, .. more]);

    /// <summary>An Application declaring <paramref name="ports"/>, adapters over it, and a Host over both.</summary>
    private static async Task<Probe.Output> Host(string ports, params string[] adapters)
    {
        var application = await Compile("Application", "namespace App;\n" + ports, "App.Application");
        var references = new List<MetadataReference> { application.Reference() };
        for (var i = 0; i < adapters.Length; i++)
        {
            var adapter = await Compile("Adapter", "using App;\nnamespace App.Adapters;\n" + adapters[i], $"App.Adapters{i}", application.Reference());
            Assert.Empty(adapter.Errors);
            references.Add(adapter.Reference());
        }
        return await Compile("Host", "public static class Program;", "App.Host", [.. references]);
    }

    [Fact]
    public async Task A_port_with_one_adapter_is_bound_to_it()
    {
        var host = await Host("public interface INotes : IRepository<Note>; public sealed class Note : IAggregateRoot;",
            "internal sealed class EfNotes : INotes;");

        Assert.Empty(host.Errors);
        Assert.Contains("global::Levee.Generated.LeveeRegistration_App_Adapters0.Register(services, configuration);", host.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_port_chosen_by_a_setting_is_bound_by_it()
    {
        var host = await Host("""[Port(SelectedBy = "Providers:Prices")] public interface IPrices;""",
            """[Adapter("s3")] internal sealed class S3Prices : IPrices;""",
            """[Adapter("embedded")] internal sealed class EmbeddedPrices : IPrices;""");

        Assert.Empty(host.Errors);
        Assert.Contains("""global::Levee.PortSelection.Bind<global::App.IPrices>(services, configuration, "Providers:Prices", "App.IPrices", """
            + """new global::System.Collections.Generic.Dictionary<string, global::Levee.AdapterLifetime> { ["embedded"] = (global::Levee.AdapterLifetime)0, ["s3"] = (global::Levee.AdapterLifetime)0 }, null);""",
            host.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Host", true)]
    [InlineData("Tool", false)]
    public async Task A_tool_binds_the_ports_it_references_not_every_port(string role, bool refused)
    {
        var application = await Compile("Application", "namespace App;\n[Port] public interface IMail;", "App.Application");
        var output = await Probe.CompileAsync(new Probe.Settings(role, Exe: role == "Tool"), Usings + "public static class Program { public static void Main() { } }", "App.Process",
            Levee, Di, Configuration, application.Reference());

        Assert.Equal(refused, output.Ids.Contains("LEVEE107"));
    }

    [Fact]
    public async Task An_optional_port_falls_back_to_its_default_when_its_setting_is_unset()
    {
        var host = await Host("""[Port(SelectedBy = "App:Mail", Default = "none")] public interface IMail;""",
            """[Adapter("ses")] internal sealed class SesMail : IMail;""",
            """[Adapter("none")] internal sealed class NoMail : IMail;""");

        Assert.Empty(host.Errors);
        Assert.Contains("""global::Levee.PortSelection.Bind<global::App.IMail>(services, configuration, "App:Mail", "App.IMail", """
            + """new global::System.Collections.Generic.Dictionary<string, global::Levee.AdapterLifetime> { ["none"] = (global::Levee.AdapterLifetime)0, ["ses"] = (global::Levee.AdapterLifetime)0 }, "none");""",
            host.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""[Port(SelectedBy = "P", Default = "none")] public interface IPrices;""", "LEVEE108", """[Adapter("a")] internal sealed class A : IPrices;""")]
    [InlineData("""[Port(Default = "a")] public interface IPrices;""", "LEVEE108", """[Adapter("a")] internal sealed class A : IPrices;""")]
    [InlineData("public interface IPrices;", "LEVEE107")]
    [InlineData("[Port] public interface IPrices;", "LEVEE107", "internal sealed class Unrelated;")]
    [InlineData("[Port] public interface IPrices;", "LEVEE108", "internal sealed class A : IPrices;", "internal sealed class B : IPrices;")]
    [InlineData("[Port] public interface IPrices;", "LEVEE108", """[Adapter("a")] internal sealed class A : IPrices;""")]
    [InlineData("""[Port(SelectedBy = "P")] public interface IPrices;""", "LEVEE108", "internal sealed class A : IPrices;")]
    [InlineData("""[Port(SelectedBy = "P")] public interface IPrices;""", "LEVEE108", """[Adapter("a")] internal sealed class A : IPrices;""", """[Adapter("a")] internal sealed class B : IPrices;""")]
    public async Task A_host_binds_every_port_one_way(string ports, string? expected, params string[] adapters)
    {
        var host = await Host(ports.StartsWith("public interface", StringComparison.Ordinal) ? "[Port] " + ports : ports, adapters);

        Assert.Contains(expected, host.Ids);
    }

    [Fact]
    public async Task A_catch_that_classifies_a_ports_failure_does_no_IO()
    {
        var output = await Compile("Application", """
            public static class Search
            {
                public static string Classify(Func<string> port)
                {
                    try { return port(); }
                    catch (System.Net.Http.HttpRequestException) { return "unavailable"; }
                }
            }
            """, "App");

        Assert.DoesNotContain("LEVEE012", output.Ids);
    }

    [Theory]
    [InlineData("[Port(Many = true)] public interface IChannels;", null, "internal sealed class A : IChannels;", "internal sealed class B : IChannels;")]
    [InlineData("[Port(Many = true)] public interface IChannels;", null)]
    [InlineData("""[Port(Many = true, SelectedBy = "X")] public interface IChannels;""", "LEVEE108", "internal sealed class A : IChannels;")]
    [InlineData("[Port(Many = true)] public interface IChannels;", null, """[Adapter("a")] internal sealed class A : IChannels;""")]
    [InlineData("[Port(Many = true)] public interface IChannels;", "LEVEE108", """[Adapter("a")] internal sealed class A : IChannels;""", "internal sealed class B : IChannels;")]
    [InlineData("""[Port(Many = true, OfferedBy = "Offered:Channels")] public interface IChannels;""", null, """[Adapter("a")] internal sealed class A : IChannels;""", """[Adapter("b")] internal sealed class B : IChannels;""")]
    [InlineData("""[Port(Many = true, OfferedBy = "Offered:Channels")] public interface IChannels;""", "LEVEE108", "internal sealed class A : IChannels;")]
    [InlineData("""[Port(Many = true, OfferedBy = " ")] public interface IChannels;""", "LEVEE108", """[Adapter("a")] internal sealed class A : IChannels;""")]
    [InlineData("""[Port(OfferedBy = "Offered:Channels")] public interface IChannels;""", "LEVEE108", "internal sealed class A : IChannels;")]
    public async Task A_set_is_served_by_every_adapter_and_chosen_by_none(string ports, string? expected, params string[] adapters)
    {
        var host = await Host(ports, adapters);

        Assert.Equal(expected is null ? [] : [expected], host.Ids);
    }

    [Fact]
    public async Task An_adapter_lives_as_long_as_it_says()
    {
        var application = await Compile("Application", "namespace App;\n[Port] public interface ISignals;", "App.Application");
        var adapters = await Compile("Adapter", "using App;\n[Adapter(Lifetime = AdapterLifetime.Singleton)] internal sealed class Signals : ISignals;", "App.Adapters",
            application.Reference());

        Assert.Empty(adapters.Errors);
        var registration = adapters.Generated("Levee.Assembly.g.cs");
        Assert.Contains("AddSingleton<global::Signals>(services);", registration, StringComparison.Ordinal);
        Assert.Contains("AddSingleton<global::App.ISignals>(services, static provider =>", registration, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_test_binds_only_what_it_references()
    {
        var application = await Compile("Application", "namespace App;\n[Port] public interface IPrices;", "App.Application");
        var test = await Compile("PipelineTest", "public static class Tests;", "App.Tests", application.Reference());

        Assert.Empty(test.Errors);
    }

    [Fact]
    public async Task A_named_adapter_adapts_a_port()
    {
        var output = await Compile("Adapter", """[Adapter("x")] internal sealed class Nothing;""", "App.Adapters");

        Assert.Equal(["LEVEE109"], output.Ids);
    }

    [Theory]
    [InlineData("Application", false)]
    [InlineData("Domain", true)]
    [InlineData("Contracts", true)]
    [InlineData("Adapter", true)]
    public async Task Ports_are_declared_in_Application(string role, bool refused)
    {
        var output = await Compile(role, "[Port] public interface IPrices;", "App");

        Assert.Equal(refused, output.Ids.Contains("LEVEE010"));
    }

    [Fact]
    public async Task A_port_is_implemented_only_in_an_Adapter_project()
    {
        var output = await Compile("Application", "[Port] public interface IPrices; internal sealed class Prices : IPrices;", "App");

        Assert.Contains("LEVEE011", output.Ids);
    }

    [Fact]
    public async Task An_adapter_implements_nothing_of_Applications_but_ports()
    {
        var application = await Compile("Application", "namespace App;\npublic interface IHelper; [Port] public interface IPrices;", "App.Application");
        var sneaky = await Compile("Adapter", "using App;\ninternal sealed class Sneaky : IHelper;", "App.Adapters", application.Reference());
        var fine = await Compile("Adapter", "using App;\ninternal sealed class Prices : IPrices;", "App.Adapters", application.Reference());

        Assert.Contains("LEVEE011", sneaky.Ids);
        Assert.Empty(fine.Errors);
    }

    [Theory]
    [InlineData("Application", "new System.Net.Http.HttpClient()", true)]
    [InlineData("Domain", "System.IO.File.ReadAllText(\"x\")", true)]
    [InlineData("Contracts", "Environment.GetEnvironmentVariable(\"X\")", true)]
    [InlineData("Application", "Console.Out", true)]
    [InlineData("Application", "System.Diagnostics.Process.GetCurrentProcess()", true)]
    [InlineData("Application", "new System.IO.MemoryStream()", false)]
    [InlineData("Application", "System.Net.WebUtility.HtmlEncode(\"x\")", false)]
    [InlineData("Application", "Environment.NewLine", false)]
    [InlineData("Adapter", "new System.Net.Http.HttpClient()", false)]
    [InlineData("Kernel", "System.IO.File.Exists(\"x\")", true)]
    [InlineData("Application", "typeof(System.Net.Http.HttpRequestException)", false)]
    [InlineData("Application", "System.Net.Sockets.AddressFamily.InterNetwork", false)]
    public async Task The_core_does_IO_only_through_ports(string role, string expression, bool refused)
    {
        var output = await Compile(role, $"public static class Probe {{ public static object Go() => {expression}; }}", "App");

        Assert.Equal(refused, output.Ids.Contains("LEVEE012"));
    }

    [Theory]
    [InlineData("public sealed class Probe(IStore store) { public object Store => store; }")]
    [InlineData("public static class Probe { public static System.Threading.Tasks.Task Go() => Stores.Flush().FlushAsync(default); }")]
    [InlineData("public static class Probe { public static void Go() => Stores.Flush().Touch(); }")]
    [InlineData("public static class Probe { public static void Go() => Stores.Get().Other(); }")]
    [InlineData("public static class Probe { public static void Go() => Stores.Get()?.Other(); }")]
    public async Task A_port_of_Levees_reached_through_another_assembly_is_one_too(string source)
    {
        var kernel = await Compile("Kernel", """
            namespace App.Kernel;
            public interface IOther { void Other(); }
            public interface IStore : IFlush, IOther;
            public static class Stores { public static IFlush Flush() => null!; public static IStore Get() => null!; }
            public static class Touching { public static void Touch(this IFlush flush) { } }
            """, "App.Kernel");

        var domain = await Compile("Domain", "using App.Kernel; " + source, "App.Domain", kernel.Reference());

        Assert.Contains(domain.Errors.Select(e => e.GetMessage(System.Globalization.CultureInfo.InvariantCulture)),
            m => m.Contains("IFlush is Levee's port to the database or the queue, taken in a Domain project", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_type_of_the_apps_that_shares_a_ports_name_is_none()
    {
        var output = await Compile("Domain", "namespace Levee { public sealed record Dispatcher(string Name); } public sealed record Probe(Levee.Dispatcher Desk);", "App");

        Assert.DoesNotContain("LEVEE012", output.Ids);
    }

    [Fact]
    public async Task A_ports_name_read_for_its_text_is_no_IO()
    {
        var output = await Compile("Domain", "public static class Probe { public const string Name = nameof(Dispatcher) + nameof(IJobs); }", "App");

        Assert.DoesNotContain("LEVEE012", output.Ids);
    }

    [Theory]
    [InlineData("Domain", "IAggregateHistory", true)]
    [InlineData("Domain", "IJobs", true)]
    [InlineData("Domain", "IFlush", true)]
    [InlineData("Kernel", "IChangeSignals", true)]
    [InlineData("Contracts", "IAggregateHistory", true)]
    [InlineData("Application", "IAggregateHistory", false)]
    [InlineData("Domain", "IBilledSends", true)]
    [InlineData("Application", "IBilledSends", false)]
    [InlineData("Application", "IJobs", false)]
    [InlineData("Domain", "ProcessContext", true)]
    [InlineData("Application", "ProcessContext", false)]
    public async Task Levees_own_ports_are_the_applications_to_take(string role, string port, bool refused)
    {
        var output = await Compile(role, $"public sealed class Probe({port} port) {{ public object Port => port; }}", "App");

        Assert.Equal(refused, output.Ids.Contains("LEVEE012"));
        if (refused)
        {
            var messages = output.Errors.Select(e => e.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
            Assert.Contains(messages, port == "ProcessContext"
                ? m => m.Contains($"ProcessContext sends a process's operations through the dispatcher, taken in a {role} project", StringComparison.Ordinal)
                    && m.Contains("Fix: send from the process's RunAsync(input, context, ct) in Application", StringComparison.Ordinal)
                : m => m.Contains($"{port} is Levee's port to the database or the queue, taken in a {role} project", StringComparison.Ordinal)
                    && m.Contains($"Fix: take {port} in the Application handler", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("App.Contracts", "Contracts", false)]
    [InlineData("App.Application", "Application", true)]
    [InlineData("App.Domain", "Domain", true)]
    public async Task The_host_reaches_the_application_only_through_the_dispatcher(string assembly, string role, bool refused)
    {
        var inner = await Compile(role, "namespace Inner;\npublic static class Thing { public static int Value => 1; }", assembly);
        var host = await Compile("Host", "public static class Program { public static int Go() => Inner.Thing.Value; }", "App.Host", inner.Reference());

        Assert.Equal(refused, host.Ids.Contains("LEVEE013"));
    }

    [Fact]
    public async Task A_port_through_an_interface_of_its_own_is_still_a_port()
    {
        var output = await CompileAgainstLevee("Application", "[Port] public interface IPrices;\npublic interface ILocalPrices : IPrices;\ninternal sealed class Prices : ILocalPrices;");

        Assert.Contains("LEVEE011", output.Ids);
    }

    [Theory]
    [InlineData("public interface ICredentials<TSelf> where TSelf : ICredentials<TSelf> { static abstract TSelf Empty { get; } }", "Vendor : App.Kernel.ICredentials<Vendor> { public static Vendor Empty => new(); }", false)]
    [InlineData("public interface IMigrator { void Migrate(); }", "Vendor : App.Kernel.IMigrator { public void Migrate() { } }", true)]
    public async Task An_interface_of_static_members_is_no_way_in(string kernel, string adapter, bool refused)
    {
        var shared = await CompileAgainstLevee("Kernel", $"namespace App.Kernel;\n{kernel}", "App.Kernel");
        var output = await CompileAgainstLevee("Adapter", $"namespace App;\ninternal sealed class {adapter}", "App.Adapters", shared.Reference());

        Assert.Equal(refused, output.Ids.Contains("LEVEE011"));
    }

    [Theory]
    [InlineData("App.Kernel.IMigrator", true)]
    [InlineData("App.IOwnThing", false)]
    public async Task An_adapter_implements_ports_not_shared_interfaces(string contract, bool refused)
    {
        var kernel = await Compile("Kernel", "namespace App.Kernel;\npublic interface IMigrator { void Migrate(); }", "App.Kernel");
        var adapter = await Compile("Adapter", $$"""
            namespace App;
            internal interface IOwnThing { void Migrate(); }
            internal sealed class EfMigrator : {{contract}} { public void Migrate() { } }
            """, "App.Adapters", kernel.Reference());

        Assert.Equal(refused, adapter.Ids.Contains("LEVEE011"));
    }

    [Theory]
    [InlineData("[Port(Many = true, Default = \"missing\")]", true)]
    [InlineData("[Port(Many = true)]", false)]
    public async Task A_set_port_has_no_fallback(string port, bool refused)
    {
        var application = await CompileNamedByRole("Application", $"using Levee;\n{port} public interface IChannels;");
        Assert.Empty(application.Errors);

        var host = await CompileNamedByRole("Host", "public static class Program;", "App", application.Reference());

        Assert.Equal(refused, host.Ids.Contains("LEVEE108"));
    }

    [Fact]
    public async Task A_routed_set_of_singletons_is_a_singleton()
    {
        var application = await CompileWithTasks("Application", "namespace App;\n[Port(Many = true)] public interface ILauncher;", "App.Application");
        var adapters = await CompileWithTasks("Adapter", """
            using App;
            [Adapter("docker", Lifetime = AdapterLifetime.Singleton)] internal sealed class Docker : ILauncher;
            [Adapter("ecs", Lifetime = AdapterLifetime.Singleton)] internal sealed class Ecs : ILauncher;
            """, "App.Adapters", application.Reference());
        var host = await CompileWithTasks("Host", "public static class Program;", "App.Host", application.Reference(), adapters.Reference());

        Assert.Empty(host.Errors);
        Assert.Contains("AddSingleton<global::Levee.IAdapters<global::App.ILauncher>>", host.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("[Adapter]", true)]
    public async Task A_test_composes_only_the_fakes_it_marks_as_adapters(string marked, bool composed)
    {
        var application = await CompileWithTasks("Application", "using Levee;\nnamespace App;\n[Port] public interface IEmbedder { int Embed(); }", "App.Application");
        var test = await CompileWithTasks("PipelineTest", $"using Levee;\nnamespace App.Tests;\n{marked} internal sealed class FakeEmbedder : App.IEmbedder {{ public int Embed() => 1; }}",
            "App.Tests", application.Reference());

        Assert.Equal(composed, test.Generated("Levee.Assembly.g.cs").Contains("FakeEmbedder", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Application", "Guid.CreateVersion7()", "LEVEE003")]
    [InlineData("Application", "Guid.CreateVersion7(DateTimeOffset.UnixEpoch)", null)]
    [InlineData("Application", "new System.IO.StreamReader(\"rates.json\")", "LEVEE012")]
    [InlineData("Application", "new System.IO.StreamReader(new System.IO.MemoryStream())", null)]
    [InlineData("Application", "System.Xml.Linq.XDocument.Load(\"rates.xml\")", "LEVEE012")]
    [InlineData("Application", "System.IO.Path.GetTempFileName()", "LEVEE012")]
    [InlineData("Application", "Environment.ExpandEnvironmentVariables(\"%HOME%\")", "LEVEE012")]
    [InlineData("Contracts", "System.Net.Http.HttpMethod.Get", null)]
    [InlineData("Contracts", "new System.Net.Http.Headers.MediaTypeHeaderValue(\"application/json\")", null)]
    public async Task Clock_and_IO_have_no_side_doors(string role, string expression, string? expected)
    {
        var output = await Probe.CompileAsync(role, $"using System;\nusing Levee;\npublic static class Probe {{ public static object Go() => {expression}; }}", "App",
            Levee, MetadataReference.CreateFromFile(typeof(System.Xml.Linq.XDocument).Assembly.Location));

        Assert.Equal(expected is null ? [] : new[] { expected }, output.Ids.Distinct());
    }

    [Fact]
    public async Task A_member_named_without_its_type_is_its_types_IO()
    {
        var output = await Probe.CompileAsync("Application", "using static System.IO.File;\npublic static class Reader { public static string Go() => ReadAllText(\"x\"); }", "App", Levee);

        Assert.Contains("LEVEE012", output.Ids);
    }

    [Theory]
    [InlineData("System.IO.Compression.ZipFile.OpenRead(\"x.zip\")")]
    [InlineData("System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(\"x.pem\")")]
    [InlineData("new System.Xml.XmlTextReader(\"https://example.com/x.xml\")")]
    [InlineData("System.Reflection.Assembly.LoadFrom(\"x.dll\")")]
    public async Task The_core_does_no_IO_by_these_doors_either(string expression)
    {
        var output = await CompileAgainstLevee("Application", $"public static class Probe {{ public static object Go() => {expression}; }}", "App",
            MetadataReference.CreateFromFile(typeof(System.IO.Compression.ZipFile).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(System.IO.Compression.ZipArchive).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(System.Xml.XmlTextReader).Assembly.Location));

        Assert.Contains("LEVEE012", output.Ids);
    }

    [Fact]
    public async Task Native_code_in_the_core_is_IO()
    {
        var output = await CompileAgainstLevee("Application", """public static partial class Native { [System.Runtime.InteropServices.DllImport("libc")] public static extern int getpid(); }""");

        Assert.Contains("LEVEE012", output.Ids);
    }

    [Fact]
    public async Task A_doc_comment_naming_an_IO_type_does_no_IO()
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Application", Documented: true), """
            using Levee;
            namespace App;
            /// <summary>Reads like <see cref="System.IO.File"/>, through a port.</summary>
            public static class Reader;
            """, "App", Levee);

        Assert.DoesNotContain("LEVEE012", output.Ids);
    }
}
