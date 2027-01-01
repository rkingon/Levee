using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// What a provider uses in Development, declared where it's declared: a stand-in implementing the interface generated from
/// its actions (LEVEE205), Drop only where nothing is answered (LEVEE206), Real with its reason (LEVEE207).
/// </summary>
public sealed class StandInTests
{
    private static readonly MetadataReference Levee = MetadataReference.CreateFromFile(typeof(IOperation).Assembly.Location);
    private static readonly MetadataReference Http = MetadataReference.CreateFromFile(typeof(Levee.Http.ProviderClient<>).Assembly.Location);

    private static Task<Probe.Output> Compile(string source, string role = "Adapter") => Probe.CompileAsync(role, $$"""
        using System;
        using System.Collections.Generic;
        using System.Net;
        using System.Net.Http;
        using System.Threading;
        using System.Threading.Tasks;
        using Levee;
        using Levee.Http;

        namespace App.Adapters;

        {{source}}
        """, "App.Adapters", Levee, Http);

    private const string Zip = """
        [Provider("zip_lookup")]
        internal sealed class ZipApi(ProviderClient<ZipApi> zips)
        {
            [ProviderAction("zips.find", Acts.Reads)]
            public Task<Result<ZipPlace>> FindAsync(string zip, CancellationToken ct) =>
                zips.SendAsync<ZipPlace>(ProviderRequest.Get($"zips/{Uri.EscapeDataString(zip)}"), ct);
        }

        internal sealed record ZipPlace(string City);
        """;

    private const string ZipStandIn = """
        [StandIn(typeof(ZipApi))]
        internal sealed class ZipStandIn : IZipApiStandIn
        {
            public StandInAnswer<ZipPlace> Find(StandInRequest request) => request.Path == "zips/00000" ? Vendor.NotFound() : new ZipPlace("Springfield");
        }
        """;

