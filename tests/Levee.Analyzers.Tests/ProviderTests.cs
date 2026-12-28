using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>A vendor is reached by an adapter, behind a port, and only through its typed provider client.</summary>
public sealed class ProviderTests
{
    private static readonly MetadataReference Levee = MetadataReference.CreateFromFile(typeof(IOperation).Assembly.Location);
    private static readonly MetadataReference Http = MetadataReference.CreateFromFile(typeof(Levee.Http.ProviderClient<>).Assembly.Location);
    private static readonly MetadataReference Factory = MetadataReference.CreateFromFile(typeof(System.Net.Http.IHttpClientFactory).Assembly.Location);
    private static readonly MetadataReference Di =
        MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly.Location);

    private static Task<Probe.Output> Compile(string role, string source, params MetadataReference[] more) =>
        Probe.CompileAsync(role, $$"""
            using System;
            using System.Net;
            using System.Net.Http;
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            using Levee.Http;

            public sealed record Quote(string Part);

            [Provider("vendor", Dev = DevUses.Sandbox)]
            public sealed class Vendor(ProviderClient<Vendor> vendor)
            {
                [ProviderAction("lookup", Acts.Reads)]
                public Task<Result<Quote>> LookupAsync(CancellationToken ct) => vendor.SendAsync<Quote>(ProviderRequest.Get("q"), ct);
            }

            {{source}}
            """, "App", [Levee, Http, Factory, Di, .. more]);

    private static IEnumerable<string> Raw(Probe.Output output) =>
        output.Errors.Where(d => d.Id == "LEVEE023").Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture));

    [Theory]
    [InlineData("Kernel", true)]
    [InlineData("Contracts", true)]
    [InlineData("Domain", true)]
    [InlineData("Application", true)]
    [InlineData("Client", true)]
    [InlineData("Web", true)]
    [InlineData("Projection", true)]
    [InlineData("Adapter", false)]
    [InlineData("Infrastructure", false)]
    [InlineData("Composition", false)]
    [InlineData("Host", false)]
    [InlineData("TestSupport", false)]
    public async Task Only_what_reaches_a_vendor_or_composes_what_does_references_the_provider_client(string role, bool refused)
    {
        var output = await Probe.CompileAsync(role, "public static class Mine;", "App", Levee, Http);

        var reference = output.Errors.Where(d => d.Id == "LEVEE002").Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(refused, reference.Any(m => m.Contains("Levee.Http", StringComparison.Ordinal)));
    }

    // A library named as the package is: what the rule reads is the reference's name.
    private static readonly MetadataReference Testing = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Levee.Testing",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("namespace Levee.Testing { public static class AdapterOperation; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
        .ToMetadataReference();

    [Theory]
    [InlineData("Kernel", true)]
    [InlineData("Application", true)]
    [InlineData("Adapter", true)]
    [InlineData("Infrastructure", true)]
    [InlineData("Composition", true)]
    [InlineData("Host", true)]
    [InlineData("Tool", true)]
    [InlineData("PipelineTest", false)]
    [InlineData("TestSupport", false)]
    public async Task Only_a_test_references_Levee_Testing(string role, bool refused)
    {
        var output = await Probe.CompileAsync(role, "public static class Mine;", "App", Levee, Testing);

        var reference = output.Errors.Where(d => d.Id == "LEVEE002").Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(refused, reference.Any(m => m.Contains("may not reference Levee.Testing", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("public static class Calls { public static object Go() => new HttpClient(); }", "new HttpClient")]
    [InlineData("public static class Calls { public static object Go() => new HttpMessageInvoker(new SocketsHttpHandler()); }", "new HttpMessageInvoker")]
    [InlineData("public static class Calls { public static object Go(IHttpClientFactory f) => f.CreateClient(\"x\"); }", "IHttpClientFactory.CreateClient")]
    [InlineData("public static class Calls { public static object Go(IHttpClientFactory f) => f.CreateClient(); }", "HttpClientFactoryExtensions.CreateClient")]
    [InlineData("public static class Calls { public static Func<string, HttpClient> Go(IHttpClientFactory f) => f.CreateClient; }", "IHttpClientFactory.CreateClient")]
    [InlineData("public static class Calls { public static object Go(IHttpMessageHandlerFactory f) => f.CreateHandler(\"x\"); }", "IHttpMessageHandlerFactory.CreateHandler")]
    [InlineData("#pragma warning disable SYSLIB0014\npublic static class Calls { public static object Go() => new WebClient(); }", "new WebClient")]
    [InlineData("#pragma warning disable SYSLIB0014\npublic static class Calls { public static object Go() => WebRequest.Create(\"https://x\"); }", "WebRequest.Create")]
    [InlineData("public sealed class Typed(HttpClient http) { public Uri? At => http.BaseAddress; }", "Typed.http, an HttpClient,")]
    [InlineData("public sealed class Kept { private readonly Lazy<HttpClient> _http = new(() => null!); public object Http => _http; }", "Kept._http, an HttpClient,")]
    [InlineData("public sealed class Handed { public HttpClient? Http { get; init; } }", "Handed.Http, an HttpClient,")]
    [InlineData("public sealed class Maker(IHttpClientFactory clients) { public object Clients => clients; }", "Maker.clients, an IHttpClientFactory,")]
    [InlineData("public static class Calls { public static object Go(HttpClient http) => http; }", "Calls.http, an HttpClient,")]
    [InlineData("public static class Calls { public static object Go(Func<HttpClient> make) => make; }", "Calls.make, an HttpClient,")]
    [InlineData("public static class Calls { public static object Go(object held) => ((HttpClient)held).GetAsync(\"x\"); }", "HttpClient.GetAsync")]
    [InlineData("public static class Calls { public static object Go(object held) => ((HttpMessageInvoker)held).SendAsync(new HttpRequestMessage(), default); }", "HttpMessageInvoker.SendAsync")]
    [InlineData("public static class Calls { public static object Go(object held) => System.Net.Http.Json.HttpClientJsonExtensions.GetFromJsonAsync<Quote>((HttpClient)held, \"x\"); }", "HttpClientJsonExtensions.GetFromJsonAsync")]
    [InlineData("#pragma warning disable SYSLIB0014\npublic sealed class Legacy(WebClient web) { public Task<string> Go() => web.DownloadStringTaskAsync(\"https://x\"); }", "Legacy.web, a WebClient,")]
    [InlineData("#pragma warning disable SYSLIB0014\npublic sealed class Legacy(WebClient web) { public Task<string> Go() => web.DownloadStringTaskAsync(\"https://x\"); }", "WebClient.DownloadStringTaskAsync")]
    [InlineData("public static class Calls { public static object Go(IServiceProvider s) => Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<HttpClient>(s); }", "ServiceProviderServiceExtensions.GetRequiredService")]
    [InlineData("public interface IClients { HttpClient Make(); }", "IClients.Make, an HttpClient,")]
    [InlineData("public static class Calls { public static Func<HttpClient, Uri?> Go() => c => c.BaseAddress; }", "HttpClient.BaseAddress")]
    [InlineData("""
        public static class Registration
        {
            public static void Add(Microsoft.Extensions.DependencyInjection.IServiceCollection services) =>
                LeveeProviderServiceCollectionExtensions.AddLeveeProvider<Vendor>(services, http => http.CancelPendingRequests());
        }
        """, "HttpClient.CancelPendingRequests")]
    public async Task An_adapter_sends_no_http_around_a_typed_provider_client(string source, string named)
    {
        foreach (var role in new[] { "Adapter", "Infrastructure" })
        {
            var output = await Compile(role, source);

            Assert.Contains(Raw(output), m => m.StartsWith(named, StringComparison.Ordinal) && m.Contains($"in an {role} project", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("Composition")]
    [InlineData("Host")]
    [InlineData("PipelineTest")]
    public async Task What_composes_may_hold_a_client_of_its_own(string role)
    {
        var output = await Compile(role, "public sealed class Typed(HttpClient http) { public object Go() => new HttpClient(); public Uri? At => http.BaseAddress; }");

        Assert.Empty(Raw(output));
    }

    [Fact]
    public async Task A_provider_registered_with_a_delegate_that_sets_its_address_holds_no_client()
    {
        var output = await Compile("Adapter", """
            public static class Registration
            {
                public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddVendor(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                {
                    LeveeProviderServiceCollectionExtensions.AddLeveeProvider<Vendor>(services, http => http.BaseAddress = new Uri("https://vendor.test/"));
                    return services;
                }

                public static void Configure(Action<HttpClient> configure) => configure(null!);
            }
            """);

        Assert.Empty(Raw(output));
    }

    [Fact]
    public async Task An_adapter_takes_its_typed_client_and_its_registration_authenticates_with_a_handler()
    {
        var output = await Compile("Adapter", """
            public sealed class Lookups(Vendor vendor)
            {
                public Task<Result<Quote>> FindAsync(CancellationToken ct) => vendor.LookupAsync(ct);
            }

            public sealed class Auth : DelegatingHandler
            {
                protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                {
                    request.Headers.Authorization = new("Bearer", "key");
                    return base.SendAsync(request, cancellationToken);
                }
            }

            public static class Primary { public static HttpMessageHandler Make() => new SocketsHttpHandler(); }
            """);

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_typed_client_sends_from_its_actions_wherever_in_them()
    {
        var output = await Compile("Adapter", """
            [Provider("other", Dev = DevUses.Sandbox)]
            public sealed class Other(ProviderClient<Other> other)
            {
                [ProviderAction("later", Acts.Reads)]
                public Task<Result<Quote>> LaterAsync(CancellationToken ct)
                {
                    Task<Result<Quote>> Send() => other.SendAsync<Quote>(ProviderRequest.Get("q"), ct);
                    return Send();
                }

                [ProviderAction("read", Acts.Reads)]
                public Task<Result<Quote>> ReadAsync(CancellationToken ct) =>
                    other.SendAsync(ProviderRequest.Get("q"), reply => reply.Status == HttpStatusCode.OK ? reply.Read<Quote>() : reply.Unexpected(), ct);
            }
            """);

        Assert.Empty(output.Errors);
    }

    [Theory]
    [InlineData("""
        [Provider("other", Dev = DevUses.Sandbox)]
        public sealed class Other(ProviderClient<Other> other)
        {
            public Task<Result<Quote>> PlainAsync(CancellationToken ct) => other.SendAsync<Quote>(ProviderRequest.Get("q"), ct);
        }
        """, "Other.PlainAsync sends through ProviderClient<Other>")]
    [InlineData("""
        [Provider("other", Dev = DevUses.Sandbox)]
        public sealed class Other(ProviderClient<Other> other)
        {
            [ProviderAction("pretend", Acts.Reads)]
            public Task<Result<Quote>> PretendAsync(CancellationToken ct) => other.SendAsync<Quote>(ProviderRequest.Get("q"), ct, action: "LookupAsync");
        }
        """, "Other.PretendAsync, naming its action by hand,")]
    [InlineData("""
        public sealed class Around(ProviderClient<Vendor> vendor)
        {
            public Task<Result<Quote>> GoAsync(CancellationToken ct) => vendor.SendAsync<Quote>(ProviderRequest.Get("q"), ct);
        }
        """, "Around.GoAsync sends through ProviderClient<Vendor>")]
    [InlineData("""
        public sealed class Around(ProviderClient<Vendor> vendor)
        {
            public Func<ProviderRequest, CancellationToken, string, Task<Result<Quote>>> Send => vendor.SendAsync<Quote>;
        }
        """, "Around.get_Send, naming its action by hand,")]
    [InlineData("""
        public static class Helper
        {
            public static Task<Result<Quote>> ChargeAsync<T>(ProviderClient<T> client, CancellationToken ct) where T : class =>
                client.SendAsync<Quote>(ProviderRequest.Post("charges", new Quote("p")), ct, action: "LookupAsync");
        }
        """, "Helper.ChargeAsync, naming its action by hand, sends through ProviderClient<T>")]
    [InlineData("""
        public static class Helper
        {
            public static Task<Result<Quote>> ChargeAsync<T>(ProviderClient<T> client, CancellationToken ct) where T : class =>
                client.SendAsync<Quote>(ProviderRequest.Post("charges", new Quote("p")), ct);
        }
        """, "Helper.ChargeAsync sends through ProviderClient<T>")]
    [InlineData("""
        public abstract class Shared<TSelf>(ProviderClient<TSelf> client) where TSelf : class
        {
            [ProviderAction("lookup", Acts.Reads)]
            public Task<Result<Quote>> LookupAsync(CancellationToken ct) => client.SendAsync<Quote>(ProviderRequest.Get("q"), ct);
        }
        """, "Shared.LookupAsync sends through ProviderClient<TSelf>")]
    public async Task A_send_outside_one_of_its_clients_actions_is_refused_wherever_it_is(string source, string named)
    {
        foreach (var role in new[] { "Adapter", "Infrastructure", "Composition" })
        {
            var output = await Compile(role, source);

            Assert.Contains(Raw(output), m => m.StartsWith(named, StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("public sealed record Form(System.Collections.Generic.IReadOnlyList<string> Scopes);", "Form is sent as a vendor's form, and its member Scopes is System.Collections.Generic.IReadOnlyList<string>, which isn't one value")]
    [InlineData("public sealed record Inner(string Id); public sealed record Form(Inner Client);", "Form is sent as a vendor's form, and its member Client is Inner, which isn't one value")]
    [InlineData("public sealed record Form(string Id) { [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))] public object? Extra { get; init; } }", "Form is sent as a vendor's form, and its member Extra is object?, which isn't one value")]
    public async Task A_vendors_form_is_a_record_whose_every_member_is_one_value(string types, string named)
    {
        var output = await Compile("Adapter", $$"""
            {{types}}

            [Provider("other", Dev = DevUses.Sandbox)]
            public sealed class Other(ProviderClient<Other> other)
            {
                [ProviderAction("token", Acts.Reads)]
                public Task<Result<Unit>> TokenAsync(Form form, CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.PostForm("token", form), ct);
            }
            """);

        Assert.Contains(Raw(output), m => m.StartsWith(named, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("HttpStatusCode.Forbidden => Error.Unavailable(\"acme.refused\", \"Acme refused our key.\"),")]
    [InlineData("HttpStatusCode.UnprocessableEntity => Error.Of(ErrorKind.Unavailable, \"acme.unserved\", \"Acme can't serve that.\"),")]
    public async Task A_read_that_answers_a_vendors_refusal_as_transient_is_refused(string arm)
    {
        var output = await Compile("Adapter", $$"""
            [Provider("other", Dev = DevUses.Sandbox)]
            public sealed class Other(ProviderClient<Other> other)
            {
                [ProviderAction("quote", Acts.Reads, Billed = true)]
                public Task<Result<Quote>> QuoteAsync(CancellationToken ct) =>
                    other.SendAsync(ProviderRequest.Get("q"), reply => reply.Status switch
                    {
                        HttpStatusCode.OK => reply.Read<Quote>(),
                        {{arm}}
                        _ => reply.Unexpected(),
                    }, ct);
            }
            """);

        Assert.Contains(Raw(output), m => m.StartsWith("Other.QuoteAsync's read answers Error.Unavailable", StringComparison.Ordinal));
    }

    /// <summary>A read is whatever takes the reply, however it's handed over: a lambda kept in a local, a method group, a helper.</summary>
    [Theory]
    [InlineData("""
        public Task<Result<Quote>> QuoteAsync(CancellationToken ct)
        {
            Func<ProviderReply, Result<Quote>> read = reply => reply.Status == HttpStatusCode.Forbidden ? Error.Unavailable("acme.refused", "Refused.") : reply.Read<Quote>();
            return other.SendAsync(ProviderRequest.Get("q"), read, ct);
        }
        """, "Other.QuoteAsync")]
    [InlineData("""
        public Task<Result<Quote>> QuoteAsync(CancellationToken ct) => other.SendAsync(ProviderRequest.Get("q"), Read, ct);

        private static Result<Quote> Read(ProviderReply reply) => reply.Status == HttpStatusCode.Forbidden ? Error.Unavailable("acme.refused", "Refused.") : reply.Read<Quote>();
        """, "Other.Read")]
    [InlineData("""
        public Task<Result<Quote>> QuoteAsync(CancellationToken ct)
        {
            Result<Quote> Read(ProviderReply reply) => reply.Status == HttpStatusCode.Forbidden ? Error.Unavailable("acme.refused", "Refused.") : reply.Read<Quote>();
            return other.SendAsync(ProviderRequest.Get("q"), Read, ct);
        }
        """, "Other.QuoteAsync")]
    public async Task A_read_handed_over_as_a_local_or_a_method_group_is_held_the_same(string action, string named)
    {
        var output = await Compile("Adapter", $$"""
            [Provider("other", Dev = DevUses.Sandbox)]
            public sealed class Other(ProviderClient<Other> other)
            {
                [ProviderAction("quote", Acts.Reads, Billed = true)]
                {{action}}
            }
            """);

        Assert.Contains(Raw(output), m => m.StartsWith($"{named}'s read answers Error.Unavailable", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_read_that_answers_the_wait_the_vendor_names_or_a_refusal_for_good_and_an_adapter_unavailable_outside_it_are_held()
    {
        var output = await Compile("Adapter", """
            [Provider("other", Dev = DevUses.Sandbox)]
            public sealed class Other(ProviderClient<Other> other)
            {
                [ProviderAction("quote", Acts.Reads, Billed = true)]
                public Task<Result<Quote>> QuoteAsync(CancellationToken ct) =>
                    other.SendAsync(ProviderRequest.Get("q"), reply => reply.Status switch
                    {
                        HttpStatusCode.OK => reply.Read<Quote>(),
                        HttpStatusCode.Accepted => Error.Unavailable("acme.pending", "Acme is still pricing it.", TimeSpan.FromSeconds(5)),
                        HttpStatusCode.UnprocessableEntity => Error.Validation("acme.unserved", "Acme can't price that."),
                        HttpStatusCode.Forbidden => reply.CredentialRefused("Acme refused our key"),
                        _ => reply.Unexpected(),
                    }, ct);
            }

            public static class Routes
            {
                public static Error None() => Error.Unavailable("acme.unconfigured", "No connection serves this yet.");
            }
            """);

        Assert.DoesNotContain(Raw(output), m => m.Contains("'s read answers Error.Unavailable", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""
        [ProviderAction("raw", Acts.Reads)]
        public Task<Result<System.Text.Json.JsonElement>> RawAsync(CancellationToken ct) => other.SendAsync<System.Text.Json.JsonElement>(ProviderRequest.Get("q"), ct);
        """, "ProviderClient.SendAsync takes System.Text.Json.JsonElement as a vendor's body, and System.Text.Json.JsonElement isn't a record class of the vendor's")]
    [InlineData("""
        [ProviderAction("text", Acts.Reads)]
        public Task<Result<string>> TextAsync(CancellationToken ct) => other.SendAsync(ProviderRequest.Get("q"), reply => reply.Read<string>(), ct);
        """, "ProviderReply.Read takes string as a vendor's body, and string isn't a record class of the vendor's")]
    [InlineData("""
        [ProviderAction("note", Acts.Reads)]
        public Task<Result<Unit>> NoteAsync(CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Post("notes", "hello"), ct);
        """, "ProviderRequest.Post takes string as a vendor's body")]
    [InlineData("""
        [ProviderAction("many", Acts.Reads)]
        public Task<Result<Unit>> ManyAsync(CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Put("notes", new System.Collections.Generic.List<Quote>()), ct);
        """, "ProviderRequest.Put takes System.Collections.Generic.List<Quote> as a vendor's body")]
    [InlineData("""
        [ProviderAction("unhook", Acts.Idempotently)]
        public Task<Result<Unit>> UnhookAsync(CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Delete("hooks", new Bag()), ct);
        """, "ProviderRequest.Delete takes Bag as a vendor's body, and Bag isn't a record class of the vendor's")]
    [InlineData("""
        [ProviderAction("unhook", Acts.Idempotently)]
        public Task<Result<Unit>> UnhookAsync(TenantEndpoint endpoint, CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Delete(endpoint, "hook-1"), ct);
        """, "ProviderRequest.Delete takes string as a vendor's body")]
    [InlineData("""
        [ProviderAction("bag", Acts.Reads)]
        public Task<Result<Bag>> BagAsync(CancellationToken ct) => other.SendAsync<Bag>(ProviderRequest.Get("q"), ct);
        """, "ProviderClient.SendAsync takes Bag as a vendor's body, and Bag isn't a record class of the vendor's")]
    [InlineData("""
        [ProviderAction("point", Acts.Reads)]
        public Task<Result<Point>> PointAsync(CancellationToken ct) => other.SendAsync(ProviderRequest.Get("q"), reply => reply.Read<Point>(), ct);
        """, "ProviderReply.Read takes Point as a vendor's body, and Point isn't a record class of the vendor's")]
    [InlineData("""
        [ProviderAction("parts", Acts.Reads)]
        public Task<Result<Parts>> PartsAsync(CancellationToken ct) => other.SendAsync<Parts>(ProviderRequest.Get("q"), ct);
        """, "ProviderClient.SendAsync takes Parts as a vendor's body, and Parts isn't a record class of the vendor's written as an object")]
    [InlineData("""
        [ProviderAction("coded", Acts.Reads)]
        public Task<Result<Coded>> CodedAsync(CancellationToken ct) => other.SendAsync<Coded>(ProviderRequest.Get("q"), ct);
        """, "ProviderClient.SendAsync takes Coded as a vendor's body, and Coded isn't a record class of the vendor's written as an object")]
    [InlineData("""
        [ProviderAction("upload", Acts.Idempotently)]
        public Task<Result<Unit>> UploadAsync(byte[] bytes, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Put("files/1", ProviderContent.Related(ProviderPart.Json(new Bag()), ProviderPart.Bytes("image/png", bytes))), ct);
        """, "ProviderPart.Json takes Bag as a vendor's body, and Bag isn't a record class of the vendor's")]
    public async Task A_vendors_body_is_a_record_class_of_its_own(string action, string named)
    {
        foreach (var role in new[] { "Adapter", "Infrastructure", "Composition" })
        {
            var output = await Compile(role, $$"""
                public sealed class Bag { public string? Part { get; set; } }

                public readonly record struct Point(int X, int Y);

                public sealed record Parts(string First) : System.Collections.Generic.IEnumerable<string>
                {
                    public System.Collections.Generic.IEnumerator<string> GetEnumerator() => throw new NotSupportedException();
                    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
                }

                [System.Text.Json.Serialization.JsonConverter(typeof(CodedConverter))]
                public sealed record Coded(string Value);

                public sealed class CodedConverter : System.Text.Json.Serialization.JsonConverter<Coded>
                {
                    public override Coded Read(ref System.Text.Json.Utf8JsonReader reader, Type type, System.Text.Json.JsonSerializerOptions options) => new(reader.GetString()!);
                    public override void Write(System.Text.Json.Utf8JsonWriter writer, Coded value, System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
                }

                [Provider("other", Dev = DevUses.Sandbox)]
                public sealed class Other(ProviderClient<Other> other)
                {
                    {{action}}
                }
                """);

            Assert.Contains(Raw(output), m => m.StartsWith(named, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_documents_bytes_beside_a_vendors_record_are_its_body()
    {
        var output = await Compile("Adapter", """
            public sealed record FileMeta(string Name);

            [Provider("other", Dev = DevUses.Sandbox)]
            public sealed class Other(ProviderClient<Other> other)
            {
                [ProviderAction("upload", Acts.Idempotently)]
                public Task<Result<Unit>> UploadAsync(byte[] bytes, CancellationToken ct) =>
                    other.SendAsync<Unit>(ProviderRequest.Put("files/1", ProviderContent.Related(ProviderPart.Json(new FileMeta("a.png")), ProviderPart.Bytes("image/png", bytes))), ct);

                [ProviderAction("scan", Acts.Idempotently)]
                public Task<Result<Unit>> ScanAsync(byte[] bytes, CancellationToken ct) =>
                    other.SendAsync<Unit>(ProviderRequest.Put("scans/1", ProviderContent.Bytes("application/pdf", bytes)), ct);
            }
            """);

        Assert.DoesNotContain(Raw(output), m => m.Contains("as a vendor's body", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_delete_carries_a_vendors_record_or_a_document_or_nothing()
    {
        var output = await Compile("Adapter", """
            public sealed record Unhook(string Id);

            [Provider("other", Dev = DevUses.Sandbox)]
            public sealed class Other(ProviderClient<Other> other)
            {
                [ProviderAction("unhook", Acts.Idempotently)]
                public Task<Result<Unit>> UnhookAsync(CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Delete("hooks", new Unhook("h-1")), ct);

                [ProviderAction("unhook.tenant", Acts.Idempotently)]
                public Task<Result<Unit>> UnhookTenantAsync(TenantEndpoint endpoint, CancellationToken ct) =>
                    other.SendAsync<Unit>(ProviderRequest.Delete(endpoint, new Unhook("h-1")), ct);

                [ProviderAction("unhook.bytes", Acts.Idempotently)]
                public Task<Result<Unit>> UnhookBytesAsync(byte[] bytes, CancellationToken ct) =>
                    other.SendAsync<Unit>(ProviderRequest.Delete("hooks", ProviderContent.Bytes("application/xml", bytes)), ct);

                [ProviderAction("remove", Acts.Idempotently)]
                public Task<Result<Unit>> RemoveAsync(CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Delete("hooks/h-1"), ct);
            }
            """);

        Assert.DoesNotContain(Raw(output), m => m.Contains("as a vendor's body", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("other.SendAsync<Unit>(ProviderRequest.Delete(\"hooks/h-1\"), ct)")]
    [InlineData("other.SendAsync<Unit>(ProviderRequest.Delete(\"hooks\", new Unhook(\"h-1\")).WithHeader(\"a\", \"b\"), ct)")]
    [InlineData("other.SendAsync<Unit>(ProviderRequest.Delete(endpoint), ct)")]
    [InlineData("Kept(endpoint, ct); Task<Result<Unit>> Kept(TenantEndpoint to, CancellationToken t) { var request = ProviderRequest.Delete(to); return other.SendAsync<Unit>(request, t); }")]
    public async Task A_delete_declared_a_read_is_refused_and_one_that_acts_is_not(string send)
    {
        const string Refused = "Other.UnhookAsync is declared to change nothing at the vendor (Acts.Reads), and sends a DELETE";
        Task<Probe.Output> Declared(string acts) => Compile("Adapter", $$"""
            public sealed record Unhook(string Id);

            [Provider("other", Dev = DevUses.Sandbox)]
            public sealed class Other(ProviderClient<Other> other)
            {
                [ProviderAction("unhook", Acts.{{acts}})]
                public Task<Result<Unit>> UnhookAsync(TenantEndpoint endpoint, CancellationToken ct) { return {{send}}; }
            }
            """);

        Assert.Contains(Raw(await Declared("Reads")), m => m.Contains(Refused, StringComparison.Ordinal));
        Assert.DoesNotContain(Raw(await Declared("Idempotently")), m => m.Contains("sends a DELETE", StringComparison.Ordinal));
    }

    /// <summary>What a record gathers beyond its members goes nowhere but the adapter's mapping: no log holds a body.</summary>
    [Fact]
    public async Task A_vendors_records_and_Unit_are_its_bodies_extension_data_and_all()
    {
        var output = await Compile("Adapter", """
            public sealed record Order(string Id, string Email)
            {
                [System.Text.Json.Serialization.JsonExtensionData]
                public System.Collections.Generic.Dictionary<string, System.Text.Json.JsonElement>? Rest { get; init; }
            }

            [Provider("other", Dev = DevUses.Sandbox)]
            public sealed class Other(ProviderClient<Other> other)
            {
                [ProviderAction("order", Acts.Reads)]
                public Task<Result<Order>> OrderAsync(Quote quote, CancellationToken ct) => other.SendAsync<Order>(ProviderRequest.Post("orders", quote), ct);

                [ProviderAction("forget", Acts.Idempotently)]
                public Task<Result<Unit>> ForgetAsync(CancellationToken ct) =>
                    other.SendAsync(ProviderRequest.Delete("orders/1"), reply => reply.Status == HttpStatusCode.NoContent ? reply.Read<Unit>() : reply.Unexpected(), ct);
            }
            """);

        Assert.Empty(output.Errors);
    }

    [Theory]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Post("charges", quote), ct);
        """, "Other.ChargeAsync MISSING")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, bool rush, string orderId, CancellationToken ct)
        {
            var request = ProviderRequest.Post("charges", quote).WithIdempotencyKey(orderId);
            return other.SendAsync<Unit>(rush ? request : request.WithQuery("slow", "1"), ct);
        }
        """, "Other.ChargeAsync MISSING")]
    [InlineData("""
        [ProviderAction("capture", Acts.ByKey)]
        public Task<Result<Unit>> CaptureAsync(string orderId, CancellationToken ct)
        {
            var request = ProviderRequest.Post("captures");
            request = request.WithIdempotencyKey(orderId).WithHeader("X-Version", "2");
            return other.SendAsync<Unit>(request, ct);
        }
        """, "Other.CaptureAsync puts an idempotency key on a request it doesn't send there")]
    [InlineData("""
        [ProviderAction("void", Acts.ByKey)]
        public Task<Result<Unit>> VoidAsync(ProviderRequest prepared, CancellationToken ct) => other.SendAsync<Unit>(prepared, ct);
        """, "Other.VoidAsync MISSING")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, string key, CancellationToken ct)
        {
            var request = ProviderRequest.Post("charges", quote);
            request.WithIdempotencyKey(key);
            return other.SendAsync<Unit>(request, ct);
        }
        """, "Other.ChargeAsync puts an idempotency key on a request it doesn't send there")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, string key, CancellationToken ct)
        {
            var request = ProviderRequest.Post("charges", quote);
            _ = request.WithIdempotencyKey(key);
            return other.SendAsync<Unit>(request, ct);
        }
        """, "Other.ChargeAsync MISSING")]
    [InlineData("""
        [ProviderAction("upsert", Acts.Idempotently)]
        public Task<Result<Unit>> UpsertAsync(Quote quote, string key, CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Put("quotes", quote).WithIdempotencyKey(key), ct);
        """, "Other.UpsertAsync isn't held to a key, and sends an idempotency key")]
    [InlineData("""
        [ProviderAction("read", Acts.Reads)]
        public Task<Result<Quote>> ReadAsync(string key, CancellationToken ct) => other.SendAsync<Quote>(ProviderRequest.Get("q").WithIdempotencyKey(key), ct);
        """, "Other.ReadAsync isn't held to a key, and sends an idempotency key")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, string orderId, CancellationToken ct)
        {
            var key = orderId;
            key += Guid.NewGuid();
            return other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(key), ct);
        }
        """, "Other.ChargeAsync sends an idempotency key made of key, which isn't what the action was handed")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(Guid.NewGuid().ToString()), ct);
        """, "Other.ChargeAsync sends an idempotency key made of Guid.NewGuid().ToString(), which isn't what the action was handed")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey($"charge-{Guid.CreateVersion7():N}"), ct);
        """, "Other.ChargeAsync sends an idempotency key made of Guid.CreateVersion7(), which isn't what the action was handed")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, string orderId, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(orderId.ToUpperInvariant()), ct);
        """, "Other.ChargeAsync sends an idempotency key made of orderId.ToUpperInvariant(), which isn't what the action was handed")]
    [InlineData("""
        private string _prefix = "order-";

        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, string orderId, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(_prefix + orderId), ct);
        """, "Other.ChargeAsync sends an idempotency key made of _prefix, which isn't what the action was handed")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, string orderId, CancellationToken ct)
        {
            orderId = Guid.NewGuid().ToString();
            return other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(orderId), ct);
        }
        """, "Other.ChargeAsync sends an idempotency key made of its parameter orderId, which it writes")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, string orderId, CancellationToken ct)
        {
            orderId += Guid.NewGuid();
            return other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey($"order-{orderId}"), ct);
        }
        """, "Other.ChargeAsync sends an idempotency key made of its parameter orderId, which it writes")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, string orderId, int attempt, CancellationToken ct)
        {
            attempt++;
            return other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(orderId + attempt), ct);
        }
        """, "Other.ChargeAsync sends an idempotency key made of its parameter attempt, which it writes")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, string orderId, CancellationToken ct)
        {
            (orderId, _) = (Guid.NewGuid().ToString(), 1);
            return other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(orderId), ct);
        }
        """, "Other.ChargeAsync sends an idempotency key made of its parameter orderId, which it writes")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, string orderId, CancellationToken ct)
        {
            Fresh(ref orderId);
            return other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(orderId), ct);

            static void Fresh(ref string key) => key = Guid.NewGuid().ToString();
        }
        """, "Other.ChargeAsync sends an idempotency key made of its parameter orderId, which it writes")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, string orderId, CancellationToken ct)
        {
            ref var alias = ref orderId;
            alias = Guid.NewGuid().ToString();
            return other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(orderId), ct);
        }
        """, "Other.ChargeAsync sends an idempotency key made of its parameter orderId, which it writes")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, string orderId, CancellationToken ct)
        {
            Action fresh = () => orderId = Guid.NewGuid().ToString();
            fresh();
            return other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(orderId), ct);
        }
        """, "Other.ChargeAsync sends an idempotency key made of its parameter orderId, which it writes")]
    [InlineData("""
        public sealed class Ticket { public string Id { get; set; } = ""; }

        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, Ticket ticket, CancellationToken ct)
        {
            ticket.Id = Guid.NewGuid().ToString();
            return other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(ticket.Id), ct);
        }
        """, "Other.ChargeAsync sends an idempotency key made of its parameter ticket, which it writes")]
    [InlineData("""
        public sealed class Ticket { public string Id { get; set; } = ""; }

        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, Ticket ticket, CancellationToken ct)
        {
            var same = ticket;
            same.Id = Guid.NewGuid().ToString();
            return other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(ticket.Id), ct);
        }
        """, "Other.ChargeAsync sends an idempotency key made of ticket.Id, which may read another each run")]
    [InlineData("""
        public sealed class Ticket { public string Id = ""; }

        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, Ticket ticket, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey($"order-{ticket.Id}"), ct);
        """, "Other.ChargeAsync sends an idempotency key made of ticket.Id, which may read another each run")]
    [InlineData("""
        public class Base { public string Note { get; set; } = ""; }
        public sealed class Ticket : Base { public string Id { get; } = ""; }

        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, Ticket ticket, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(ticket.Id), ct);
        """, "Other.ChargeAsync sends an idempotency key made of ticket.Id, which may read another each run")]
    [InlineData("""
        public sealed class Holder { public string[] Ids = []; }

        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, Holder holder, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey($"{holder.Ids}"), ct);
        """, "Other.ChargeAsync sends an idempotency key made of holder.Ids, which may read another each run")]
    [InlineData("""
        public sealed class Ticket { public string Id { get; set; } = ""; }

        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, Ticket ticket, CancellationToken ct)
        {
            var same = ticket;
            same.Id = Guid.NewGuid().ToString();
            return other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey($"order-{ticket.Id + "-v1"}"), ct);
        }
        """, "Other.ChargeAsync sends an idempotency key made of ticket.Id, which may read another each run")]
    [InlineData("""
        public readonly record struct Ticket { public Ticket() { } public string Id { get => field + Guid.NewGuid().ToString(); } = "order-"; }

        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, Ticket ticket, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(ticket.Id), ct);
        """, "Other.ChargeAsync sends an idempotency key made of ticket.Id, which may read another each run")]
    [InlineData("""
        public sealed class Ticket { public string Id => Guid.NewGuid().ToString(); }

        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, Ticket ticket, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(ticket.Id), ct);
        """, "Other.ChargeAsync sends an idempotency key made of ticket.Id, which may read another each run")]
    [InlineData("""
        public abstract record Ticket { public abstract string Id { get; } }

        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, Ticket ticket, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(ticket.Id), ct);
        """, "Other.ChargeAsync sends an idempotency key made of ticket.Id, which may read another each run")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, decimal amount, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey($"order-{amount}"), ct);
        """, "Other.ChargeAsync sends an idempotency key made of amount, which the culture writes")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, string orderId, int attempt, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(orderId + "-" + attempt), ct);
        """, "Other.ChargeAsync sends an idempotency key made of attempt, which the culture writes")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, DayOfWeek day, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey($"order-{day}"), ct);
        """, "Other.ChargeAsync sends an idempotency key made of day, which the culture writes")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, Guid orderId, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey($"order-{orderId:N}"), ct);
        """, "Other.ChargeAsync sends an idempotency key made of {orderId:N}, which the culture writes")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, in string orderId, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(orderId), ct);
        """, "Other.ChargeAsync sends an idempotency key made of its parameter orderId, which it takes by in")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey("charge"), ct);
        """, "Other.ChargeAsync sends an idempotency key made of \"charge\", which reads no parameter marked as a send id")]
    [InlineData("""
        [ProviderAction("charge", Acts.ByKey)]
        public Task<Result<Unit>> ChargeAsync(Quote quote, string orderId, [SendId] string sendId, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey($"order-{orderId}"), ct);
        """, "Other.ChargeAsync sends an idempotency key made of $\"order-{orderId}\", which reads no parameter marked as a send id")]
    [InlineData("""
        [ProviderAction("post", Acts.Once)]
        public Task<Result<Unit>> PostAsync(Quote quote, [SendId] string sendId, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("letters", quote).WithIdempotencyKey(sendId), ct);
        """, "Other.PostAsync acts once (Acts.Once), and sends without the read that says whether an earlier send of its key landed")]
    [InlineData("""
        [ProviderAction("post", Acts.Once)]
        public Task<Result<Unit>> PostAsync(Quote quote, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("letters", quote), c => Task.FromResult<Result<Landing<Unit>>>(Landing<Unit>.Unknown), ct);
        """, "Other.PostAsync MISSING")]
    [InlineData("""
        [ProviderAction("post", Acts.Once)]
        public Task<Result<Unit>> PostAsync(Quote quote, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("letters", quote).WithIdempotencyKey(Guid.NewGuid().ToString()), c => Task.FromResult<Result<Landing<Unit>>>(Landing<Unit>.Unknown), ct);
        """, "Other.PostAsync sends an idempotency key made of Guid.NewGuid().ToString(), which isn't what the action was handed")]
    [InlineData("""
        [ProviderAction("post", Acts.Once)]
        public Task<Result<Unit>> PostAsync(Quote quote, string sendId, CancellationToken ct) =>
            other.SendAsync<Unit>(ProviderRequest.Post("letters", quote).WithIdempotencyKey(sendId), c => Task.FromResult<Result<Landing<Unit>>>(Landing<Unit>.Unknown), ct);
        """, "Other.PostAsync sends an idempotency key made of sendId, which reads no parameter marked as a send id")]
    public async Task A_keyed_action_sends_its_key_written_in_the_send_of_what_it_was_handed_and_no_other_action_sends_one(string action, string named)
    {
        var output = await Compile("Adapter", $$"""
            [Provider("other", Dev = DevUses.Sandbox)]
            public sealed class Other(ProviderClient<Other> other)
            {
                {{action}}
            }
            """);

        Assert.Contains(Raw(output), m => m.StartsWith(named.Replace("MISSING", Missing, StringComparison.Ordinal), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_key_read_through_a_getter_another_assembly_wrote_over_its_own_storage_is_refused()
    {
        var kernel = (await Probe.CompileAsync("Kernel", """
            public sealed class Ticket
            {
                private string _id = "first";
                public string Id => _id;
                public void Change() => _id = "second";
            }
            """, "Kernel")).Reference();
        var output = await Compile("Adapter", """
            [Provider("other", Dev = DevUses.Sandbox)]
            public sealed class Other(ProviderClient<Other> other)
            {
                [ProviderAction("charge", Acts.ByKey)]
                public Task<Result<Unit>> ChargeAsync(Quote quote, Ticket ticket, CancellationToken ct) =>
                    other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(ticket.Id), ct);
            }
            """, kernel);

        Assert.Contains(Raw(output), m => m.StartsWith("Other.ChargeAsync sends an idempotency key made of ticket.Id, which may read another each run", StringComparison.Ordinal));
    }

    /// <summary>A send the compiler couldn't bind is its error alone: the key on its request isn't also called discarded.</summary>
    [Fact]
    public async Task A_keyed_send_whose_answer_the_compiler_cant_infer_is_its_error_alone()
    {
        var output = await Compile("Adapter", """
            [Provider("other", Dev = DevUses.Sandbox)]
            public sealed class Other(ProviderClient<Other> other)
            {
                [ProviderAction("charge", Acts.ByKey)]
                public Task<Result<Unit>> ChargeAsync(Quote quote, [SendId] string orderId, CancellationToken ct) =>
                    other.SendAsync(ProviderRequest.Post("charges", quote).WithIdempotencyKey(orderId), ct);
            }
            """);

        Assert.Contains("CS0411", output.Ids);
        Assert.DoesNotContain(Raw(output), m => m.Contains("puts an idempotency key on a request it doesn't send there", StringComparison.Ordinal));
    }

    private const string Missing = "is held to its key, and the request it sends isn't written in the send with one";

    [Fact]
    public async Task A_keyed_action_whose_key_is_made_of_its_parameters_in_the_send_is_held()
    {
        var kernel = (await Probe.CompileAsync("Kernel", "public sealed record Account(string Number, uint Branch);", "Kernel")).Reference();
        var output = await Compile("Adapter", """
            public sealed record Order(string Id, uint Attempt);
            public sealed record Ticket { public required string Id { get; init; } public readonly string Note = ""; public Guid Batch { get; } }

            [Provider("other", Dev = DevUses.Sandbox)]
            public sealed class Other(ProviderClient<Other> other)
            {
                private const string Prefix = "order-";

                [ProviderAction("charge", Acts.ByKey)]
                public Task<Result<Unit>> ChargeAsync(Quote quote, [SendId] string orderId, CancellationToken ct) =>
                    other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey($"order-{orderId}"), ct);

                [ProviderAction("refund", Acts.ByKey, KeyHeader = "X-Refund-Key")]
                public Task<Result<Unit>> RefundAsync([SendId] Order order, CancellationToken ct) =>
                    other.SendAsync<Unit>(ProviderRequest.Post($"refunds/{Uri.EscapeDataString(order.Id)}").WithIdempotencyKey(Prefix + order.Id + "-" + order.Attempt), ct);

                [ProviderAction("settle", Acts.ByKey)]
                public Task<Result<Unit>> SettleAsync(Quote quote, [SendId] string orderId, CancellationToken ct)
                {
                    quote = quote with { };
                    return other.SendAsync<Unit>(ProviderRequest.Post("settlements", quote).WithIdempotencyKey(orderId), ct);
                }

                [ProviderAction("void", Acts.ByKey)]
                public Task<Result<Unit>> VoidAsync([SendId] Ticket ticket, bool partial, char tier, uint? split, CancellationToken ct) =>
                    other.SendAsync<Unit>(ProviderRequest.Post("voids").WithIdempotencyKey($"{ticket.Id}-{ticket.Note}-{ticket.Batch,8}-{partial}-{tier}-{split}"), ct);

                [ProviderAction("capture", Acts.ByKey)]
                public Task<Result<Unit>> CaptureAsync([SendId] Guid orderId, Account account, CancellationToken ct) =>
                    other.SendAsync(ProviderRequest.Post("captures").WithIdempotencyKey($"capture-{orderId}-{$"{account.Number}/{account.Branch}" + "-" + 7u}").WithHeader("X-Version", "2"),
                        reply => reply.Status == HttpStatusCode.NoContent ? reply.Read<Unit>() : reply.Unexpected(), ct);

                // A vendor that holds it to no key: Levee's marker does, and its read says whether an earlier send landed.
                [ProviderAction("post", Acts.Once)]
                public Task<Result<Quote>> PostAsync(Quote quote, [SendId] string sendId, CancellationToken ct) =>
                    other.SendAsync<Quote>(ProviderRequest.Post("letters", quote).WithIdempotencyKey(sendId), c => FindAsync(sendId, c), ct);

                [ProviderAction("post.read", Acts.Once)]
                public Task<Result<Quote>> PostReadAsync(Quote quote, [SendId] string sendId, CancellationToken ct) =>
                    other.SendAsync(ProviderRequest.Post("letters", quote).WithIdempotencyKey(sendId), reply => reply.Read<Quote>(), c => FindAsync(sendId, c), ct);

                [ProviderAction("find", Acts.Reads)]
                public Task<Result<Landing<Quote>>> FindAsync([SendId] string sendId, CancellationToken ct) =>
                    other.SendAsync(ProviderRequest.Get($"letters/{Uri.EscapeDataString(sendId)}"), reply => reply.Status == HttpStatusCode.OK
                        ? reply.Read<Quote>().Map(q => Landing.Of(q)) : Landing<Quote>.Absent, ct);
            }
            """, kernel);

        Assert.Empty(output.Errors);
    }

    [Theory]
    [InlineData("""
        [ProviderAction("a", Acts.Reads)] public Task<Result<Unit>> GoAsync(CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Get("a"), ct);
        [ProviderAction("b", Acts.Reads)] public Task<Result<Unit>> GoAsync(int times, CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Get("b"), ct);
        """, "in methods named GoAsync", true)]
    [InlineData("""
        [ProviderAction("a", Acts.Reads)] public Task<Result<Unit>> OneAsync(CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Get("a"), ct);
        [ProviderAction("a", Acts.Reads)] public Task<Result<Unit>> TwoAsync(CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Get("b"), ct);
        """, "named 'a'", true)]
    [InlineData("""
        [ProviderAction("a", Acts.Reads)] public Task<Result<Unit>> OneAsync(CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Get("a"), ct);
        [ProviderAction("b", Acts.Reads)] public Task<Result<Unit>> TwoAsync(CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Get("b"), ct);
        public Task<Result<Unit>> OneAsync(int times, CancellationToken ct) => OneAsync(ct);
        """, "", false)]
    public async Task Each_action_has_a_method_and_a_name_of_its_own(string actions, string twice, bool refused)
    {
        var output = await Compile("Adapter", $$"""
            [Provider("other", Dev = DevUses.Sandbox)]
            public sealed class Other(ProviderClient<Other> other)
            {
                {{actions}}
            }
            """);

        Assert.Equal(refused, Raw(output).Any(m => m.StartsWith($"Other declares more than one action {twice}", StringComparison.Ordinal)));
        Assert.Equal(refused ? 1 : 0, output.Errors.Length);
    }

    [Theory]
    [InlineData("KeyHeader = \"X-Key\"", null)]
    [InlineData("KeyQuery = \"idempotency_key\"", null)]
    [InlineData("KeyMember = \"request_id\"", null)]
    [InlineData("KeyHeader = \"X-Key\", KeyQuery = \"idempotency_key\"", "KeyHeader and KeyQuery")]
    [InlineData("KeyQuery = \"idempotency_key\", KeyMember = \"request_id\"", "KeyQuery and KeyMember")]
    public async Task A_key_goes_in_one_place(string places, string? twice)
    {
        var output = await Compile("Adapter", $$"""
            [Provider("other", Dev = DevUses.Sandbox)]
            public sealed class Other(ProviderClient<Other> other)
            {
                [ProviderAction("charge", Acts.ByKey, {{places}})]
                public Task<Result<Unit>> ChargeAsync(Quote quote, [SendId] string sendId, CancellationToken ct) =>
                    other.SendAsync<Unit>(ProviderRequest.Post("charges", quote).WithIdempotencyKey(sendId), ct);
            }
            """);

        if (twice is null)
        {
            Assert.Empty(output.Errors);
            return;
        }
        var refused = Assert.Single(Raw(output));
        Assert.StartsWith($"Other.ChargeAsync names its key in more than one place, {twice}", refused, StringComparison.Ordinal);
        Assert.Contains("[ProviderAction(\"charge\", Acts.ByKey, KeyHeader = \"<Your-Key-Header>\")]", refused, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_streamed_answers_events_are_the_vendors_records_where_they_are_read_and_mapped_values_are_the_adapters()
    {
        var output = await Compile("Adapter", """
            [Provider("other", Dev = DevUses.Sandbox)]
            public sealed class Other(ProviderClient<Other> other)
            {
                [ProviderAction("tokens", Acts.Reads)]
                public Task<Result<ProviderStream<string>>> TokensAsync(CancellationToken ct) => other.StreamAsync<string>(ProviderRequest.Post("tokens"), ct);

                [ProviderAction("quotes", Acts.Reads)]
                public Task<Result<ProviderStream<Quote>>> QuotesAsync(CancellationToken ct) => other.StreamAsync<Quote>(ProviderRequest.Post("quotes"), ct);

                [ProviderAction("events", Acts.Reads)]
                public Task<Result<ProviderStream<string>>> EventsAsync(CancellationToken ct) =>
                    other.StreamAsync(ProviderRequest.Post("events"), reply => reply.Events<string>(), ct);

                [ProviderAction("texts", Acts.Reads)]
                public Task<Result<ProviderStream<string>>> TextsAsync(CancellationToken ct) =>
                    other.StreamAsync(ProviderRequest.Post("texts"), reply => reply.Events(e => e.Read<string>()), ct);

                [ProviderAction("parts", Acts.Reads)]
                public Task<Result<ProviderStream<string>>> PartsAsync(CancellationToken ct) =>
                    other.StreamAsync(ProviderRequest.Post("parts"), reply => reply.Events(e => e.Name switch
                    {
                        "ping" => e.Skip(),
                        "stop" => e.End(),
                        "error" => e.BrokeOff("overloaded"),
                        _ => e.Read<Quote>().Map(q => q.Part),
                    }), ct);
            }
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(["ProviderClient.StreamAsync takes string", "ProviderEvent.Read takes string", "ProviderReply.Events takes string"],
            Raw(output).Select(m => m[..m.IndexOf(" as a vendor's body", StringComparison.Ordinal)]).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("reply.Events(e => e.Name == \"error\" ? Error.Unavailable(\"acme.overloaded\", \"Overloaded.\") : e.Read<Quote>())", "Other.TokensAsync")]
    [InlineData("reply.Events(Read)", "Other.Read")]
    [InlineData("reply.Events(e => e.Name == \"error\" ? e.BrokeOff(\"overloaded\") : e.Read<Quote>())", null)]
    public async Task An_events_read_that_answers_transient_is_refused_and_one_its_vendor_broke_off_isnt(string events, string? named)
    {
        var output = await Compile("Adapter", $$"""
            [Provider("other", Dev = DevUses.Sandbox)]
            public sealed class Other(ProviderClient<Other> other)
            {
                [ProviderAction("tokens", Acts.Reads)]
                public Task<Result<ProviderStream<Quote>>> TokensAsync(CancellationToken ct) => other.StreamAsync(ProviderRequest.Post("tokens"), reply => {{events}}, ct);

                private static EventRead<Quote> Read(ProviderEvent e) => e.Name == "error" ? Error.Unavailable("acme.overloaded", "Overloaded.") : e.Read<Quote>();
            }
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));

        var transient = Raw(output).Where(m => m.Contains("'s read of an event answers Error.Unavailable", StringComparison.Ordinal)).ToList();
        // The helper's own Error.Unavailable is refused wherever it's written; what each case adds is the read it hands over.
        Assert.Contains(transient, m => m.StartsWith("Other.Read's read", StringComparison.Ordinal));
        if (named is null)
        {
            Assert.Single(transient);
            return;
        }
        Assert.Contains(transient, m => m.StartsWith($"{named}'s read", StringComparison.Ordinal));
        Assert.Contains("<yourEvent>.BrokeOff(\"<your-reason>\")", transient[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_events_skip_or_end_is_no_error_so_no_error_is_taken_for_one()
    {
        var output = await Compile("Adapter", """
            public static class Words
            {
                public static Error Skipped(ProviderEvent e) => e.Skip();
                public static Error Ended(ProviderEvent e) => e.End();
            }
            """);

        Assert.Equal(["CS0029", "CS0029"], output.Ids);
    }

    /// <summary>A Levee.Http with a send of another shape than today's: an answer streamed, its action named by the compiler as SendAsync's is.</summary>
    private static readonly MetadataReference NextHttp = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Levee.Http",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("""
                using System;
                using System.Runtime.CompilerServices;
                using System.Threading;
                using System.Threading.Tasks;
                using Levee;
                namespace Levee.Http
                {
                    public enum Acts { Reads, Idempotently, ByKey, Once }
                    [AttributeUsage(AttributeTargets.Class)] public sealed class ProviderAttribute(string name) : Attribute { public string Name => name; }
                    [AttributeUsage(AttributeTargets.Method)] public sealed class ProviderActionAttribute(string name, Acts acts) : Attribute { public string Name => name; public Acts Acts => acts; }
                    public sealed class ProviderRequest
                    {
                        public static ProviderRequest Get(string path) => new();
                        public ProviderRequest WithIdempotencyKey(string key) => this;
                    }
                    public sealed class Streamed<TEvent>;
                    public sealed class ProviderClient<TClient>
                        where TClient : class
                    {
                        public Task<Result<TResponse>> SendAsync<TResponse>(ProviderRequest request, CancellationToken ct, [CallerMemberName] string action = "")
                            where TResponse : notnull => throw new NotSupportedException();
                        public Task<Result<Streamed<TEvent>>> StreamAsync<TEvent>(ProviderRequest request, CancellationToken ct, [CallerMemberName] string action = "") =>
                            throw new NotSupportedException();
                    }
                }
                """)],
            [.. Directory.GetFiles(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System*.dll").Where(p => !p.Contains("Native", StringComparison.Ordinal))
                .Select(p => MetadataReference.CreateFromFile(p)), MetadataReference.CreateFromFile(typeof(object).Assembly.Location), Levee],
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
        .ToMetadataReference();

    private static Task<Probe.Output> Streaming(string members) => Probe.CompileAsync("Adapter", $$"""
        using System.Threading;
        using System.Threading.Tasks;
        using Levee;
        using Levee.Http;

        [Provider("vendor", Dev = DevUses.Sandbox)]
        public sealed class Vendor(ProviderClient<Vendor> vendor)
        {
        {{members}}
        }
        """, "App", Levee, NextHttp, Factory, Di);

    [Fact]
    public async Task A_send_of_another_shape_is_held_as_SendAsync_is_by_the_action_the_compiler_names()
    {
        var output = await Streaming("""
                [ProviderAction("tokens", Acts.Reads)]
                public Task<Result<Streamed<string>>> TokensAsync(CancellationToken ct) => vendor.StreamAsync<string>(ProviderRequest.Get("tokens"), ct);

                public Task<Result<Streamed<string>>> UndeclaredAsync(CancellationToken ct) => vendor.StreamAsync<string>(ProviderRequest.Get("tokens"), ct);

                [ProviderAction("completions", Acts.ByKey)]
                public Task<Result<Streamed<string>>> CompleteAsync(CancellationToken ct) => vendor.StreamAsync<string>(ProviderRequest.Get("completions"), ct);
            """);

        var refused = Raw(output).ToList();
        Assert.Equal(2, refused.Count);
        Assert.Contains(refused, m => m.StartsWith("Vendor.UndeclaredAsync sends through ProviderClient<Vendor> outside one of Vendor's actions", StringComparison.Ordinal)
            && m.Contains("calling StreamAsync directly", StringComparison.Ordinal));
        Assert.Contains(refused, m => m.StartsWith("Vendor.CompleteAsync is held to its key", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_send_whose_answer_is_streamed_answers_no_record_so_its_events_type_is_its_own()
    {
        var output = await Streaming("""
                [ProviderAction("tokens", Acts.Reads)]
                public Task<Result<Streamed<string>>> TokensAsync(CancellationToken ct) => vendor.StreamAsync<string>(ProviderRequest.Get("tokens"), ct);

                [ProviderAction("count", Acts.Reads)]
                public Task<Result<int>> CountAsync(CancellationToken ct) => vendor.SendAsync<int>(ProviderRequest.Get("count"), ct);
            """);

        Assert.StartsWith("ProviderClient.SendAsync takes int as a vendor's body", Assert.Single(Raw(output)), StringComparison.Ordinal);
    }
}
