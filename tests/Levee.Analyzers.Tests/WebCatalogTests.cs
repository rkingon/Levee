using System.Globalization;
using System.Net;
using System.Reflection;
using System.Runtime.Loader;
using Levee.Client;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A web's client sends the public operations of every Contracts project the web references, the app's and each module's,
/// through the catalog generated in it (LeveeWebCatalog); typed by one of them where it references others, LEVEE188.
/// </summary>
public sealed class WebCatalogTests
{
    private static readonly MetadataReference Client = MetadataReference.CreateFromFile(typeof(LeveeClient).Assembly.Location);
    private static readonly MetadataReference Factory = MetadataReference.CreateFromFile(typeof(IHttpClientFactory).Assembly.Location);

    /// <summary>A Contracts project's public operation, and one internal to its platform, which no client sees.</summary>
    private static string Declares(string area, string more = "") => $$"""
        using Levee;
        namespace App.{{area}}.Contracts
        {
            [Operation("{{area.ToLowerInvariant()}}.list", "member", Platform = true)]
            public sealed record List{{area}} : IOperation<int>;
            [Operation("{{area.ToLowerInvariant()}}.sign_in", "anyone", Platform = true, Internal = true)]
            public sealed record SignIn{{area}} : IOperation<int>;
            {{more}}
        }
        """;

    private static async Task<(Probe.Output Output, byte[] Image)> Contracts(string area, string more = "")
    {
        var output = await Probe.CompileAsync("Contracts", Declares(area, more), $"App.{area}.Contracts", GeneratorTests.Levee);
        Assert.Empty(output.Errors);
        using var image = new MemoryStream();
        Assert.True(output.Compilation.Emit(image).Success);
        return (output, image.ToArray());
    }

    private static Task<Probe.Output> Web(string source, bool exe = true, params MetadataReference[] contracts) =>
        Probe.CompileAsync(new Probe.Settings("Web", Exe: exe), $$"""
            using System;
            using System.Net.Http;
            using Levee;
            using Levee.Client;
            {{(exe ? "using Levee.Generated;" : "")}}
            using Microsoft.Extensions.DependencyInjection;

            {{source}}
            """, "App.Site", [GeneratorTests.Levee, Client, Factory, GeneratorTests.Di, .. contracts]);

    private const string Registers = """
        public static class Program
        {
            public static void Main() { }

            public static void Compose(IServiceCollection services, Uri platform) =>
                services.AddLeveeClient(LeveeWebCatalog.Catalog, http => http.BaseAddress = platform);
        }
        """;

