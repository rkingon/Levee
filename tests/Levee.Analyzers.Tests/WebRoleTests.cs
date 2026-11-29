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
    [InlineData("Test", "Web", false)]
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

        Assert.Contains(Messages(output, "LEVEE002"), m => m.Contains("a Client or a Web reaches the application only by sending its operations through the LeveeClient", StringComparison.Ordinal));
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

        Assert.Equal(refused, Messages(output, "LEVEE002").Any(m => m.Contains($"may not reference {package}, which reaches the database or the queue", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("Host")]
    [InlineData("Adapter")]
    public async Task A_process_or_an_adapter_may_reference_the_database(string role)
    {
        var data = await Probe.CompileAsync(new Probe.Settings(""), "public static class Data;", "Npgsql");

        var output = await Probe.CompileAsync(role, "public static class Mine;", "App", Levee, data.Reference());

        Assert.DoesNotContain("LEVEE002", output.Ids);
    }

    [Theory]
    [InlineData("public static class Calls { public static object Go() => new HttpClient(); }", "new HttpClient")]
    [InlineData("public static class Calls { public static object Go() => new HttpMessageInvoker(new SocketsHttpHandler()); }", "new HttpMessageInvoker")]
    [InlineData("public static class Calls { public static object Go(IHttpClientFactory f) => f.CreateClient(); }", "HttpClientFactoryExtensions.CreateClient")]
    [InlineData("public sealed class Typed(HttpClient http) { public Uri? At => http.BaseAddress; }", "Typed.http, a HttpClient,")]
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
