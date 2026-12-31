using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A Web is a process serving pages: it sees Kernel, Contracts, Client and other webs, reaches the platform only through
/// Levee.Client, and does no I/O of its own (LEVEE002, LEVEE012).
/// </summary>
public sealed class WebRoleTests
{
    private static readonly MetadataReference Levee = GeneratorTests.Levee;
    private static readonly MetadataReference Client = MetadataReference.CreateFromFile(typeof(global::Levee.Client.LeveeClient).Assembly.Location);
    private static readonly MetadataReference Factory = MetadataReference.CreateFromFile(typeof(System.Net.Http.IHttpClientFactory).Assembly.Location);
    private static readonly MetadataReference Di = MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly.Location);
    private static readonly MetadataReference DiResolution =
        MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions).Assembly.Location);

    private static Task<Probe.Output> Web(string source, params MetadataReference[] more) =>
        Probe.CompileAsync("Web", $$"""
            using System;
            using System.IO;
            using System.Net.Http;
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            using Levee.Client;
            using Microsoft.Extensions.DependencyInjection;

            {{source}}
            """, "App", [Levee, Client, Factory, Di, DiResolution, .. more]);

    private static IEnumerable<string> Messages(Probe.Output output, string id) =>
        output.Errors.Where(d => d.Id == id).Select(d => d.GetMessage(CultureInfo.InvariantCulture));

    [Theory]
    [InlineData("Web", "Kernel", false)]
    [InlineData("Web", "Contracts", false)]
    [InlineData("Web", "Client", false)]
    [InlineData("Web", "Web", false)]
    [InlineData("Web", "Application", true)]
    [InlineData("Web", "Domain", true)]
    [InlineData("Web", "Adapter", true)]
    [InlineData("Web", "Infrastructure", true)]
    [InlineData("Web", "Composition", true)]
    [InlineData("Web", "Projection", true)]
    [InlineData("Web", "Host", true)]
    [InlineData("Web", "Tool", true)]
    [InlineData("PipelineTest", "Web", false)]
    [InlineData("TestSupport", "Web", false)]
    [InlineData("Host", "Web", true)]
    [InlineData("Composition", "Web", true)]
    [InlineData("Client", "Web", true)]
    [InlineData("Application", "Web", true)]
    public async Task A_web_sees_the_contract_and_the_client_and_only_a_test_or_a_web_sees_it(string role, string referenced, bool refused)
    {
        var other = await Probe.CompileAsync(referenced, "public static class Other;", "Other", Levee);

        var output = await Probe.CompileAsync(role, "public static class Mine;", "App", Levee, other.Reference());

        Assert.Equal(refused, output.Ids.Contains("LEVEE002"));
    }

    [Fact]
    public async Task A_web_that_references_the_application_is_told_to_send_through_the_client()
    {
        var application = await Probe.CompileAsync("Application", "public static class Other;", "Other", Levee);

        var output = await Probe.CompileAsync("Web", "public static class Mine;", "App", Levee, application.Reference());

        Assert.Contains(Messages(output, "LEVEE002"), m => m.Contains("a Client or a Web sends its operations through the LeveeClient", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Npgsql", true)]
    [InlineData("Npgsql.EntityFrameworkCore.PostgreSQL", true)]
    [InlineData("Microsoft.EntityFrameworkCore", true)]
    [InlineData("Microsoft.EntityFrameworkCore.Relational", true)]
    [InlineData("Microsoft.Data.SqlClient", true)]
    [InlineData("System.Data.SqlClient", true)]
    [InlineData("Dapper", true)]
    [InlineData("Oxbow", true)]
    [InlineData("Levee.EntityFrameworkCore", true)]
    [InlineData("Levee.Oxbow", true)]
    [InlineData("NpgsqlRest", false)]
    [InlineData("Oxbowl", false)]
    [InlineData("Microsoft.AspNetCore.Components.Web", false)]
    [InlineData("Microsoft.Extensions.Http", false)]
    public async Task A_web_references_nothing_that_reaches_the_database_or_the_queue(string package, bool refused)
    {
        var data = await Probe.CompileAsync(new Probe.Settings(""), "public static class Data;", package);

        var output = await Probe.CompileAsync("Web", "public static class Mine;", "App", Levee, data.Reference());

        Assert.Equal(refused, Messages(output, "LEVEE008").Any(m => m.Contains($"may not reference {package}, which reaches the database or the queue", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("Host")]
    [InlineData("Adapter")]
    public async Task A_process_or_an_adapter_may_reference_the_database(string role)
    {
        var data = await Probe.CompileAsync(new Probe.Settings(""), "public static class Data;", "Npgsql");

        var output = await Probe.CompileAsync(role, "public static class Mine;", "App", Levee, data.Reference());

        Assert.DoesNotContain("LEVEE002", output.Ids);
        Assert.DoesNotContain("LEVEE008", output.Ids);
    }

    [Theory]
    [InlineData("Microsoft.AspNetCore", false)]
    [InlineData("Microsoft.AspNetCore.Components.Web", false)]
    [InlineData("Microsoft.AspNetCore.Authentication.OpenIdConnect", false)]
    [InlineData("Microsoft.IdentityModel.Protocols.OpenIdConnect", false)]
    [InlineData("Microsoft.Bcl.Cryptography", false)]
    [InlineData("Microsoft.Bcl.AsyncInterfaces", false)]
    [InlineData("Microsoft.BclX", true)]
    [InlineData("Microsoft.Extensions.Http", false)]
    [InlineData("Microsoft.Extensions.Hosting", false)]
    [InlineData("Microsoft.JSInterop", false)]
    [InlineData("Microsoft.Net.Http.Headers", false)]
    [InlineData("System.Text.Json", false)]
    [InlineData("Levee.Web", false)]
    [InlineData("Levee.Pages", false)]
    [InlineData("OpenTelemetry", false)]
    [InlineData("OpenTelemetry.Exporter.OpenTelemetryProtocol", false)]
    [InlineData("Stripe.net", true)]
    [InlineData("AWSSDK.S3", true)]
    [InlineData("Markdig", true)]
    [InlineData("StackExchange.Redis", true)]
    [InlineData("Microsoft.AspNetCoreX", true)]
    [InlineData("OpenTelemetryX", true)]
    public async Task A_webs_packages_are_ASP_NET_Core_Levee_Client_and_OpenTelemetry(string package, bool refused)
    {
        var library = await Probe.CompileAsync(new Probe.Settings(""), "public static class Library;", package);

        var output = await Probe.CompileAsync("Web", "public static class Mine;", "App", Levee, library.Reference());

        Assert.Equal(refused, Messages(output, "LEVEE008").Any(m => m.StartsWith($"A Web project may not reference {package}: a web is ASP.NET Core", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_web_that_references_Levee_Testing_is_refused_as_every_role_but_a_tests_is()
    {
        var library = await Probe.CompileAsync(new Probe.Settings(""), "public static class Library;", "Levee.Testing");

        var output = await Probe.CompileAsync("Web", "public static class Mine;", "App", Levee, library.Reference());

        Assert.Contains(Messages(output, "LEVEE002"), m => m.StartsWith("A Web project may not reference Levee.Testing", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Markdig", "Markdig", false)]
    [InlineData("Humanizer.Core", "Humanizer*", false)]
    [InlineData("Markdig", "Humanizer*", true)]
    public async Task A_web_admits_a_pure_library_by_name(string package, string allowed, bool refused)
    {
        var library = await Probe.CompileAsync(new Probe.Settings(""), "public static class Library;", package);

        var output = await Probe.CompileAsync(new Probe.Settings("Web", new Dictionary<string, string> { ["LeveeAllowedReferences"] = allowed }),
            "public static class Mine;", "App", Levee, library.Reference());

        Assert.Equal(refused, output.Ids.Contains("LEVEE008"));
    }

    [Theory]
    [InlineData("Npgsql", true)]
    [InlineData("Microsoft.EntityFrameworkCore*", true)]
    [InlineData("Levee.EntityFrameworkCore", true)]
    [InlineData("Levee.Oxbow", true)]
    [InlineData("Levee.Http", true)]
    [InlineData("Levee.*", true)]
    [InlineData("Oxbow", true)]
    [InlineData("Microsoft.*", true)]
    [InlineData("*", true)]
    [InlineData("Markdig", false)]
    [InlineData("Humanizer*", false)]
    [InlineData("Microsoft.AspNetCore.*", false)]
    public async Task A_webs_allowed_references_admit_nothing_that_reaches_data_a_vendor_or_the_dispatcher(string entry, bool refused)
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Web", new Dictionary<string, string> { ["LeveeAllowedReferences"] = entry }),
            "public static class Mine;", "App", Levee);

        Assert.Equal(refused, Messages(output, "LEVEE008").Any(m => m.Contains($"<LeveeAllowedReferences> admits only pure libraries, and {entry} reaches", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("Polly", true)]
    [InlineData("Polly.Core", true)]
    [InlineData("Pol*", true)]
    [InlineData("*", true)]
    [InlineData("Markdig", false)]
    public async Task A_webs_allowed_references_admit_no_retries_of_their_own(string entry, bool refused)
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Web", new Dictionary<string, string> { ["LeveeAllowedReferences"] = entry }),
            "public static class Mine;", "App", Levee);

        Assert.Equal(refused, Messages(output, "LEVEE008").Any(m => m.Contains($"and {entry} retries HTTP calls", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("Polly")]
    [InlineData("Polly.Core")]
    [InlineData("Polly.Extensions")]
    public async Task A_web_that_references_a_retry_library_is_told_the_client_retries_under_one_key(string package)
    {
        var retries = await Probe.CompileAsync(new Probe.Settings(""), "public static class Retries;", package);

        var web = await Probe.CompileAsync("Web", "public static class Mine;", "App", Levee, retries.Reference());
        var host = await Probe.CompileAsync("Host", "public static class Mine;", "App", Levee, retries.Reference());

        Assert.Contains(Messages(web, "LEVEE008"), m => m.StartsWith($"A Web project may not reference {package}, which retries HTTP calls: the LeveeClient already retries", StringComparison.Ordinal));
        Assert.DoesNotContain("LEVEE008", host.Ids);
    }

    [Fact]
    public async Task A_webs_wall_clock_is_told_a_webs_own_id_and_a_handlers_the_operations_time()
    {
        const string Source = "public static class Ids { public static Guid New() => Guid.CreateVersion7(); public static Guid At() => Guid.CreateVersion7(TimeProvider.System.GetUtcNow()); }";

        var web = await Web(Source);
        var adapter = await Probe.CompileAsync("Adapter", $"using System;\n{Source}", "App", Levee);

        var said = Assert.Single(Messages(web, "LEVEE003"));
        Assert.StartsWith("Guid.CreateVersion7() reads the wall clock in a web. Fix: ", said, StringComparison.Ordinal);
        Assert.Contains("Guid.CreateVersion7(TimeProvider.System.GetUtcNow())", said, StringComparison.Ordinal);
        Assert.DoesNotContain(Messages(adapter, "LEVEE003"), m => m.Contains("in a web", StringComparison.Ordinal));
        Assert.Contains(Messages(adapter, "LEVEE003"), m => m.Contains("OperationContext.Now", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Levee.AspNetCore")]
    [InlineData("Levee.Mcp")]
    public async Task A_web_that_serves_the_catalog_is_a_Host(string package)
    {
        var projection = await Probe.CompileAsync(new Probe.Settings(""), "public static class Projection;", package);

        var web = await Probe.CompileAsync("Web", "public static class Mine;", "App", Levee, projection.Reference());
        var host = await Probe.CompileAsync("Host", "public static class Mine;", "App", Levee, projection.Reference());

        Assert.Contains(Messages(web, "LEVEE002"), m => m.StartsWith($"A Web project may not reference {package}, which projects the catalog through an in-process Dispatcher", StringComparison.Ordinal));
        Assert.DoesNotContain("LEVEE008", web.Ids);
        Assert.DoesNotContain("LEVEE002", host.Ids);
    }

    [Theory]
    [InlineData("Levee.Assistant", false)]
    [InlineData("Levee.Assistants", true)]
    [InlineData("Levee.Assistant.Extra", true)]
    public async Task A_web_may_reference_the_assistant_which_reaches_the_platform_through_its_client_and_nothing_named_like_it(string package, bool refused)
    {
        var assistant = await Probe.CompileAsync(new Probe.Settings(""), "public static class Tools;", package);

        var web = await Probe.CompileAsync("Web", "public static class Mine;", "App", Levee, assistant.Reference());

        Assert.Equal(refused, web.Ids.Contains("LEVEE008"));
        Assert.DoesNotContain("LEVEE002", web.Ids);
    }

    // Data protection's own shape, as ASP.NET Core declares it: a key ring persisted and protected by extensions on its builder.
    private static async Task<MetadataReference> DataProtection() =>
        (await Probe.CompileAsync(new Probe.Settings(""), """
            using System.IO;
            using System.Security.Cryptography.X509Certificates;

            namespace Microsoft.AspNetCore.DataProtection;

            public interface IDataProtectionBuilder;

            public static class DataProtectionBuilderExtensions
            {
                public static IDataProtectionBuilder PersistKeysToFileSystem(this IDataProtectionBuilder builder, DirectoryInfo directory) => builder;

                public static IDataProtectionBuilder ProtectKeysWithCertificate(this IDataProtectionBuilder builder, X509Certificate2 certificate) => builder;

                public static IDataProtectionBuilder UnprotectKeysWithAnyCertificate(this IDataProtectionBuilder builder, params X509Certificate2[] certificates) => builder;
            }
            """, "Microsoft.AspNetCore.DataProtection")).Reference();

    [Fact]
    public async Task A_web_persists_and_protects_data_protections_key_ring()
    {
        var output = await Web("""
            using System.Security.Cryptography.X509Certificates;
            using Microsoft.AspNetCore.DataProtection;

            public static class Keys
            {
                public static IDataProtectionBuilder Ring(IDataProtectionBuilder keys, string password) =>
                    keys.PersistKeysToFileSystem(new DirectoryInfo("/keys"))
                        .ProtectKeysWithCertificate(X509CertificateLoader.LoadPkcs12FromFile("/keys/ring.pfx", password))
                        .UnprotectKeysWithAnyCertificate(X509CertificateLoader.LoadPkcs12FromFile("/keys/before.pfx", password));
            }
            """, await DataProtection());

        Assert.Empty(output.Errors);
    }

    [Theory]
    [InlineData("""keys.PersistKeysToFileSystem(new DirectoryInfo(File.ReadAllText("/keys/where")))""", "File")]
    [InlineData("""Ring(keys, File.ReadAllText("/keys/password"))""", "File")]
    [InlineData("""Ring(keys, new DirectoryInfo("/keys").FullName)""", "DirectoryInfo")]
    [InlineData("""Ring(keys, X509CertificateLoader.LoadPkcs12FromFile("/keys/ring.pfx", null).Subject)""", "X509CertificateLoader.LoadPkcs12FromFile")]
    [InlineData("""keys.UnprotectKeysWithAnyCertificate(X509CertificateLoader.LoadCertificateFromFile(File.ReadAllText("/keys/which")))""", "File")]
    public async Task A_web_does_no_IO_beside_its_key_ring(string call, string io)
    {
        var output = await Web($$"""
            using System.Security.Cryptography.X509Certificates;
            using Microsoft.AspNetCore.DataProtection;

            public static class Keys
            {
                public static object Go(IDataProtectionBuilder keys) => {{call}};

                private static IDataProtectionBuilder Ring(IDataProtectionBuilder keys, string password) =>
                    keys.PersistKeysToFileSystem(new DirectoryInfo("/keys"));
            }
            """, await DataProtection());

        Assert.Contains(Messages(output, "LEVEE012"), m => m.StartsWith($"{io} does I/O of its own in a Web project", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("public static class Calls { public static object Go() => new HttpClient(); }", "new HttpClient")]
    [InlineData("public static class Calls { public static object Go() => new HttpMessageInvoker(new SocketsHttpHandler()); }", "new HttpMessageInvoker")]
    [InlineData("public static class Calls { public static object Go(IHttpClientFactory f) => f.CreateClient(); }", "HttpClientFactoryExtensions.CreateClient")]
    [InlineData("public sealed class Typed(HttpClient http) { public Uri? At => http.BaseAddress; }", "Typed.http, an HttpClient,")]
    [InlineData("public static class Wired { public static void Add(IServiceCollection s, Uri at) => s.AddHttpClient(\"x\", http => http.BaseAddress = at); }", "HttpClient.BaseAddress")]
    [InlineData("public static class Calls { public static string Go() => File.ReadAllText(\"page.md\"); }", "File")]
    [InlineData("public static class Calls { public static object Go() => new StreamReader(\"page.md\"); }", "StreamReader.new")]
    [InlineData("public static class Calls { public static object Go() => new System.Net.Sockets.TcpClient(); }", "TcpClient")]
    [InlineData("public static class Calls { public static void Go() => System.Diagnostics.Process.Start(\"x\"); }", "Process")]
    public async Task A_web_does_no_IO_of_its_own(string source, string io)
    {
        var output = await Web(source);

        Assert.Contains(Messages(output, "LEVEE012"), m => m.StartsWith($"{io} does I/O of its own in a Web project", StringComparison.Ordinal));
        Assert.DoesNotContain("LEVEE023", output.Ids);
    }

    [Fact]
    public async Task A_web_registers_its_client_and_forwards_credentials_through_a_handler()
    {
        var output = await Web("""
            public static class Platform
            {
                public static IServiceCollection AddPlatform(this IServiceCollection services, OperationCatalog catalog, Uri platform)
                {
                    services.AddLeveeClient(catalog, http => http.BaseAddress = platform).AddHttpMessageHandler<ForwardCookie>();
                    return services.AddTransient<ForwardCookie>();
                }
            }

            internal sealed class ForwardCookie : DelegatingHandler
            {
                protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                {
                    request.Headers.Authorization = new("Bearer", Environment.GetEnvironmentVariable("TOKEN"));
                    Console.WriteLine(request.RequestUri);
                    return base.SendAsync(request, cancellationToken);
                }
            }

            public sealed class Page(LeveeClient platform)
            {
                public LeveeClient Platform { get; } = platform;
            }
            """);

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_web_composes_its_own_process()
    {
        var output = await Web("""
            public static class Program
            {
                public static void Compose(IServiceCollection services) => services.AddSingleton(TimeProvider.System);

                public static TimeProvider Started(IServiceProvider services) => services.GetRequiredService<TimeProvider>();
            }
            """);

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_web_reads_no_wall_clock()
    {
        var output = await Web("public static class Clock { public static DateTimeOffset Now => DateTimeOffset.UtcNow; }");

        Assert.Contains("LEVEE003", output.Ids);
    }

    /// <summary>A web holds no dispatcher, so a principal it makes goes nowhere: the platform makes the caller from what it forwards.</summary>
    [Fact]
    public async Task A_web_is_not_held_to_where_a_principal_is_made()
    {
        var output = await Web("public static class Me { public static Principal Who() => new SystemPrincipal(\"web\"); }");

        Assert.DoesNotContain("LEVEE021", output.Ids);
    }
}