    [Fact]
    public async Task A_provider_that_declares_nothing_for_development_fails_the_build()
    {
        var output = await Compile(Zip);

        var refused = Assert.Single(output.Errors);
        Assert.Equal("LEVEE205", refused.Id);
        Assert.Contains("ZipApi ([Provider(\"zip_lookup\")]) declares nothing for Development", refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_provider_declaring_a_stand_in_it_doesnt_have_fails_the_build()
    {
        var output = await Compile(Zip.Replace("[Provider(\"zip_lookup\")]", "[Provider(\"zip_lookup\", Dev = DevUses.StandIn)]", StringComparison.Ordinal));

        Assert.Contains("declares a stand-in (Dev = DevUses.StandIn)", Assert.Single(output.Errors, e => e.Id == "LEVEE205").GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_scenario_alone_is_no_stand_in()
    {
        var output = await Compile(Zip + "\n" + ZipStandIn.Replace("[StandIn(typeof(ZipApi))]", "[StandIn(typeof(ZipApi), Scenario = \"slow\")]", StringComparison.Ordinal));

        Assert.Contains(output.Errors, e => e.Id == "LEVEE205");
    }

    [Fact]
    public async Task A_stand_in_beside_its_provider_builds_and_its_registration_adds_it()
    {
        var output = await Compile(Zip + "\n" + ZipStandIn + """

            [StandIn(typeof(ZipApi), Scenario = "rate_limited")]
            internal sealed class ZipRateLimited : IZipApiStandIn
            {
                public StandInAnswer<ZipPlace> Find(StandInRequest request) => Vendor.RateLimited(TimeSpan.FromSeconds(30));
            }
            """);

        Assert.Empty(output.Errors);
        var registered = output.Generated("Levee.Assembly.g.cs");
        Assert.Contains("global::App.Adapters.IZipApiStandIn.AddStandIn<global::App.Adapters.ZipStandIn>(services, null);", registered, StringComparison.Ordinal);
        Assert.Contains("global::App.Adapters.IZipApiStandIn.AddStandIn<global::App.Adapters.ZipRateLimited>(services, \"rate_limited\");", registered, StringComparison.Ordinal);
        Assert.Contains("internal interface IZipApiStandIn", output.Generated("Levee.StandIns.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stand_in_registered_by_hand_is_refused()
    {
        var output = await Compile(Zip + "\n" + ZipStandIn + """

            public static class Wiring
            {
                public static void Add(Microsoft.Extensions.DependencyInjection.IServiceCollection services) =>
                    StandInRegistry.Add<ZipApi>(services, typeof(ZipStandIn), null, (standIn, action, request) => null);
            }
            """);

        var refused = Assert.Single(output.Errors);
        Assert.Equal("LEVEE020", refused.Id);
        Assert.Contains("StandInRegistry.Add registers a stand-in by hand", refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stand_in_its_generated_registration_adds_is_no_stand_in_by_hand()
    {
        var output = await Compile(Zip + "\n" + ZipStandIn);

        Assert.Contains("StandInRegistry.Add<", output.Generated("Levee.StandIns.g.cs"), StringComparison.Ordinal);
        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE020");
    }

    [Fact]
    public async Task An_action_without_an_answer_doesnt_build()
    {
        var output = await Compile(Zip + """

            [StandIn(typeof(ZipApi))]
            internal sealed class ZipStandIn : IZipApiStandIn
            {
            }
            """);

        Assert.Contains(output.Errors, e => e.Id == "CS0535" && e.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("IZipApiStandIn.Find(StandInRequest)", StringComparison.Ordinal));
    }

    /// <summary>Another platform's client as <c>connect</c> writes it: a read, a keyed write and a subscription.</summary>
    private const string Billing = """
        [Provider("billing", Platform = true)]
        internal sealed class BillingApi(ProviderClient<BillingApi> platform)
        {
            [ProviderAction("invoices.find", Acts.Reads)]
            public Task<Result<Invoice?>> FindAsync(Find input, CancellationToken ct) => platform.SendAsync(ProviderRequest.Post("invoices.find", input), static reply => reply.Answer<Invoice?>("?"), ct);

            [ProviderAction("invoices.raise", Acts.ByKey)]
            public Task<Result<Unit>> RaiseAsync(Find input, [SendId] string sendId, CancellationToken ct) =>
                platform.SendAsync(ProviderRequest.Post("invoices.raise", input).WithIdempotencyKey(sendId), static reply => reply.Answer<Unit>(), ct);

            [ProviderAction("invoices.list", Acts.Reads)]
            public Task<Result<IReadOnlyList<Invoice>>> ListAsync(Find input, CancellationToken ct) =>
                platform.SendAsync(ProviderRequest.Post("invoices.list", input), static reply => reply.Answer<IReadOnlyList<Invoice>>("!<!>"), ct);

            [ProviderAction("invoices.watch", Acts.Reads)]
            public Task<Result<ProviderStream<Invoice>>> WatchAsync(Find input, CancellationToken ct) =>
                platform.StreamAsync(ProviderRequest.Watch("invoices.watch", input), static reply => reply.Items<Invoice>(), ct);
        }

        internal sealed record Find(string Id);
        internal sealed record Invoice(string Id);

        """;

    /// <summary>Another platform's client has every operation the app was granted: its stand-in answers the ones Development calls, each typed as the platform's contract has it.</summary>
    [Fact]
    public async Task A_platforms_stand_in_answers_the_operations_it_writes_typed_and_no_other()
    {
        const string standIn = """
            [StandIn(typeof(BillingApi))]
            internal sealed class BillingStandIn : IBillingApiStandIn
            {
                public StandInAnswer<Invoice?>? Find(Find input, StandInRequest request) => input.Id switch
                {
                    "none" => StandInAnswer<Invoice?>.Success(null),
                    "1" => new Invoice("1"),
                    _ => Vendor.Refuses(Error.NotFound("invoice.unknown", "No such invoice.")),
                };

                public StandInAnswer<Unit>? Raise(Find input, StandInRequest request) => Unit.Value;

                public StandInAnswer<IReadOnlyList<Invoice>>? List(Find input, StandInRequest request) => StandInAnswer<IReadOnlyList<Invoice>>.Success([new Invoice(input.Id)]);

                public StandInItems<Invoice>? Watch(Find input, StandInRequest request) =>
                    StandInItems<Invoice>.Of(new Invoice(input.Id)).ThenFails(Error.Forbidden("invoice.closed", "It closed."));
            }
            """;

        var output = await Compile(Billing + standIn);

        Assert.Empty(output.Errors);
        var generated = output.Generated("Levee.StandIns.g.cs");
        Assert.Contains("global::Levee.Http.StandInAnswer<global::App.Adapters.Invoice?>? Find(global::App.Adapters.Find input, global::Levee.Http.StandInRequest request) => null;", generated, StringComparison.Ordinal);
        Assert.Contains("global::Levee.Http.StandInAnswer<global::Levee.Unit>? Raise(global::App.Adapters.Find input, global::Levee.Http.StandInRequest request) => null;", generated, StringComparison.Ordinal);
        Assert.Contains("global::Levee.Http.StandInItems<global::App.Adapters.Invoice>? Watch(global::App.Adapters.Find input, global::Levee.Http.StandInRequest request) => null;", generated, StringComparison.Ordinal);
        Assert.Contains(".Find(request.Body<global::App.Adapters.Find>(), request)", generated, StringComparison.Ordinal);
        Assert.Contains(".Watch(global::Levee.Http.StandInRegistry.WatchInput<global::App.Adapters.Find>(request), request)", generated, StringComparison.Ordinal);
        // Each operation not written answers nothing, and still builds.
        Assert.Empty((await Compile(Billing + "[StandIn(typeof(BillingApi))] internal sealed class BillingStandIn : IBillingApiStandIn;")).Errors);
        Assert.NotEmpty((await Compile(Billing.Replace(", Platform = true", "", StringComparison.Ordinal) + standIn)).Errors);
    }

    /// <summary>What isn't one of the shapes <c>connect</c> writes keeps the answer Levee can type from its send, or the wire's form.</summary>
    [Theory]
    [InlineData("SendAsync<Invoice>(ProviderRequest.Post(\"invoices.find\", input), ct)", "global::Levee.Http.StandInAnswer<global::App.Adapters.Invoice>? Other(global::Levee.Http.StandInRequest request)")]
    [InlineData("SendAsync(ProviderRequest.Post(\"invoices.find\", input), static reply => reply.Answer<Invoice>().Map(i => i), ct)", "global::Levee.Http.StandInAnswer? Other(global::Levee.Http.StandInRequest request)")]
    [InlineData("SendAsync(ProviderRequest.Post(endpoint, input), static reply => reply.Answer<Invoice>(), ct)", "global::Levee.Http.StandInAnswer? Other(global::Levee.Http.StandInRequest request)")]
    [InlineData("SendAsync(ProviderRequest.Post(\"invoices.find\"), static reply => reply.Answer<Invoice>(), ct)", "global::Levee.Http.StandInAnswer? Other(global::Levee.Http.StandInRequest request)")]
    [InlineData("SendAsync(ProviderRequest.Watch(\"invoices.find\", input), static reply => reply.Answer<Invoice>(), ct)", "global::Levee.Http.StandInAnswer? Other(global::Levee.Http.StandInRequest request)")]
    [InlineData("SendAsync(ProviderRequest.Post(\"invoices.find\", input), reply => Read(reply), ct)", "global::Levee.Http.StandInAnswer? Other(global::Levee.Http.StandInRequest request)")]
    public async Task A_platform_action_connect_doesnt_write_keeps_its_untyped_answer(string send, string member)
    {
        var output = await Compile($$"""
            [Provider("billing", Platform = true)]
            internal sealed class BillingApi(ProviderClient<BillingApi> platform)
            {
                [ProviderAction("invoices.other", Acts.Reads)]
                public Task<Result<Invoice>> OtherAsync(Find input, TenantEndpoint endpoint, CancellationToken ct) => platform.{{send}};

                private static Result<Invoice> Read(ProviderReply reply) => reply.Answer<Invoice>();
            }

            internal sealed record Find(string Id);
            internal sealed record Invoice(string Id);

            [StandIn(typeof(BillingApi))]
            internal sealed class BillingStandIn : IBillingApiStandIn;
            """);

        Assert.Empty(output.Errors);
        Assert.Contains(member + " => null;", output.Generated("Levee.StandIns.g.cs"), StringComparison.Ordinal);
    }

    /// <summary>A platform's member answers nothing unless written, so an answer in an earlier shape would be a method nothing calls.</summary>
    [Theory]
    [InlineData("public StandInAnswer Find(StandInRequest request) => StandInAnswer.Json(HttpStatusCode.OK, new Invoice(\"1\"));", "Find(StandInRequest)")]
    [InlineData("public StandInAnswer<Find>? Find(Find input, StandInRequest request) => input;", "Find(Find, StandInRequest)")]
    [InlineData("public StandInItems<Find>? Watch(Find input, StandInRequest request) => StandInItems<Find>.Of(input);", "Watch(Find, StandInRequest)")]
    public async Task A_platforms_answer_in_another_shape_than_its_interface_asks_fails_the_build(string answer, string shown)
    {
        var output = await Compile(Billing + $$"""
            [StandIn(typeof(BillingApi))]
            internal sealed class BillingStandIn : IBillingApiStandIn
            {
                {{answer}}
            }
            """);

        var refused = Assert.Single(output.Errors);
        Assert.Equal("LEVEE213", refused.Id);
        Assert.Contains($"BillingStandIn.{shown} answers nothing: IBillingApiStandIn asks ", refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_answer_in_an_earlier_shape_is_refused_inherited_in_a_scenario_or_answering_the_apps_own_interface()
    {
        var output = await Compile(Billing + """
            internal interface IAnswersFind
            {
                StandInAnswer Find(StandInRequest request);
            }

            internal abstract class Answers : IAnswersFind
            {
                public StandInAnswer Find(StandInRequest request) => StandInAnswer.Json(HttpStatusCode.OK, new Invoice("1"));
            }

            [StandIn(typeof(BillingApi), Scenario = "closed")]
            internal sealed class BillingClosed : Answers, IBillingApiStandIn;
            """);

        Assert.Contains("BillingClosed.Find(StandInRequest) answers nothing", Assert.Single(output.Errors, e => e.Id == "LEVEE213").GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_subscription_asked_with_what_no_generated_file_can_name_keeps_its_untyped_answer()
    {
        var output = await Compile("""
            [Provider("billing", Platform = true)]
            internal sealed class BillingApi(ProviderClient<BillingApi> platform)
            {
                [ProviderAction("invoices.watch", Acts.Reads)]
                public Task<Result<ProviderStream<Invoice>>> WatchAsync(string id, CancellationToken ct) =>
                    platform.StreamAsync(ProviderRequest.Watch("invoices.watch", new { Id = id }), static reply => reply.Items<Invoice>(), ct);
            }

            internal sealed record Invoice(string Id);

            [StandIn(typeof(BillingApi))]
            internal sealed class BillingStandIn : IBillingApiStandIn;
            """);

        Assert.DoesNotContain(output.Errors, e => e.Location.SourceTree?.FilePath.EndsWith("Levee.StandIns.g.cs", StringComparison.Ordinal) == true);
        Assert.Contains("global::Levee.Http.StandInAnswer? Watch(global::Levee.Http.StandInRequest request) => null;", output.Generated("Levee.StandIns.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_answer_its_interface_asks_beside_a_helper_of_its_name_or_one_left_out_builds()
    {
        var output = await Compile(Billing + """
            internal abstract class Helpers
            {
                private protected static bool Find(StandInRequest request, out Invoice invoice)
                {
                    invoice = new Invoice(request.Path);
                    return true;
                }
            }

            [StandIn(typeof(BillingApi))]
            internal sealed class BillingStandIn : Helpers, IBillingApiStandIn
            {
                StandInAnswer<Invoice?>? IBillingApiStandIn.Find(Find input, StandInRequest request) => Find(request, out var found) ? found : null;

                public StandInAnswer<Unit>? Raise(Find input, StandInRequest request) => Unit.Value;

                public StandInAnswer Raise(Guid id) => StandInAnswer.Empty(HttpStatusCode.OK);
            }
            """);

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_subscriptions_input_read_by_hand_is_refused_with_the_member_that_has_it()
    {
        var output = await Compile(Billing + """
            [StandIn(typeof(BillingApi))]
            internal sealed class BillingStandIn : IBillingApiStandIn
            {
                public StandInAnswer Other(StandInRequest request) => StandInAnswer.Json(HttpStatusCode.OK, StandInRegistry.WatchInput<Find>(request));
            }
            """);

        var refused = Assert.Single(output.Errors);
        Assert.Equal("LEVEE020", refused.Id);
        Assert.Contains("StandInRegistry.WatchInput reads what a platform's subscription was asked with by hand", refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stand_in_that_doesnt_implement_its_providers_interface_doesnt_build()
    {
        var output = await Compile(Zip + """

            [StandIn(typeof(ZipApi))]
            internal sealed class ZipStandIn
            {
                public StandInAnswer<ZipPlace> Find(StandInRequest request) => new ZipPlace("Springfield");
            }
            """);

        Assert.Contains(output.Errors, e => e.Id == "CS0311");
    }

    [Fact]
    public async Task An_action_with_its_own_read_a_stream_and_an_sdk_call_are_answered_as_the_wire_carries_them()
    {
        var output = await Compile("""
            [Provider("acme")]
            internal sealed class AcmeApi(ProviderClient<AcmeApi> acme)
            {
                [ProviderAction("parts.find", Acts.Reads)]
                public Task<Result<AcmePart?>> FindAsync(string number, CancellationToken ct) =>
                    acme.SendAsync(ProviderRequest.Get($"parts/{Uri.EscapeDataString(number)}"), reply => reply.Status switch
                    {
                        HttpStatusCode.OK => reply.Read<AcmePart>().Map<AcmePart?>(p => p),
                        HttpStatusCode.NotFound => Result<AcmePart?>.Success(null),
                        _ => reply.Unexpected(),
                    }, ct);

                [ProviderAction("replies.stream", Acts.Reads)]
                public Task<Result<ProviderStream<AcmeDelta>>> ReplyAsync(AcmePrompt prompt, CancellationToken ct) =>
                    acme.StreamAsync<AcmeDelta>(ProviderRequest.Post("replies", prompt), ct);

                [ProviderAction("notes.put", Acts.Idempotently)]
                public Task<Result<Unit>> PutAsync(AcmeNote note, CancellationToken ct) =>
                    acme.SendAsync<Unit>(ProviderRequest.Put($"notes/{Uri.EscapeDataString(note.Id)}", note), ct);
            }

            internal sealed record AcmePart(string Number);

            internal sealed record AcmePrompt(string Text);

            internal sealed record AcmeDelta(string Text);

            internal sealed record AcmeNote(string Id, string Text);

            [StandIn(typeof(AcmeApi))]
            internal sealed class AcmeStandIn : IAcmeApiStandIn
            {
                public StandInAnswer Find(StandInRequest request) => StandInAnswer.Json(HttpStatusCode.OK, new AcmePart("1"));

                public StandInAnswer Reply(StandInRequest request) => StandInAnswer.Events("{\"text\":\"Hi\"}");

                public StandInAnswer<Unit> Put(StandInRequest request) => Unit.Value;
            }
            """);

        Assert.Empty(output.Errors);
    }

    [Theory]
    [InlineData("UnitTest")]
    [InlineData("PipelineTest")]
    [InlineData("BrowserTest")]
    [InlineData("TestSupport")]
    public async Task A_test_projects_provider_is_held_to_nothing_and_has_no_stand_in_interface(string role)
    {
        var output = await Compile(Zip, role: role);

        Assert.DoesNotContain(output.Errors, e => e.Id is "LEVEE205" or "LEVEE206" or "LEVEE207");
        Assert.DoesNotContain(output.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.StandIns.g.cs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_way_none_of_the_six_name_fails_the_build_stand_in_or_not()
    {
        var output = await Compile(Zip.Replace("[Provider(\"zip_lookup\")]", "[Provider(\"zip_lookup\", Dev = (DevUses)42)]", StringComparison.Ordinal) + "\n" + ZipStandIn);

        Assert.Contains("ZipApi ([Provider(\"zip_lookup\")]) declares (DevUses)42, which isn't one of the six ways",
            Assert.Single(output.Errors, e => e.Id == "LEVEE205").GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_public_providers_stand_in_interface_over_its_internal_records_builds()
    {
        var output = await Compile(Zip.Replace("internal sealed class ZipApi", "public sealed class ZipApi", StringComparison.Ordinal)
            .Replace("public Task<Result<ZipPlace>> FindAsync", "internal Task<Result<ZipPlace>> FindAsync", StringComparison.Ordinal)
            .Replace("[Provider(\"zip_lookup\")]", "[Provider(\"zip_lookup\", Dev = DevUses.Off)]", StringComparison.Ordinal));

        Assert.Empty(output.Errors);
        Assert.Contains("internal interface IZipApiStandIn", output.Generated("Levee.StandIns.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_answer_the_stand_ins_interface_cant_name_is_answered_in_the_wires_form()
    {
        var output = await Compile("""
            [Provider("zip_lookup", Dev = DevUses.Off)]
            public sealed class ZipApi(ProviderClient<ZipApi> zips)
            {
                [ProviderAction("zips.find", Acts.Reads)]
                internal async Task<Result<string>> FindAsync(string zip, CancellationToken ct) =>
                    (await zips.SendAsync<Wire>(ProviderRequest.Get($"zips/{Uri.EscapeDataString(zip)}"), ct)).Map(w => w.City);

                private sealed record Wire(string City);
            }
            """);

        Assert.Empty(output.Errors);
        Assert.Contains("global::Levee.Http.StandInAnswer Find(global::Levee.Http.StandInRequest request);", output.Generated("Levee.StandIns.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_local_answer_is_answered_in_the_wires_form()
    {
        var output = await Compile("""
            [Provider("zip_lookup", Dev = DevUses.Off)]
            file sealed class ZipApi(ProviderClient<ZipApi> zips)
            {
                [ProviderAction("zips.find", Acts.Reads)]
                public async Task<Result<string>> FindAsync(string zip, CancellationToken ct) =>
                    (await zips.SendAsync<Wire>(ProviderRequest.Get($"zips/{Uri.EscapeDataString(zip)}"), ct)).Map(w => w.City);
            }

            [Provider("zip_places", Dev = DevUses.Off)]
            internal sealed class ZipPlaces(ProviderClient<ZipPlaces> zips)
            {
                [ProviderAction("zips.place", Acts.Reads)]
                public async Task<Result<string>> PlaceAsync(string zip, CancellationToken ct) =>
                    (await zips.SendAsync<Wire>(ProviderRequest.Get($"places/{Uri.EscapeDataString(zip)}"), ct)).Map(w => w.City);
            }

            file sealed record Wire(string City);
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Contains("global::Levee.Http.StandInAnswer Place(global::Levee.Http.StandInRequest request);", output.Generated("Levee.StandIns.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_answer_nested_in_a_type_constructed_of_a_file_local_one_is_answered_in_the_wires_form()
    {
        var output = await Compile("""
            [Provider("zip_places", Dev = DevUses.Off)]
            internal sealed class ZipPlaces(ProviderClient<ZipPlaces> zips)
            {
                [ProviderAction("zips.place", Acts.Reads)]
                public async Task<Result<string>> PlaceAsync(string zip, CancellationToken ct) =>
                    (await zips.SendAsync<Box<Wire>.Place>(ProviderRequest.Get($"places/{Uri.EscapeDataString(zip)}"), ct)).Map(p => p.City);
            }

            internal static class Box<T>
            {
                internal sealed record Place(string City);
            }

            file sealed record Wire(string City);
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Contains("global::Levee.Http.StandInAnswer Place(global::Levee.Http.StandInRequest request);", output.Generated("Levee.StandIns.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_explicit_implementation_isnt_an_action_as_a_send_from_it_finds_none()
    {
        var output = await Compile("""
            internal interface IAddressBook
            {
                Task<Result<ZipPlace>> FindAsync(string zip, CancellationToken ct);
            }

            [Provider("letters")]
            internal sealed class LettersApi(ProviderClient<LettersApi> letters) : IAddressBook
            {
                [ProviderAction("letters.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
                public Task<Result<Unit>> SendAsync(Letter letter, [SendId] string key, CancellationToken ct) =>
                    letters.SendAsync<Unit>(ProviderRequest.Post("letters", letter).WithIdempotencyKey(key), ct);

                [ProviderAction("addresses.find", Acts.Reads)]
                Task<Result<ZipPlace>> IAddressBook.FindAsync(string zip, CancellationToken ct) => Task.FromResult(Result<ZipPlace>.Success(new ZipPlace(zip)));
            }

            internal sealed record Letter(string To);

            internal sealed record ZipPlace(string City);
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE205");
    }

    [Fact]
    public async Task An_inherited_static_isnt_an_action_as_a_send_from_it_finds_none()
    {
        var output = await Compile("""
            internal abstract class Lettering
            {
                [ProviderAction("letters.count", Acts.Reads)]
                public static Task<Result<Unit>> CountAsync(CancellationToken ct) => Task.FromResult(Result<Unit>.Success(Unit.Value));
            }

            [Provider("letters")]
            internal sealed class LettersApi(ProviderClient<LettersApi> letters) : Lettering
            {
                [ProviderAction("letters.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
                public Task<Result<Unit>> SendAsync(Letter letter, [SendId] string key, CancellationToken ct) =>
                    letters.SendAsync<Unit>(ProviderRequest.Post("letters", letter).WithIdempotencyKey(key), ct);
            }

            internal sealed record Letter(string To);
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE205");
    }

    private const string Inheriting = """
        internal abstract class Lookups<TClient>(ProviderClient<TClient> client)
            where TClient : class
        {
            protected ProviderClient<TClient> Client { get; } = client;

            [ProviderAction("addresses.lookup", Acts.Reads)]
            public Task<Result<ZipPlace>> LookupAsync(string zip, CancellationToken ct) => Client.SendAsync<ZipPlace>(ProviderRequest.Get($"addresses/{zip}"), ct);
        }

        [Provider("letters")]
        internal sealed class LettersApi(ProviderClient<LettersApi> letters) : Lookups<LettersApi>(letters)
        {
            [ProviderAction("letters.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
            public Task<Result<Unit>> SendAsync(Letter letter, [SendId] string key, CancellationToken ct) =>
                Client.SendAsync<Unit>(ProviderRequest.Post("letters", letter).WithIdempotencyKey(key), ct);
        }

        internal sealed record Letter(string To);

        internal sealed record ZipPlace(string City);
        """;

    [Fact]
    public async Task An_inherited_action_that_isnt_a_delivery_needs_the_stand_in_as_the_host_does()
    {
        var output = await Compile(Inheriting);

        Assert.Contains("LettersApi ([Provider(\"letters\")]) declares nothing for Development, and no stand-in in this project answers it",
            Assert.Single(output.Errors, e => e.Id == "LEVEE205").GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_inherited_actions_stand_in_answers_it_beside_the_providers_own()
    {
        var output = await Compile(Inheriting + """

            [StandIn(typeof(LettersApi))]
            internal sealed class LettersStandIn : ILettersApiStandIn
            {
                public StandInAnswer<ZipPlace> Lookup(StandInRequest request) => new ZipPlace("Springfield");
            }
            """);

        // A send from an inherited method is LEVEE023's to refuse; what the stand-in is held to is the same set the Host's start reads.
        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE205" || e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Contains("\"addresses.lookup\" =>", output.Generated("Levee.StandIns.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stand_in_registered_by_hand_through_its_generated_registration_is_refused()
    {
        var output = await Compile(Zip + "\n" + ZipStandIn + """

            public static class Wiring
            {
                public static void Add(Microsoft.Extensions.DependencyInjection.IServiceCollection services) =>
                    IZipApiStandIn.AddStandIn<ZipStandIn>(services, "named");
            }
            """);

        Assert.Contains("IZipApiStandIn.AddStandIn registers a stand-in by hand",
            Assert.Single(output.Errors, e => e.Id == "LEVEE020").GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Dev = DevUses.Sandbox")]
    [InlineData("Dev = DevUses.Local")]
    [InlineData("Dev = DevUses.Off")]
    [InlineData("Dev = DevUses.Real, Because = \"Acme's sandbox values every address the same\"")]
    public async Task A_provider_that_says_another_way_needs_no_stand_in(string way)
    {
        var output = await Compile(Zip.Replace("[Provider(\"zip_lookup\")]", $"[Provider(\"zip_lookup\", {way})]", StringComparison.Ordinal));

        Assert.Empty(output.Errors);
    }

    private const string Pixel = """
        [Provider("acme_pixel", Dev = DevUses.Drop)]
        internal sealed class AcmePixelApi(ProviderClient<AcmePixelApi> pixel)
        {
            [ProviderAction("visits.track", Acts.Idempotently)]
            public Task<Result<Unit>> TrackAsync(AcmeVisit visit, CancellationToken ct) =>
                pixel.SendAsync<Unit>(ProviderRequest.Put($"visits/{Uri.EscapeDataString(visit.Id)}", visit), ct);
            {0}
        }

        internal sealed record AcmeVisit(string Id, string Page);

        internal sealed record AcmeVisits(int Count);
        """;

    [Fact]
    public async Task A_dropped_provider_whose_every_action_answers_nothing_builds()
    {
        var output = await Compile(Pixel.Replace("{0}", "", StringComparison.Ordinal));

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_dropped_provider_with_an_action_that_answers_fails_the_build()
    {
        var output = await Compile(Pixel.Replace("{0}", """
            [ProviderAction("visits.count", Acts.Reads)]
            public Task<Result<AcmeVisits>> CountAsync(CancellationToken ct) => pixel.SendAsync<AcmeVisits>(ProviderRequest.Get("visits/count"), ct);
            """, StringComparison.Ordinal));

        var refused = Assert.Single(output.Errors);
        Assert.Equal("LEVEE206", refused.Id);
        Assert.Contains("its action CountAsync answers AcmeVisits", refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_dropped_providers_sdk_call_fails_the_build()
    {
        var output = await Compile(Pixel.Replace("{0}", """
            [ProviderAction("visits.flush", Acts.Idempotently)]
            public Task<Result<Unit>> FlushAsync(CancellationToken ct) => pixel.SendAsync<Unit>(async t => { await Task.Yield(); return Unit.Value; }, ct);
            """, StringComparison.Ordinal));

        Assert.Contains("is sent through its vendor's SDK", Assert.Single(output.Errors, e => e.Id == "LEVEE206").GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Dev = DevUses.Real")]
    [InlineData("Dev = DevUses.Real, Because = \" \"")]
    public async Task Development_reaching_the_real_vendor_without_saying_why_fails_the_build(string way)
    {
        var output = await Compile(Zip.Replace("[Provider(\"zip_lookup\")]", $"[Provider(\"zip_lookup\", {way})]", StringComparison.Ordinal));

        Assert.Equal("LEVEE207", Assert.Single(output.Errors).Id);
    }
}