    [Fact]
    public async Task A_webs_client_sends_the_apps_operations_and_a_modules()
    {
        var notes = await Contracts("Notes");
        // A module's metadata may name a type only its own assembly sees: the web composes its catalog, never rewrites it.
        var sso = await Contracts("Sso", """
            [OperationMetadata] public sealed class TaggedAttribute(System.Type kind) : System.Attribute { public System.Type Kind { get; } = kind; }
            internal sealed class Marker;
            [Operation("sso.configure", "owner", Platform = true)] [Tagged(typeof(Marker))]
            public sealed record ConfigureSso(string Domain) : IOperation<int>;
            """);

        var web = await Web(Registers, exe: true, notes.Output.Reference(), sso.Output.Reference());

        Assert.Empty(web.Errors);
        using var image = new MemoryStream();
        Assert.True(web.Compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var loaded = new Images(new() { ["App.Notes.Contracts"] = notes.Image, ["App.Sso.Contracts"] = sso.Image });
        try
        {
            var site = loaded.LoadFromStream(new MemoryStream(image.ToArray()));
            var catalog = (OperationCatalog)site.GetType("Levee.Generated.LeveeWebCatalog", throwOnError: true)!.GetProperty("Catalog")!.GetValue(null)!;
            Assert.Equal(["notes.list", "sso.configure", "sso.list"], catalog.All.Select(o => o.Name));

            var sent = new List<string>();
            using var http = new HttpClient(new Answers(sent)) { BaseAddress = new Uri("http://platform") };
            var configure = Activator.CreateInstance(loaded.LoadFromAssemblyName(new AssemblyName("App.Sso.Contracts")).GetType("App.Sso.Contracts.ConfigureSso", throwOnError: true)!, "acme.example")!;
            var result = await new LeveeClient(http, catalog).SendAsync((IOperation<int>)configure, TestContext.Current.CancellationToken);

            Assert.True(result.IsSuccess, result.IsSuccess ? null : result.Error.Message);
            Assert.Equal(["/ops/sso.configure"], sent);
        }
        finally
        {
            loaded.Unload();
        }
    }

    [Fact]
    public async Task A_type_of_the_apps_named_like_the_catalog_isnt_taken_for_it()
    {
        var notes = await Contracts("Notes", """
            namespace Other
            {
                [System.CodeDom.Compiler.GeneratedCode("Levee", "0.0.1")]
                public static class LeveeCatalog { public static OperationCatalog Catalog => global::App.Notes.Contracts.LeveeCatalog.Catalog; }
            }
            """);
        var sso = await Contracts("Sso");

        var web = await Web(Registers + """

            public static class Elsewhere
            {
                public static void Compose(IServiceCollection services) => services.AddLeveeClient(App.Notes.Contracts.Other.LeveeCatalog.Catalog, http => { });
            }
            """, exe: true, notes.Output.Reference(), sso.Output.Reference());

        Assert.Empty(web.Errors);
        var generated = web.Generated("Levee.WebCatalog.g.cs");
        Assert.Contains("global::App.Notes.Contracts.LeveeCatalog.Catalog.All", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("Other.LeveeCatalog", generated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("services.AddLeveeClient(App.Notes.Contracts.LeveeCatalog.Catalog, http => http.BaseAddress = platform)", true)]
    [InlineData("services.AddLeveeClient(App.Notes.Contracts.LeveeCatalog.Catalog, http => http.BaseAddress = platform)", false)]
    [InlineData("services.AddSingleton(new LeveeClient(new HttpClient(), App.Sso.Contracts.LeveeCatalog.Catalog))", true)]
    public async Task A_client_typed_by_one_catalog_of_several_is_refused(string registration, bool exe)
    {
        var notes = await Contracts("Notes");
        var sso = await Contracts("Sso");

        var web = await Web($$"""
            public static class Program
            {
                public static void Main() { }

                public static void Compose(IServiceCollection services, Uri platform) => {{registration}};
            }
            """, exe, notes.Output.Reference(), sso.Output.Reference());

        var refused = Assert.Single(web.Errors, d => d.Id == "LEVEE188");
        var message = refused.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(exe ? "types this web's client by" : "in a shared Web project", message, StringComparison.Ordinal);
        Assert.Contains(exe ? "Fix: write LeveeWebCatalog.Catalog in its place (using Levee.Generated;)" : "Fix: take the catalog as a parameter of the method that registers the client",
            message, StringComparison.Ordinal);
        Assert.Contains("App.Notes.Contracts", message, StringComparison.Ordinal);
        Assert.Contains("App.Sso.Contracts", message, StringComparison.Ordinal);
        Assert.StartsWith(registration.Contains("Sso", StringComparison.Ordinal) ? "App.Sso" : "App.Notes", refused.Location.SourceTree!.ToString()[refused.Location.SourceSpan.Start..], StringComparison.Ordinal);
    }

    [Theory]
    // Every send resolves: the web references one catalog.
    [InlineData("services.AddLeveeClient(App.Notes.Contracts.LeveeCatalog.Catalog, http => http.BaseAddress = platform);", false)]
    // A catalog read for what it lists types no client.
    [InlineData("_ = App.Notes.Contracts.LeveeCatalog.Catalog.All.Count;", true)]
    [InlineData("services.AddLeveeClient(LeveeWebCatalog.Catalog, http => http.BaseAddress = platform);", true)]
    public async Task A_client_that_sends_everything_the_web_references_is_not(string statement, bool module)
    {
        var notes = await Contracts("Notes");
        MetadataReference[] references = module ? [notes.Output.Reference(), (await Contracts("Sso")).Output.Reference()] : [notes.Output.Reference()];

        var web = await Web($$"""
            public static class Program
            {
                public static void Main() { }

                public static void Compose(IServiceCollection services, Uri platform) { {{statement}} }
            }
            """, exe: true, references);

        Assert.Empty(web.Errors);
    }

    [Fact]
    public async Task A_modules_public_job_whose_discard_is_its_platforms_own_is_sent_as_any_other()
    {
        var notes = await Contracts("Notes");
        // Its discard is internal, so no client's catalog holds it: the platform's does, and runs it as the job ends.
        var sso = await Contracts("Sso", """
            [Operation("sso.sync", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record SyncSso(string Tenant) : IOperation<Unit>, IScopedOperation, IDiscardedAs<RecordSyncFailed>
            {
                string IScopedOperation.ScopeKey => Tenant;
                public RecordSyncFailed Discarded(JobDiscarded discarded) => new(Tenant, discarded.ErrorCode);
            }
            [Operation("sso.record_sync_failed", "member", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record RecordSyncFailed(string Tenant, string Code) : IOperation<Unit>, IScopedOperation
            {
                string IScopedOperation.ScopeKey => Tenant;
            }
            """);

        var web = await Web(Registers, exe: true, notes.Output.Reference(), sso.Output.Reference());

        Assert.Empty(web.Errors);
        using var image = new MemoryStream();
        Assert.True(web.Compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var loaded = new Images(new() { ["App.Notes.Contracts"] = notes.Image, ["App.Sso.Contracts"] = sso.Image });
        try
        {
            var catalog = (OperationCatalog)loaded.LoadFromStream(new MemoryStream(image.ToArray()))
                .GetType("Levee.Generated.LeveeWebCatalog", throwOnError: true)!.GetProperty("Catalog")!.GetValue(null)!;
            Assert.Equal(["notes.list", "sso.list", "sso.sync"], catalog.All.Select(o => o.Name));
        }
        finally
        {
            loaded.Unload();
        }
    }

    [Fact]
    public async Task A_module_referenced_through_an_alias_alone_is_named_through_it()
    {
        var notes = await Contracts("Notes");
        var sso = await Contracts("Sso");

        var web = await Web(Registers, exe: true, notes.Output.Reference(), sso.Output.Reference().WithAliases(["Sso"]));

        Assert.Empty(web.Errors);
        Assert.Contains("Sso::App.Sso.Contracts.LeveeCatalog.Catalog.All", web.Generated("Levee.WebCatalog.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_web_that_references_no_contracts_sends_nothing()
    {
        var web = await Web("""
            public static class Program
            {
                public static void Main() { }

                public static int Count => LeveeWebCatalog.Catalog.All.Count;
            }
            """);

        Assert.Empty(web.Errors);
        Assert.Contains("global::System.Array.Empty<global::Levee.OperationDescriptor>()", web.Generated("Levee.WebCatalog.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_shared_web_project_registers_the_catalog_each_web_passes_and_has_none_of_its_own()
    {
        var notes = await Contracts("Notes");
        var sso = await Contracts("Sso");
        var shared = await Probe.CompileAsync(new Probe.Settings("Web"), """
            using System;
            using Levee;
            using Levee.Client;
            using Microsoft.Extensions.DependencyInjection;

            namespace App.Web;

            public static class Platform
            {
                public static IHttpClientBuilder AddPlatform(this IServiceCollection services, OperationCatalog catalog, Uri platform) =>
                    services.AddLeveeClient(catalog, http => http.BaseAddress = platform);
            }
            """, "App.Web", GeneratorTests.Levee, Client, Factory, GeneratorTests.Di, notes.Output.Reference(), sso.Output.Reference());

        Assert.Empty(shared.Errors);
        Assert.DoesNotContain(shared.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.WebCatalog.g.cs", StringComparison.Ordinal));
        var web = await Web("""
            using App.Web;

            public static class Program
            {
                public static void Main() { }

                public static void Compose(IServiceCollection services, Uri platform) => services.AddPlatform(LeveeWebCatalog.Catalog, platform);
            }
            """, exe: true, notes.Output.Reference(), sso.Output.Reference(), shared.Reference());
        Assert.Empty(web.Errors);
    }

    [Fact]
    public async Task An_operation_two_catalogs_name_is_refused_in_the_web_not_as_it_starts()
    {
        var notes = await Contracts("Notes");
        var sso = await Contracts("Sso", """[Operation("notes.list", "member", Platform = true)] public sealed record ListOthers : IOperation<int>;""");

        var web = await Web(Registers, exe: true, notes.Output.Reference(), sso.Output.Reference());

        var refused = Assert.Single(web.Errors);
        Assert.Equal("LEVEE103", refused.Id);
        Assert.Contains("App.Sso.Contracts.ListOthers in App.Sso.Contracts", refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    /// <summary>The referenced Contracts as the build left them, beside the web; Levee's own from the test's.</summary>
    private sealed class Images(Dictionary<string, byte[]> images) : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name) =>
            name.Name is { } known && images.TryGetValue(known, out var image) ? LoadFromStream(new MemoryStream(image)) : null;
    }

    private sealed class Answers(List<string> sent) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            sent.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("1", System.Text.Encoding.UTF8, "application/json") });
        }
    }
}
