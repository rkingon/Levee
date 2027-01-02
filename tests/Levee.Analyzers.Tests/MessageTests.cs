using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Analyzers.Tests;

/// <summary>The build output is the instructions an agent reads: every rule says the fix and where the long form is.</summary>
public sealed class MessageTests
{
    private static readonly DiagnosticDescriptor[] Rules = [.. typeof(OperationGenerator).Assembly.GetType("Levee.Analyzers.Descriptors")!
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => f.GetValue(null)).OfType<DiagnosticDescriptor>()];

    private static readonly string Docs = typeof(OperationGenerator).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "LeveeDocs").Value!;

    // Whose fix depends on what was found, supplied at the call site.
    private static readonly string[] FixFromCallSite = ["LEVEE008", "LEVEE011", "LEVEE104", "LEVEE108", "LEVEE115", "LEVEE119", "LEVEE120", "LEVEE122"];

    public static TheoryData<string> Ids() => [.. Rules.Select(r => r.Id).Distinct()];

    [Theory]
    [MemberData(nameof(Ids))]
    public void Every_rule_names_its_fix_and_its_explanation(string id)
    {
        // A rule may say different things for different findings: each message is held to it.
        foreach (var rule in Rules.Where(r => r.Id == id))
        {
            var message = rule.MessageFormat.ToString(CultureInfo.InvariantCulture);
            // The site builds one page per section of docs/rules.md, slugged by the lowercased id, in the build's version's docs.
            Assert.Equal($"{Docs}rules/{id.ToLowerInvariant()}/", rule.HelpLinkUri);
            Assert.EndsWith($"(dotnet levee explain {id})", message, StringComparison.Ordinal);
            Assert.True(FixFromCallSite.Contains(id) || message.Contains("Fix: ", StringComparison.Ordinal), message);
        }
    }

    [Fact]
    public void A_writes_idempotency_names_the_conventional_answer_first_and_None_last()
    {
        var fix = Fix("LEVEE105", "but not its idempotency");

        Assert.Contains("(IVersionedOperation) is Idempotent", fix, StringComparison.Ordinal);
        Assert.Contains("a create whose caller picks the id is Conflicts", fix, StringComparison.Ordinal);
        Assert.Contains("None only for a write that must never run twice, never a job", fix, StringComparison.Ordinal);
        Assert.True(fix.IndexOf("None", StringComparison.Ordinal) > fix.IndexOf("Conflicts", StringComparison.Ordinal), fix);
    }

    [Fact]
    public void A_write_held_to_a_root_it_read_is_told_to_declare_its_write_or_hold_nothing()
    {
        var fix = Fix("LEVEE114", "a root it read");

        Assert.Contains("declare Effects = Effects.Write and its Idempotency", fix, StringComparison.Ordinal);
        Assert.Contains("an operation only answering what it read implements none", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_read_secret_tells_the_two_marks_apart()
    {
        var fix = Fix("LEVEE116");

        Assert.Contains("[property: Personal]", fix, StringComparison.Ordinal);
        Assert.Contains("answered only by the write that makes it", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Tool_is_referenced_by_nothing_that_ships_and_a_pipeline_test_may_run_its_verbs()
    {
        var message = Rules.Single(r => r.Id == "LEVEE017").MessageFormat.ToString(CultureInfo.InvariantCulture);

        Assert.Contains("that nothing that ships references; a pipeline test may, to run its verbs in process.", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Projections_caller_and_a_Tools_composition_name_their_conventional_shapes()
    {
        var messages = Rules.Select(r => r.MessageFormat.ToString(CultureInfo.InvariantCulture)).ToList();

        Assert.Contains(messages, m => m.Contains("in a Projection project", StringComparison.Ordinal)
            && m.Contains("<YourMapExtension>(this IEndpointRouteBuilder endpoints, Func<HttpContext, ValueTask<Principal>> caller)", StringComparison.Ordinal)
            && m.Contains("a principal scoped to what it opens (<YourLinkPrincipal> for a link)", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("which a Tool may not use", StringComparison.Ordinal)
            && m.Contains("call only the Composition's registration on IServiceCollection (services.<YourRegistration>()), never its mapping (app.<YourMapping>())", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("LEVEE012", "does I/O of its own in a Web project")]
    [InlineData("LEVEE008", "which reaches the database or the queue")]
    public void A_webs_own_IO_is_told_to_send_through_its_client(string id, string saying)
    {
        var fix = Fix(id, saying);

        Assert.StartsWith("Fix: ", fix, StringComparison.Ordinal);
        Assert.Contains("through the LeveeClient", fix, StringComparison.Ordinal);
        Assert.Contains("({1}, a DelegatingHandler added to what that returns", fix, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "Fix: send the operation that does it through the LeveeClient the web registers (using Levee.Generated; then services.AddLeveeClient(LeveeWebCatalog.Catalog, http => http.BaseAddress = <YourPlatformUri>), a DelegatingHandler")]
    [InlineData(false, "(services.AddLeveeClient(catalog, http => http.BaseAddress = <YourPlatformUri>) in a method taking OperationCatalog catalog, each web passing its LeveeWebCatalog.Catalog, a DelegatingHandler")]
    public async Task A_webs_client_is_registered_with_its_own_catalog_and_a_shared_projects_with_the_one_its_web_passes(bool exe, string registration)
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Web", Exe: exe), """
            public static class Calls
            {
                public static object Go() => new System.Net.Http.HttpClient();
                public static void Main() { }
            }
            """, "App.Site", GeneratorTests.Levee, MetadataReference.CreateFromFile(typeof(global::Levee.Client.LeveeClient).Assembly.Location));

        Assert.Contains(registration, Shown(Assert.Single(output.Errors, d => d.Id == "LEVEE012")), StringComparison.Ordinal);
    }

    [Fact]
    public void A_web_that_serves_the_catalog_is_told_its_clients_registration_as_the_web_it_is() =>
        Assert.Contains("through Levee.Client ({1})", Fix("LEVEE002", "projects the catalog through an in-process Dispatcher"), StringComparison.Ordinal);

    [Fact]
    public void A_webs_package_is_told_where_a_vendor_a_pure_library_and_a_browser_script_go()
    {
        var fix = Fix("LEVEE008", "a web is ASP.NET Core");

        Assert.Contains("a port in Application an Adapter implements, and the web sends the operation whose handler takes it through the LeveeClient", fix, StringComparison.Ordinal);
        Assert.Contains("(no I/O: Markdig, Humanizer) goes in <LeveeAllowedReferences>", fix, StringComparison.Ordinal);
        Assert.Contains("a browser script (Stripe.js) is the page's, outside this rule", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_web_that_serves_the_catalog_is_told_it_is_a_Host()
    {
        var fix = Fix("LEVEE002", "projects the catalog through an in-process Dispatcher");

        Assert.Contains("a web reaches the platform through Levee.Client", fix, StringComparison.Ordinal);
        Assert.Contains("a process that serves /ops or MCP is a Host", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_jobs_end_written_by_hand_is_told_Levees_jobs_record_it()
    {
        var message = Rules.Single(r => r.Id == "LEVEE004" && r.MessageFormat.ToString(CultureInfo.InvariantCulture).Contains("row-level security", StringComparison.Ordinal))
            .MessageFormat.ToString(CultureInfo.InvariantCulture);

        Assert.Contains("a job's end (levee_job_end_*, levee.job_end)", message, StringComparison.Ordinal);
        Assert.Contains("a vendor's delivery (levee_inbound_*, levee.inbound)", message, StringComparison.Ordinal);
        Assert.Contains("Levee records a job's end (IDiscardedAs<TDiscard>)", Fix("LEVEE004", "row-level security"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_webhooks_function_called_by_hand_is_told_IWebhooks_reaches_it()
    {
        var message = Rules.Single(r => r.Id == "LEVEE004" && r.MessageFormat.ToString(CultureInfo.InvariantCulture).Contains("row-level security", StringComparison.Ordinal))
            .MessageFormat.ToString(CultureInfo.InvariantCulture);

        Assert.Contains("a tenant's webhooks (levee_webhook_*)", message, StringComparison.Ordinal);
        Assert.Contains("a tenant's webhooks are managed through IWebhooks and sent by Levee's job", Fix("LEVEE004", "row-level security"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_web_is_named_where_it_reaches_the_platform_and_takes_the_clock()
    {
        Assert.Contains("a Client or a Web sends its operations through the LeveeClient", Fix("LEVEE002", "it may reference only"),
            StringComparison.Ordinal);
        Assert.Contains("a Client or a Web sends the operation whose handler takes the port", Fix("LEVEE002", "Levee.Http, the provider client"), StringComparison.Ordinal);
        Assert.Contains("Only Composition, a Host, a Tool or a Web uses TimeProvider.System", Fix("LEVEE003", "uses TimeProvider.System"), StringComparison.Ordinal);
    }

    [Fact]
    public void An_effect_outside_the_platform_is_held_to_Idempotent_by_how_Levee_Http_acts()
    {
        var fix = Fix("LEVEE105", "acts outside the platform");

        Assert.StartsWith("Fix: declare Idempotency = Idempotency.Idempotent", fix, StringComparison.Ordinal);
        Assert.Contains("the vendor's idempotency key from this operation's input", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_check_that_acts_is_told_where_acting_belongs()
    {
        var fix = Fix("LEVEE117", "and what it would send, enqueue, cancel or call");

        Assert.Contains("send, enqueue, cancel jobs and call vendors from the handler of the operation that does it", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_cancel_by_SQL_is_told_to_cancel_through_IJobs_from_the_write()
    {
        var fix = Fix("LEVEE022", "which IJobs.CancelAsync alone calls");

        Assert.StartsWith("Fix: await jobs.CancelAsync(<yourJobId>, ct) in the handler of the write that makes the job pointless", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_check_that_looks_services_up_is_told_to_take_what_it_reads()
    {
        var fix = Fix("LEVEE117", "resolves services by type as it runs");

        Assert.StartsWith("Fix: take what the check reads as its constructor's parameters", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_check_reaching_what_acts_through_a_port_is_told_what_the_adapter_holds()
    {
        var fix = Fix("LEVEE117", "through a port's adapter its own project doesn't see");

        Assert.StartsWith("Fix: the port's adapter reads, holding nothing that sends, enqueues or resolves services", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_vendor_key_is_told_what_to_write_it_of_and_where()
    {
        var made = Fix("LEVEE023", "which isn't what the action was handed");
        var missing = Fix("LEVEE023", "isn't written in the send with one");

        // A key of the thing's id alone makes every send about it one act: the second is answered as the first.
        Assert.StartsWith("Fix: take the key as a parameter of the action, a send id naming the one send it's for ([SendId] string sendId, then WithIdempotencyKey(sendId)", made, StringComparison.Ordinal);
        Assert.Contains("or SendAsync(<yourSdkCall>, sendId, ct) for an SDK's call): give each intended send its own stable key, made of what durably names it (an entity and its period, the event that calls for it) and kept in the input of the job that sends", made, StringComparison.Ordinal);
        Assert.Contains("the entity's id alone only for an action meant once per entity, ever", made, StringComparison.Ordinal);
        Assert.Contains("the action's other parameters", made, StringComparison.Ordinal);
        Assert.Contains("{1}.SendAsync(ProviderRequest.Post(\"<your-path>\", <yourBody>).WithIdempotencyKey(<yourSendId>), ct)", missing, StringComparison.Ordinal);
        Assert.DoesNotContain("orderId", made + missing, StringComparison.Ordinal);
    }

    [Fact]
    public void A_vendor_key_of_no_send_id_is_told_to_mark_it_where_its_carried()
    {
        var fix = Fix("LEVEE023", "reads no parameter marked as a send id");

        Assert.StartsWith("Fix: mark the parameter the key is made of, {2}, and the port's the adapter passes it from", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_send_id_made_on_its_way_is_told_to_pass_on_the_one_it_was_handed()
    {
        var made = Fix("LEVEE130", "and it isn't one {0} was handed");
        var rewritten = Fix("LEVEE130", "which it {2}");
        var handler = Fix("LEVEE130", "made in the handler that sends");

        Assert.StartsWith("Fix: take it as a parameter marked as one, [SendId] {4} {5}, and pass it on as handed (a Guid as its text, <yourSendId>.ToString(), where text is taken), never written", made, StringComparison.Ordinal);
        Assert.Contains("an adapter passes on the one its port marks", made, StringComparison.Ordinal);
        // One fix for both: what's passed on is a marked parameter, as handed.
        Assert.StartsWith("Fix: take it as a parameter marked as one, [SendId] {3} {1}, and pass it on as handed, never written", rewritten, StringComparison.Ordinal);
        Assert.StartsWith("Fix: carry it in {4}, made by the operation that decides to send, and pass {5}.<YourSendId>", handler, StringComparison.Ordinal);
    }

    [Fact]
    public void A_send_id_a_port_or_a_delegate_drops_is_told_where_the_mark_goes()
    {
        var port = Fix("LEVEE130", "which doesn't mark {1}");
        var converted = Fix("LEVEE130", "a call through the delegate");

        // The implementation's mark is no provenance: the port's is the one its callers are held by.
        Assert.StartsWith("Fix: mark it on the port's method, [SendId] {5} {1} on {4}", port, StringComparison.Ordinal);
        // Calling it where the id is in hand first; a delegate only of a type that marks it, written whole from the method's own parameters.
        Assert.StartsWith("Fix: call {1} where the send id is in hand; or declare a delegate that marks it, delegate {4} <YourSender>({5});", converted, StringComparison.Ordinal);
    }

    [Fact]
    public void An_action_done_once_sent_without_its_read_is_told_to_send_it_with_its_read()
    {
        var fix = Fix("LEVEE023", "sends without the read that says whether an earlier send of its key landed");

        Assert.StartsWith("Fix: {1}.SendAsync(<yourRequest>, ct => <yourLandedRead>(<yourSendId>, ct), ct)", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_vendor_key_made_of_a_parameter_the_action_writes_is_told_to_leave_it_as_handed()
    {
        var fix = Fix("LEVEE023", "which it {2}");

        Assert.StartsWith("Fix: take a key's parameters by value and never write them or their members in the action", fix, StringComparison.Ordinal);
        Assert.Contains("(WithIdempotencyKey({1}), or SendAsync(<yourSdkCall>, {1}, ct) for an SDK's call)", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_vendor_key_that_may_read_another_each_run_is_told_what_can_hold_it()
    {
        var fix = Fix("LEVEE023", "which may read another each run");

        Assert.StartsWith("Fix: take the stable key as a parameter", fix, StringComparison.Ordinal);
        Assert.Contains("public sealed record {2}(string {3})", fix, StringComparison.Ordinal);
        Assert.Contains("so {1} reads one (WithIdempotencyKey({1}), or SendAsync(<yourSdkCall>, {1}, ct) for an SDK's call)", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_vendors_sdk_is_told_to_take_the_transport_straight_and_to_key_and_read_its_calls_in_an_action()
    {
        var kept = Fix("LEVEE023", "keeps or uses the transport");
        var keyless = Fix("LEVEE023", "makes its SDK call with none");
        var once = Fix("LEVEE023", "makes its SDK call without the read");
        var transient = Fix("LEVEE023", "'s SDK call answers Error.Unavailable");

        Assert.Contains("new <YourSdkClient>(<yourClient>.Transport())", kept, StringComparison.Ordinal);
        Assert.Contains("=> <yourClient>.Transport() from the SDK's HTTP client factory", kept, StringComparison.Ordinal);
        Assert.Contains("{1}.SendAsync<YourSdkResult>(async (key, t) => await <yourSdkCall>(key, t), <yourSendId>, ct)", keyless, StringComparison.Ordinal);
        Assert.Contains("{1}.SendAsync<YourSdkResult>(async t => await <yourSdkCall>(t), <yourSendId>, ct => <yourLandedRead>(<yourSendId>, ct), ct)", once, StringComparison.Ordinal);
        Assert.Contains("declare it [ProviderAction(\"{2}\", Acts.ByKey)] instead: {1}.SendAsync<YourSdkResult>(async (key, t) =>", once, StringComparison.Ordinal);
        Assert.Contains("Error.Unavailable(\"<your-area>.<your-reason>\", \"<your-message>\", <yourRetryAfter>)", transient, StringComparison.Ordinal);
        // The SDK's call is handed no reply: a refusal it reads is answered by what it is.
        Assert.DoesNotContain("reply.", transient, StringComparison.Ordinal);
    }

    [Fact]
    public void A_vendor_key_named_in_two_places_is_told_to_keep_the_one_the_vendor_documents()
    {
        var fix = Fix("LEVEE023", "names its key in more than one place");

        Assert.StartsWith("Fix: keep the one the vendor's reference documents for this endpoint", fix, StringComparison.Ordinal);
        Assert.Contains("[ProviderAction(\"{2}\", Acts.ByKey, KeyHeader = \"<Your-Key-Header>\")], KeyQuery = \"<your_key_parameter>\" or KeyMember = \"<your_key_member>\"", fix,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_vendor_key_the_culture_writes_is_told_what_to_write_it_of()
    {
        var fix = Fix("LEVEE023", "which the culture writes");

        Assert.Contains("text, a Guid, a bool, a char or an unsigned integer, with no format in a hole", fix, StringComparison.Ordinal);
        Assert.Contains("take anything else as a string the caller made", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void An_improvised_event_is_told_to_declare_the_record_and_track_that()
    {
        var fix = Fix("LEVEE119", "context.Track is handed");

        Assert.StartsWith("Fix: declare it in Contracts, [ProductEvent] public sealed record {2}({3})", fix, StringComparison.Ordinal);
        Assert.Contains("{4}.Track(new {2}({5}))", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_committed_secret_is_told_where_a_secret_is_set_instead()
    {
        var fix = Fix("LEVEE037");

        Assert.StartsWith("Fix: leave it empty here", fix, StringComparison.Ordinal);
        Assert.Contains("set it in the environment ({2})", fix, StringComparison.Ordinal);
        Assert.Contains("in Development dotnet user-secrets set {1} <YourValue>", fix, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_setting_read_by_names_fix_pastes_into_a_record_that_binds()
    {
        const string Reader = "using Microsoft.Extensions.Configuration;\nnamespace App.Application;\npublic sealed class Trials(IConfiguration configuration)\n{\n    public string? Days => configuration[\"Trials:Days\"];\n}";
        var refused = await Compile("Application", Reader, GeneratorTests.Configuration);

        var record = Pasted(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE039")), @"settings record, (?<code>\[Settings\(""Trials""\)\] internal sealed record <YourSettings>\(<YourType> Days\))",
            ("<YourSettings>", "TrialSettings"), ("<YourType>", "int"));
        var output = await Compile("Application", "namespace App.Application;\n" + record + ";\ninternal sealed class Trials(TrialSettings trials) { public int Days => trials.Days; }");

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_settings_records_fixes_paste_into_records_that_bind()
    {
        const string Record = "using Microsoft.Extensions.DependencyInjection;\nnamespace App.Adapters;\n[Settings(\"Acme\")] {0}(Uri Url, [property: Secret] string Key);";
        var refused = await Compile("Adapter", Record.Replace("{0}", "internal sealed record AcmeSettings", StringComparison.Ordinal));

        var partial = Pasted(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE120")), @"Fix: declare it partial, (?<code>internal sealed partial record AcmeSettings)");
        var output = await Compile("Adapter", Record.Replace("{0}", partial, StringComparison.Ordinal));

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_sealed_records_fix_pastes_into_a_credential_that_seals_clean()
    {
        const string Domain = "namespace App.Domain;\n{0};\npublic sealed class Holder\n{{\n    public Sealed<AcmeKey>? Key {{ get; private set; }}\n}}";
        var refused = await Compile("Domain", string.Format(CultureInfo.InvariantCulture, Domain, "public sealed record AcmeKey(string Account, string Key)"));

        var credential = Pasted(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE125")),
            @"Fix: (?<code>\[Credential\] public sealed partial record AcmeKey\(string <YourAccount>, \[property: Secret\] string <YourKey>\))",
            ("<YourAccount>", "Account"), ("<YourKey>", "Key"));
        var output = await Compile("Domain", string.Format(CultureInfo.InvariantCulture, Domain, credential));

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_missing_terms_fix_pastes_into_the_vocabulary_and_builds_clean()
    {
        const string Contracts = "[assembly: Vocabulary(typeof(App.Contracts.Words), Required = true)]\nnamespace App.Contracts;\n"
            + "public static class Words\n{{\n    {0}\n}}\n[Operation(\"people.find\", \"member\", Platform = true)]\npublic sealed record FindPerson(string Nickname) : IOperation<int>;";
        var refused = await Compile("Contracts", string.Format(CultureInfo.InvariantCulture, Contracts, ""));

        var term = Pasted(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE122")), @"Fix: add the term to Words, (?<code>public const string Nickname = ""<YourDescription>"");",
            ("<YourDescription>", "What friends call them."));
        var output = await Compile("Contracts", string.Format(CultureInfo.InvariantCulture, Contracts, term + ";"));

        Assert.Empty(output.Errors);
    }

    /// <summary>A member named by a keyword, or written under a name with a quote in it, still pastes as C#.</summary>
    [Theory]
    [InlineData("string @event", @"(?<code>public const string @event = ""<YourDescription>"");")]
    [InlineData("[property: System.Text.Json.Serialization.JsonPropertyName(\"say\\\"when\")] string Said",
        @"(?<code>\[JsonPropertyName\(""say\\""when""\)\] public const string Said = ""<YourDescription>"");")]
    public async Task A_missing_terms_fix_is_CSharp_whatever_the_member_is_named(string member, string pattern)
    {
        const string Contracts = "using System.Text.Json.Serialization;\n[assembly: Vocabulary(typeof(App.Contracts.Words), Required = true)]\nnamespace App.Contracts;\n"
            + "public static class Words\n{{\n    {0}\n}}\n[Operation(\"people.find\", \"member\", Platform = true)]\npublic sealed record FindPerson({1}) : IOperation<int>;";
        var refused = await Compile("Contracts", string.Format(CultureInfo.InvariantCulture, Contracts, "", member));

        var term = Pasted(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE122")), pattern, ("<YourDescription>", "What it says."));
        var output = await Compile("Contracts", string.Format(CultureInfo.InvariantCulture, Contracts, term + ";", member));

        Assert.Empty(output.Errors);
    }

    [Fact]
    public void An_events_name_compared_by_hand_is_told_to_ask_by_type()
    {
        var fix = Fix("LEVEE119", "a name written by hand");

        Assert.StartsWith("Fix: ask by type, {2}.Is<{3}>()", fix, StringComparison.Ordinal);
        Assert.Contains("o.Filter.On<{3}>()", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_webs_rules_name_the_conventional_shape()
    {
        Assert.Contains("export default class <YourTag> extends LeveeElement", Fix("LEVEE025", "makes this web interactive"), StringComparison.Ordinal);
        Assert.Contains("[Fragment(\"/<your-route>\")] on a component) that <HxRegion Get=\"@<YourFragment>.For(<YourRouteValues>)\"> fetches", Fix("LEVEE025", "makes this web interactive"), StringComparison.Ordinal);
        Assert.Contains("app.MapLeveeWeb<App>()", Fix("LEVEE025", "Razor Pages or MVC view"), StringComparison.Ordinal);
        Assert.StartsWith("Fix: render {1} at once, its stream rendering gone", Fix("LEVEE025", "streams its render"), StringComparison.Ordinal);
        Assert.Contains("<HxRegion Get=\"@<YourFragment>.For(<YourRouteValues>)\"><p>Loading</p></HxRegion>", Fix("LEVEE025", "streams its render"), StringComparison.Ordinal);
        Assert.Contains("@inherits Fragment<YourData> and its LoadAsync", Fix("LEVEE025", "streams its render"), StringComparison.Ordinal);
        Assert.Contains("ui/src/main.css, under @layer components", Fix("LEVEE026", "is scoped CSS"), StringComparison.Ordinal);
        Assert.Contains("@import \"{2}\";", Fix("LEVEE026", "a stylesheet, from a script"), StringComparison.Ordinal);
        Assert.StartsWith("Fix: add ui/src/elements/{0}.ts (in the shared Web project when several webs show it), export default class {2} extends LeveeElement", Fix("LEVEE027", "nothing ever defines it"), StringComparison.Ordinal);
        Assert.Contains("connected(signal)", Fix("LEVEE028"), StringComparison.Ordinal);
        Assert.Contains("this.on({1}, {2}, {3})", Fix("LEVEE033", "outlives the element and"), StringComparison.Ordinal);
        Assert.Contains("{1}.addEventListener({2}, {3}, {{ signal: this.signal }})", Fix("LEVEE033", "outlives the element and"), StringComparison.Ordinal);
        Assert.Contains("as a parameter (signal: AbortSignal) and pass it, {1}.addEventListener({2}, {3}, {{ signal }})", Fix("LEVEE033", "outside an element"), StringComparison.Ordinal);
        Assert.Contains("htmx.ajax('get', this.dataset.url!, {{ target: this }}) in its connected hook (import {{ htmx }} from 'levee')", Fix("LEVEE032", "an element that fetches"), StringComparison.Ordinal);
        Assert.Contains("htmx.ajax('post', this.dataset.url!, {{ target: this }}) in its connected hook (import {{ htmx }} from 'levee')", Fix("LEVEE032", "an element that sends"), StringComparison.Ordinal);
        Assert.Contains("Method = FragmentMethod.Post", Fix("LEVEE032", "an element that sends"), StringComparison.Ordinal);
        Assert.Contains("<HxLive Stream=\"@<YourStreamUrl>\"> (the web's stream endpoint) around the page", Fix("LEVEE032", "an element that opens a stream"), StringComparison.Ordinal);
        Assert.StartsWith("Fix: a web that must run it in the browser raises its budget, levee({{ scriptBudget: {4} }}) in ui/vite.config.ts", Fix("LEVEE034"), StringComparison.Ordinal);
        Assert.Contains("move the heavy element to a page of its own, or use a lighter library", Fix("LEVEE034"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_component_that_awaits_before_it_renders_is_told_to_load_first()
    {
        var fix = Fix("LEVEE036");

        Assert.StartsWith("Fix: load in LoadAsync: @inherits Fragment<{2}> in {0}", fix, StringComparison.Ordinal);
        Assert.Contains("@inherits Fragment<{2}> in {0}, with protected override Task<Result<{2}>> LoadAsync(CancellationToken ct) => {3}.SendAsync({4}, ct)", fix, StringComparison.Ordinal);
        Assert.Contains("the markup reads Data, never null", fix, StringComparison.Ordinal);
        Assert.Contains("a post's validation failure (or return Refuse(\"<your-field>\", \"<your-message>\")) as its form's Refused, 422", fix, StringComparison.Ordinal);
        Assert.Contains("a component that sends nothing works in OnInitialized", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void Htmx_by_hand_is_told_which_component_writes_it_and_what_stays_the_markups()
    {
        var fix = Fix("LEVEE035", "write it, to its fragment's URL as the build writes it");

        Assert.Contains("<HxRegion Get=\"@<YourFragment>.For(<YourRouteValues>)\"> fetches into itself (its content the first paint; Push=\"@<YourEvent>\" morphs in what the stream pushes", fix, StringComparison.Ordinal);
        Assert.Contains("<HxForm Post=\"@<YourFragment>.For(<YourRouteValues>)\"> posts its fields, answered in place", fix, StringComparison.Ordinal);
        Assert.Contains("<HxButton Post=\"@<YourFragment>.For(<YourRouteValues>)\"> sends one thing and morphs its region, both to a fragment marked Method = FragmentMethod.Post", fix, StringComparison.Ordinal);
        Assert.Contains("<HxLive Stream=\"@<YourStreamUrl>\"> opens the page's one stream (sse-connect)", fix, StringComparison.Ordinal);
        Assert.Contains("<HxFeed Html=\"@<YourEvent>\"> appends what it streams (sse-swap)", fix, StringComparison.Ordinal);

        // A request's Fix shows the one component that sends what its fragment answers, and only that one.
        var get = Fix("LEVEE035", "let <HxRegion> write it");
        Assert.Contains("<HxRegion Get=\"@{2}.For({4})\"> fetches into itself", get, StringComparison.Ordinal);
        Assert.DoesNotContain("<HxForm", get, StringComparison.Ordinal);
        Assert.DoesNotContain("<HxButton", get, StringComparison.Ordinal);
        Assert.Contains("<HxForm Post=\"@{2}.For({4})\"> posts its fields", Fix("LEVEE035", "let <HxForm> write it"), StringComparison.Ordinal);
        Assert.DoesNotContain("<HxRegion Get", Fix("LEVEE035", "let <HxForm> write it"), StringComparison.Ordinal);
        Assert.Contains("<HxButton Post=\"@{2}.For({4})\"> sends one thing", Fix("LEVEE035", "let <HxButton> write it"), StringComparison.Ordinal);
        Assert.Contains("<HxLink Href=\"/<your-page>?<your-query>\"> goes to a page of the web's as a boosted navigation that keeps the reader's place", Fix("LEVEE035", "let <HxLink> write it"), StringComparison.Ordinal);
        var either = Fix("LEVEE035", "let Levee.Web's components write it, posting to");
        Assert.Contains("<HxForm Post=\"@{2}.For({4})\"> for a form's fields", either, StringComparison.Ordinal);
        Assert.Contains("<HxButton Post=\"@{2}.For({4})\"> for one thing", either, StringComparison.Ordinal);
        Assert.DoesNotContain("<HxRegion Get", either, StringComparison.Ordinal);
        Assert.Contains("<HxLive Stream=\"{2}\">", Fix("LEVEE035", "let <HxLive> open the page's one stream"), StringComparison.Ordinal);
        Assert.Contains("public static readonly SseEvent <YourEvent> = new(\"{2}\")", Fix("LEVEE035", "follow the stream's event"), StringComparison.Ordinal);
        Assert.StartsWith("Fix: remove {1}", Fix("LEVEE035", "which writes its own request"), StringComparison.Ordinal);
        Assert.All(Rules.Where(r => r.Id == "LEVEE035" && r.MessageFormat.ToString(CultureInfo.InvariantCulture).Contains(" by hand: htmx wired by strings", StringComparison.Ordinal)),
            r => Assert.Contains("yours to write: hx-target=\"this\" or hx-target=\"closest x-tag\"", r.MessageFormat.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    [Fact]
    public void An_event_the_build_cant_type_is_told_its_declaration_and_how_its_raised()
    {
        var fix = Fix("LEVEE035", "declares an HxEvent");

        Assert.StartsWith("Fix: declare it once, by name, its detail a record TypeScript reads as sent", fix, StringComparison.Ordinal);
        Assert.Contains("public static readonly HxEvent<{4}> {3} = new(\"{5}\");", fix, StringComparison.Ordinal);
        Assert.Contains("Http.Response.Trigger({2}.{3}, new {4}(<YourValues>))", fix, StringComparison.Ordinal);
        Assert.Contains("ui/.levee/events.d.ts", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_post_fragments_parameter_no_field_binds_is_told_the_shapes_a_field_carries_and_where_the_rest_goes()
    {
        var fix = Fix("LEVEE158");

        Assert.StartsWith("Fix: declare it as a type a field carries, [Parameter] public string? {2} {{ get; set; }}", fix, StringComparison.Ordinal);
        Assert.Contains("a Nullable<T> of one, or a T[], IReadOnlyList<T>, IReadOnlyCollection<T> or IEnumerable<T> of one", fix, StringComparison.Ordinal);
        Assert.Contains("goes on the component that renders the form", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_fragment_the_build_cant_write_a_url_for_is_told_its_conventional_shape()
    {
        Assert.Contains("@attribute [Fragment(\"/{{<yourValue>}}/<your-path>\")] with [Parameter] public string <YourValue> {{ get; set; }} = \"\"; the build writes {0}.For(<yourValue>)", Fix("LEVEE035", "so the build can't write its URL"), StringComparison.Ordinal);
        Assert.StartsWith("Fix: declare it on the component, by that name, as a type a route carries: [Parameter] public string {3} {{ get; set; }}", Fix("LEVEE035", "'s route names"), StringComparison.Ordinal);
        Assert.Contains("value object that's IParsable<T>", Fix("LEVEE035", "'s route names"), StringComparison.Ordinal);
        Assert.StartsWith("Fix: call the URL the build writes for the fragment, {1}.For({3}), on the component marked [Fragment(\"{2}\")]", Fix("LEVEE035", "makes a fragment's URL by hand"), StringComparison.Ordinal);
    }

    [Fact]
    public void Every_rule_Vites_plugin_raises_is_tagged_for_it_and_none_the_compiler_raises_is()
    {
        var vite = Rules.Where(r => r.CustomTags.Contains("LeveeVite")).Select(r => r.Id).Distinct().Order(StringComparer.Ordinal);

        Assert.Equal(["LEVEE026", "LEVEE028", "LEVEE029", "LEVEE030", "LEVEE031", "LEVEE032", "LEVEE033", "LEVEE034"], vite);
        var analyzed = typeof(OperationGenerator).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer).IsAssignableFrom(t))
            .SelectMany(t => ((Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer)Activator.CreateInstance(t)!).SupportedDiagnostics);
        Assert.DoesNotContain(analyzed, d => d.CustomTags.Contains("LeveeVite"));
    }

    [Fact]
    public void A_libraries_setup_at_a_modules_top_level_is_told_to_go_in_the_connected_hook()
    {
        var fix = Fix("LEVEE028");

        // The library's own calls (Chart.register) are rules.md's to show: a Fix's code is what pasted builds.
        Assert.Contains("a library's setup (its register or extend call) is work too, in the connected hook of the element using it (registering again is a no-op)", fix, StringComparison.Ordinal);
        Assert.DoesNotContain("Chart.register", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_webs_retries_say_the_client_retries_under_one_key_and_a_wrapped_retry_writes_twice()
    {
        var message = Rules.Single(r => r.Id == "LEVEE008" && r.MessageFormat.ToString(CultureInfo.InvariantCulture).Contains("which retries HTTP calls", StringComparison.Ordinal))
            .MessageFormat.ToString(CultureInfo.InvariantCulture);

        Assert.Contains("the LeveeClient already retries a transient failure itself, every attempt under the one idempotency key it keeps for the call", message, StringComparison.Ordinal);
        Assert.Contains("sends the write again as a call of its own, under another key, and it's written twice", message, StringComparison.Ordinal);
        Assert.Contains("Fix: remove {0} (and Microsoft.Extensions.Http.Resilience, which brings it)", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_webs_wall_clock_names_a_webs_own_id_and_a_form_rendered_with_it()
    {
        var fix = Fix("LEVEE003", "in a web");

        Assert.Contains("Guid.CreateVersion7(TimeProvider.System.GetUtcNow())", fix, StringComparison.Ordinal);
        Assert.Contains("a TimeProvider taken by constructor", fix, StringComparison.Ordinal);
        Assert.Contains("a form's id is rendered with the form (a hidden input) and kept across a 422, so a resubmit conflicts", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void An_element_that_declares_its_own_tag_is_told_the_build_declares_it()
    {
        var shape = Fix("LEVEE030", "{1}. Fix:");
        var declared = Fix("LEVEE030", "by hand");

        Assert.StartsWith("Fix: delete its HTMLElementTagNameMap, and the declare global block around it once nothing else is in it; the build declares every element the web shows, its own and its shared Web projects', in ui/.levee/elements.d.ts", declared, StringComparison.Ordinal);
        Assert.Contains("so document.querySelector('{0}') is typed {1} already", declared, StringComparison.Ordinal);
        Assert.Contains("the build types document.querySelector('{0}') as {2}", shape, StringComparison.Ordinal);
    }

    [Fact]
    public void An_element_that_builds_dom_is_told_to_clone_the_servers_template()
    {
        var fix = Fix("LEVEE031");

        Assert.Contains("light DOM only: no shadow root, no document.createElement", fix, StringComparison.Ordinal);
        Assert.Contains("in its connected hook, this.append(this.querySelector('template')!.content.cloneNode(true))", fix, StringComparison.Ordinal);
    }

    /// <summary>
    /// Shapes a rule refuses, as they'd be written: an instruction showing one sends whoever follows it to the next build
    /// error, and they stop trusting the rest. What a rule allows (hx-target="this", an addEventListener given its signal) and
    /// a shape named only to say it's not (no @rendermode) aren't matches.
    /// </summary>
    private static readonly (string Rule, Regex Shape)[] Refused =
    [
        ("LEVEE035", new(@"\b(data-)?hx-(get|post|put|patch|delete|trigger|select|swap)\s*=")),
        ("LEVEE035", new(@"\b(data-)?hx-target\s*=\s*[""'](?!this[""']|closest [a-z]+-[a-z0-9-]+[""'])")),
        ("LEVEE035", new(@"\bsse-(connect|swap)\s*=")),
        ("LEVEE035", new(@"FragmentUrl\.FromRoute\(")),
        ("LEVEE032", new(@"(?<![\w.])fetch\(|\bnew (XMLHttpRequest|EventSource|WebSocket)\(|sendBeacon\(")),
        ("LEVEE031", new(@"\.(innerHTML|outerHTML)\b|insertAdjacentHTML\(|document\.write\(|new DOMParser\(|attachShadow\(|createElement\(")),
        ("LEVEE033", new(@"\b(document|window|globalThis)(\.body)?\.addEventListener\((?![^)]*\bsignal\b)")),
        ("LEVEE029", new(@"customElements\.define\(")),
        ("LEVEE030", new(@"\binterface\s+HTMLElementTagNameMap\b")),
        ("LEVEE026", new(@"\w\.razor\.css\b|(?<!@)\bimport\s+['""][^'""]+\.css['""]")),
        ("LEVEE025", new(@"\[StreamRendering(\(true\))?\]|@rendermode\s+\w|blazor\.(web|server|webassembly)\.js[""']|\bAddInteractive\w+\(|RenderMode\.Interactive")),
        ("LEVEE036", new(@"override\s+(async\s+)?Task\s+On(Initialized|ParametersSet)Async|\bin On(Initialized|ParametersSet)Async\b")),
    ];

    private static IEnumerable<string> RefusedIn(string text) =>
        Refused.Where(r => r.Shape.IsMatch(text)).Select(r => $"{r.Rule}'s {r.Shape.Match(text).Value}");

    public static TheoryData<string, string> Fixes()
    {
        var fixes = new TheoryData<string, string>();
        foreach (var rule in Rules)
        {
            var message = rule.MessageFormat.ToString(CultureInfo.InvariantCulture);
            var at = message.IndexOf("Fix: ", StringComparison.Ordinal);
            fixes.Add($"{rule.Id}: {message[..Math.Min(message.Length, 60)]}", at < 0 ? "" : message[at..]);
        }
        // What Levee's Vite plugin says, the descriptors' messages as the build writes them for it.
        using var plugin = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), "src", "Levee.Web", "ui", "rules.json")));
        foreach (var rule in plugin.RootElement.EnumerateObject())
        {
            var message = rule.Value.GetProperty("message").GetString()!;
            fixes.Add($"rules.json's {rule.Name}", message[message.IndexOf("Fix: ", StringComparison.Ordinal)..]);
        }
        // What dotnet levee brief tells an agent to write in a web.
        foreach (var brief in typeof(global::Levee.Web.LeveeResults).Assembly.GetTypes().SelectMany(t => t.GetCustomAttributesData())
            .Where(a => a.AttributeType.FullName == "Levee.BriefAttribute"))
        {
            fixes.Add($"the brief {brief.ConstructorArguments[0].Value}", (string)brief.NamedArguments.Single(a => a.MemberName == "Shape").TypedValue.Value!);
        }
        return fixes;
    }

    [Theory]
    [MemberData(nameof(Fixes))]
    public void A_fix_shows_no_shape_another_rule_refuses(string fix, string text)
    {
        Assert.True(!RefusedIn(text).Any(), $"{fix} shows {string.Join(", ", RefusedIn(text))}: {text}");
    }

    /// <summary>
    /// Every Fix the build writes: each descriptor's, and each a report site writes into a message's hole (a generator's
    /// LEVEE104, a port's LEVEE108, an adapter's LEVEE011), read from the analyzers' source as the literals that follow
    /// "Fix: " up to the end of the expression they're joined in.
    /// </summary>
    public static TheoryData<string, string> Instructions()
    {
        var fixes = new TheoryData<string, string>();
        foreach (var rule in Rules)
        {
            var message = rule.MessageFormat.ToString(CultureInfo.InvariantCulture);
            if (message.IndexOf("Fix: ", StringComparison.Ordinal) is var at and >= 0)
            {
                fixes.Add($"{rule.Id}: {message[..Math.Min(message.Length, 60)]}", message[at..]);
            }
        }
        var analyzers = Path.Combine(Root(), "src", "Levee.Analyzers");
        var compiled = Regex.Matches(File.ReadAllText(Path.Combine(analyzers, "Levee.Analyzers.csproj")), @"<Compile Include=""(?<path>[^""]+)""")
            .Select(m => Path.GetFullPath(Path.Combine(analyzers, m.Groups["path"].Value)));
        foreach (var file in Directory.GetFiles(analyzers, "*.cs").Where(f => Path.GetFileName(f) != "Descriptors.cs").Concat(compiled).Order(StringComparer.Ordinal))
        {
            var source = File.ReadAllText(file);
            foreach (Match fix in Regex.Matches(source, @"Fix: (?<first>(?:[^""\\]|\\.)*)""(?<rest>(?:\s*\+\s*\$?""(?:[^""\\]|\\.)*"")*)"))
            {
                var text = "Fix: " + fix.Groups["first"].Value + string.Concat(Regex.Matches(fix.Groups["rest"].Value, @"\$?""(?<part>(?:[^""\\]|\\.)*)""").Select(p => p.Groups["part"].Value));
                var line = source[..fix.Index].Count(c => c == '\n') + 1;
                fixes.Add($"{Path.GetFileName(file)}:{line}", Regex.Unescape(text));
            }
        }
        return fixes;
    }

    /// <summary>
    /// The names Levee's docs write their examples in: every type docs/Examples declares, each component and element it has,
    /// and the few a guide names that no example declares. A Fix that shows one sends whoever pastes it to a type they don't
    /// have. App and Routes are Blazor's own, every web's.
    /// </summary>
    private static readonly Lazy<HashSet<string>> ExampleNames = new(() =>
    {
        var examples = Path.Combine(Root(), "docs", "Examples");
        var names = new HashSet<string>(StringComparer.Ordinal) { "ProductList", "ProductEvents", "SalesReport", "SalesView", "SharedNote", "LinkPrincipal", "FirstInvoiceSent", "IssueInvoice", "AcmeQuote", "Deadlines" };
        foreach (var file in Directory.EnumerateFiles(examples, "*.*", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains("node_modules", StringComparison.Ordinal)))
        {
            if (file.EndsWith(".cs", StringComparison.Ordinal))
            {
                names.UnionWith(Regex.Matches(File.ReadAllText(file), @"\b(?:class|record|struct|interface|enum)\s+(?:class\s+|struct\s+)?(?<name>[A-Z]\w*)").Select(m => m.Groups["name"].Value));
            }
            else if (file.EndsWith(".razor", StringComparison.Ordinal) || (file.EndsWith(".ts", StringComparison.Ordinal) && Path.GetFileName(Path.GetDirectoryName(file)) == "elements"))
            {
                names.Add(Path.GetFileNameWithoutExtension(file));
            }
        }
        names.ExceptWith(["App", "Routes", "_Imports"]);
        return names;
    });

    [Theory]
    [MemberData(nameof(Instructions))]
    public void A_fix_names_no_docs_example_and_writes_no_code_as_an_ellipsis(string fix, string text)
    {
        // A name read through another (Effects.Write) is that type's member, not the example of the name.
        var named = ExampleNames.Value.Where(n => Regex.IsMatch(text, $@"(?<![\w.-]){Regex.Escape(n)}(?![\w-])")).ToList();

        Assert.True(named.Count == 0, $"{fix} names {string.Join(", ", named)}, from Levee's docs: {text}");
        Assert.True(!text.Contains("...", StringComparison.Ordinal) && !text.Contains('…', StringComparison.Ordinal), $"{fix} writes an ellipsis: {text}");
    }

    [Fact]
    public void The_scan_finds_the_fixes_and_the_names_it_holds_them_to()
    {
        var fixes = Instructions().Select(row => row.Data.Item1).ToList();

        // A report site's fix, joined across lines, and the docs' own names, so the check above can't pass by reading nothing.
        Assert.Contains(fixes, f => f.StartsWith("OperationGenerator.cs:", StringComparison.Ordinal));
        Assert.Contains(fixes, f => f.StartsWith("ContractLanguage.cs:", StringComparison.Ordinal));
        Assert.Contains(Instructions(), row => row.Data.Item2.Contains("<Your Event Name>", StringComparison.Ordinal));
        Assert.Contains("NoteView", ExampleNames.Value);
        Assert.Contains("NoteList", ExampleNames.Value);
        Assert.Contains("x-chart", ExampleNames.Value);
    }

    // --- A fix as a real diagnostic shows it, its names the developer's: pasted, it builds clean under every rule ---

    private static string Shown(Diagnostic diagnostic)
    {
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        return message[message.IndexOf("Fix: ", StringComparison.Ordinal)..];
    }

    /// <summary>The part of a fix the pattern names, which must be there and hold no placeholder the developer didn't fill.</summary>
    private static string Pasted(string fix, string pattern, params (string Placeholder, string Name)[] filled)
    {
        var match = Regex.Match(fix, pattern);
        Assert.True(match.Success, $"/{pattern}/ isn't in: {fix}");
        var code = filled.Aggregate(match.Groups["code"].Value, (text, f) => text.Replace(f.Placeholder, f.Name, StringComparison.Ordinal));
        Assert.DoesNotMatch(@"<[Yy]our", code);
        Assert.Empty(RefusedIn(code));
        return code;
    }

    private static Task<Probe.Output> Compile(string role, string code, params MetadataReference[] more) =>
        Probe.CompileAsync(role, "using System;\nusing System.Collections.Generic;\nusing Levee;\n" + code, "App." + role,
            [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, .. more]);

    [Fact]
    public async Task A_missing_handlers_fix_is_the_class_that_handles_it()
    {
        const string Operation = """
            namespace App;
            [Operation("tickets.close", "anyone", Platform = true, Internal = true)]
            public sealed record CloseTicket(Guid Id) : IOperation<int>;
            """;
        var refused = await Compile("PipelineTest", Operation);

        var handler = Pasted(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE101")), @"add (?<code>internal sealed class CloseTicketHandler : IOperationHandler<CloseTicket, int>) in Application");
        var output = await Compile("PipelineTest", Operation + "\n" + handler
            + " { public System.Threading.Tasks.Task<Result<int>> HandleAsync(CloseTicket operation, OperationContext context, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<Result<int>>(1); }");

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task Guests_with_no_guests_record_are_told_the_record_that_makes_their_Host_build_clean()
    {
        var refused = await GuestRecordTests.Compile("Host", "", "App.Host", await GuestRecordTests.CompositionAsync(GuestRecordTests.Person));

        var record = Pasted(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE178")),
            @"in App\.Composition, beside the app's other \[SignedIn\] records, (?<code>\[SignedIn\(Caller\.Guest\)\] internal sealed record <YourGuest>\(string Subject, string ScopeKey\) : Principal\(Subject\), IGuestPrincipal;)",
            ("<YourGuest>", "Visitor"));
        var output = await GuestRecordTests.Compile("Host", "", "App.Host", await GuestRecordTests.CompositionAsync(GuestRecordTests.Person + "\n" + record));

        Assert.Empty(output.Errors);
    }

    // What else the record has (a SessionId, read elsewhere) stays: the mark is the whole Fix, in whatever order LEVEE044 takes.
    [Theory]
    [InlineData("string Subject, string ScopeKey, string SessionId")]
    [InlineData("string ScopeKey, string SessionId, string Subject")]
    public async Task An_unmarked_guests_record_is_told_the_mark_that_makes_its_Host_build_clean(string parameters)
    {
        var visitor = $"internal sealed record Visitor({parameters}) : Principal(Subject), IGuestPrincipal;\n"
            + "internal static class Sessions { public static string Of(Visitor visitor) => visitor.SessionId; }";
        var refused = await GuestRecordTests.Compile("Host", GuestRecordTests.Maps, "App.Host", await GuestRecordTests.CompositionAsync(GuestRecordTests.Person + "\n" + visitor));

        var mark = Pasted(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE178")), @"mark it where it is, as the app's other \[SignedIn\] records are, (?<code>\[SignedIn\(Caller\.Guest\)\]) on Visitor");
        var output = await GuestRecordTests.Compile("Host", GuestRecordTests.Maps, "App.Host",
            await GuestRecordTests.CompositionAsync(GuestRecordTests.Person + "\n" + mark + " " + visitor));

        Assert.Empty(output.Errors);
    }

    [Theory]
    [InlineData("internal sealed record Visitor(string Subject) : Principal(Subject), IGuestPrincipal { public string ScopeKey => Subject; }")]
    // No Principal at all.
    [InlineData("internal sealed record Visitor(string Subject, string ScopeKey) : IGuestPrincipal;")]
    public async Task An_unmarked_guests_record_of_another_shape_is_told_the_guests_shape_and_its_Host_builds_clean(string visitor)
    {
        var refused = await GuestRecordTests.Compile("Host", GuestRecordTests.Maps, "App.Host", await GuestRecordTests.CompositionAsync(GuestRecordTests.Person
            + "\n" + visitor));

        var record = Pasted(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE178")),
            @"mark it where it is, in the guest's shape, (?<code>\[SignedIn\(Caller\.Guest\)\] internal sealed record Visitor\(string Subject, string ScopeKey\) : Principal\(Subject\), IGuestPrincipal;)");
        var output = await GuestRecordTests.Compile("Host", GuestRecordTests.Maps, "App.Host", await GuestRecordTests.CompositionAsync(GuestRecordTests.Person + "\n" + record));

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_guests_record_beside_none_of_the_others_is_told_where_it_goes_and_its_Host_builds_clean()
    {
        const string visitor = "sealed record Visitor(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;";
        var refused = await GuestRecordTests.Compile("Host", GuestRecordTests.Maps + "\npublic " + visitor, "App.Host", await GuestRecordTests.CompositionAsync(GuestRecordTests.Person));

        var fix = Regex.Match(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE178")),
            @"move it into App\.Composition, beside the app's other \[SignedIn\] records \(one assembly marks them all\), (?<visibility>internal), and mark it (?<mark>\[SignedIn\(Caller\.Guest\)\])");
        Assert.True(fix.Success);
        var output = await GuestRecordTests.Compile("Host", GuestRecordTests.Maps, "App.Host",
            await GuestRecordTests.CompositionAsync(GuestRecordTests.Person + "\n" + fix.Groups["mark"].Value + " " + fix.Groups["visibility"].Value + " " + visitor));

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task Third_party_clients_with_no_delegates_record_are_told_the_record_that_makes_their_Host_build_clean()
    {
        const string Host = GuestRecordTests.Maps + "\n" + MappingRuleTests.TakesClients;
        var refused = await MappingRuleTests.ConsumerAsync("Host", Host, await MappingRuleTests.PartAsync("Composition", GuestRecordTests.Person, "App.Composition"));

        var record = Pasted(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE180")),
            @"in App\.Composition, beside the app's other \[SignedIn\] records, (?<code>\[SignedIn\(Caller\.Delegate\)\] internal sealed record <YourConnectedApp>"
            + @"\(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access\) : Principal\(Subject\), IDelegatePrincipal;)",
            ("<YourConnectedApp>", "ConnectedApp"));
        var output = await MappingRuleTests.ConsumerAsync("Host", Host, await MappingRuleTests.PartAsync("Composition", GuestRecordTests.Person + "\n" + record, "App.Composition"));

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task Staff_connections_with_no_staff_delegates_record_are_told_the_record_that_makes_their_Host_build_clean()
    {
        const string Host = GuestRecordTests.Maps + "\n" + MappingRuleTests.TakesStaff;
        const string Records = GuestRecordTests.Person + "\n" + MappingRuleTests.Connected;
        var refused = await MappingRuleTests.ConsumerAsync("Host", Host, await MappingRuleTests.PartAsync("Composition", Records, "App.Composition"));

        var record = Pasted(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE180")),
            @"in App\.Composition, beside the app's other \[SignedIn\] records, (?<code>\[SignedIn\(Caller\.StaffDelegate\)\] internal sealed record <YourStaffConnection>"
            + @"\(string Subject, string Client, IReadOnlySet<string> Access\) : Principal\(Subject\), IStaffDelegatePrincipal \{ public override SubjectKind Kind => SubjectKind\.Operator; \})",
            ("<YourStaffConnection>", "StaffConnection"));
        var output = await MappingRuleTests.ConsumerAsync("Host", Host, await MappingRuleTests.PartAsync("Composition", Records + "\n" + record, "App.Composition"));

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task An_unmarked_delegates_record_is_told_the_mark_that_makes_its_Host_build_clean()
    {
        const string Host = GuestRecordTests.Maps + "\n" + MappingRuleTests.TakesClients;
        var refused = await MappingRuleTests.ConsumerAsync("Host", Host,
            await MappingRuleTests.PartAsync("Composition", GuestRecordTests.Person + "\n" + MappingRuleTests.UnmarkedConnected, "App.Composition"));

        var mark = Pasted(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE180")),
            @"mark it where it is, as the app's other \[SignedIn\] records are, (?<code>\[SignedIn\(Caller\.Delegate\)\]) on ConnectedApp");
        var output = await MappingRuleTests.ConsumerAsync("Host", Host,
            await MappingRuleTests.PartAsync("Composition", GuestRecordTests.Person + "\n" + mark + " " + MappingRuleTests.UnmarkedConnected, "App.Composition"));

        Assert.Empty(output.Errors);
    }

    private const string Events = """
        namespace App;
        [Operation("orders.create", "member", Unscoped = true)] public sealed record CreateOrder : IOperation<int>;
        """;

    [Fact]
    public async Task An_improvised_events_fix_declares_its_members_and_tracks_its_values()
    {
        const string Billing = """
            namespace App.Application;
            internal static class Billing
            {
                public static void Paid(OperationContext context, Guid invoice) => {0};
            }
            """;
        var contracts = await Compile("Contracts", Events);
        var refused = await Compile("Application", Billing.Replace("{0}", "context.Track(new { InvoiceId = invoice, Cents = 100 })", StringComparison.Ordinal), contracts.Reference());

        var fix = Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE119"));
        var record = Pasted(fix, @"(?<code>\[ProductEvent\] public sealed record <YourEvent>\(Guid InvoiceId, int Cents\))", ("<YourEvent>", "InvoicePaid"));
        var track = Pasted(fix, @"(?<code>context\.Track\(new <YourEvent>\(invoice, 100\)\))", ("<YourEvent>", "InvoicePaid"));
        contracts = await Compile("Contracts", Events + "\n" + record + ";");
        var output = await Compile("Application", Billing.Replace("{0}", track, StringComparison.Ordinal), contracts.Reference());

        Assert.Empty(contracts.Errors);
        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task An_events_name_compared_by_hands_fix_asks_by_the_type_that_name_is()
    {
        const string Drain = """
            namespace App.Adapters;
            internal static class Drain
            {
                public static bool Created(ProductEvent e) => {0};
            }
            """;
        var contracts = await Compile("Contracts", Events);
        var refused = await Compile("Adapter", Drain.Replace("{0}", "e.Operation == \"orders.create\"", StringComparison.Ordinal), contracts.Reference());

        var asked = Pasted(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE119")), @"ask by type, (?<code>e\.Is<CreateOrder>\(\))");
        var output = await Compile("Adapter", Drain.Replace("{0}", asked, StringComparison.Ordinal), contracts.Reference());

        Assert.Empty(output.Errors);
    }

    private const string Tickets = """
        namespace App
        {
            public sealed record TicketRow(System.Guid Id, string Title);
            [Levee.Operation("tickets.list", "member", Unscoped = true)]
            public sealed record ListTickets(string Team) : Levee.IOperation<System.Collections.Generic.IReadOnlyList<TicketRow>>;
        }
        """;

    private const string TicketView = """
        namespace App.Web.Components
        {
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using App;
            using Levee;
            using Levee.Client;
            using Microsoft.AspNetCore.Components;

            public partial class TicketView : {base}
            {
                [Inject] public LeveeClient Platform { get; set; } = default!;
                [Parameter] public string Team { get; set; } = "";
                {body}
                protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder) => builder.AddContent(0, {read});
            }
        }
        """;

    [Fact]
    public async Task A_component_that_awaits_its_loads_fix_loads_what_it_sent_for()
    {
        var contracts = await Compile("Contracts", Tickets);
        var refused = await FragmentRulesTests.Web(razor: new Dictionary<string, string>
        {
            ["/app/App.Web/obj/TicketView.razor.g.cs"] = TicketView.Replace("{base}", "ComponentBase", StringComparison.Ordinal)
                .Replace("{body}", "private int _count; protected override async Task OnInitializedAsync() { var tickets = await Platform.SendAsync(new ListTickets(Team), CancellationToken.None); _count = tickets.IsSuccess ? 1 : 0; }", StringComparison.Ordinal)
                .Replace("{read}", "_count", StringComparison.Ordinal),
        }, more: contracts.Reference());

        var fix = Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE036"));
        var data = Pasted(fix, @"@inherits Fragment<(?<code>IReadOnlyList<TicketRow>)> in TicketView, with");
        var load = Pasted(fix, @"with (?<code>protected override Task<Result<IReadOnlyList<TicketRow>>> LoadAsync\(CancellationToken ct\) => Platform\.SendAsync\(new ListTickets\(Team\), ct\));");
        var output = await FragmentRulesTests.Web(razor: new Dictionary<string, string>
        {
            ["/app/App.Web/obj/TicketView.razor.g.cs"] = TicketView.Replace("{base}", $"global::Levee.Web.Fragment<{data}>", StringComparison.Ordinal)
                .Replace("{body}", load + ";", StringComparison.Ordinal).Replace("{read}", "Data.Count", StringComparison.Ordinal),
        }, more: contracts.Reference());

        Assert.Empty(output.Errors);
    }

    private const string TicketList = """
        namespace App.Web.Components
        {
            [global::Levee.Web.Fragment("/{team}/tickets")]
            public partial class TicketList
            {
                [global::Microsoft.AspNetCore.Components.Parameter] public string Team { get; set; } = "";
            }
        }
        """;

    private static readonly Dictionary<string, string> TicketRazor = new()
    {
        ["/app/App.Web/obj/TicketList.razor.g.cs"] = "namespace App.Web.Components { public partial class TicketList : global::Microsoft.AspNetCore.Components.ComponentBase { } }",
    };

    /// <summary>
    /// What a trial pasted: a Fix that showed a form posting to a GET fragment built, and was answered 405. The Fix a real
    /// diagnostic shows is pasted, built, and rendered: the component it names sends the request its fragment answers.
    /// </summary>
    [Theory]
    [InlineData("<div hx-get=\"/@Team/tickets\"></div>", "Get", "HxRegion")]
    [InlineData("<div hx-post=\"/@Team/tickets\" hx-swap=\"outerHTML\"></div>", "Get", "HxRegion")]
    [InlineData("<form hx-post=\"/@Team/tickets\"></form>", "Post", "HxForm")]
    [InlineData("<button hx-get=\"/@Team/tickets\"></button>", "Post", "HxButton")]
    [InlineData("<div hx-post=\"/@Team/tickets\"></div>", "Post", "HxForm")]
    public async Task Htmx_by_hands_fix_sends_the_request_its_fragment_answers_with_the_values_the_markup_wrote(string markup, string method, string component)
    {
        const string Page = "@page \"/{team}\"\n{0}\n@code { [Parameter] public string Team { get; set; } = \"\"; }";
        var page = new Dictionary<string, string>(TicketRazor)
        {
            ["/app/App.Web/obj/Tickets.razor.g.cs"] = """
                namespace App.Web.Components.Pages
                {
                    using App.Web.Components;
                    public partial class Tickets : global::Microsoft.AspNetCore.Components.ComponentBase
                    {
                        [global::Microsoft.AspNetCore.Components.Parameter] public string Team { get; set; } = "";
                        public object Url => {0};
                    }
                }
                """,
        };
        var fragment = method == "Post" ? TicketList.Replace("\")]", "\", Method = global::Levee.Web.FragmentMethod.Post)]", StringComparison.Ordinal) : TicketList;
        var refused = await FragmentRulesTests.Web(FragmentRulesTests.Files(("Components/Pages/Tickets.razor", Page.Replace("{0}", markup, StringComparison.Ordinal))),
            FragmentRulesTests.Program + fragment, page.ToDictionary(p => p.Key, p => p.Value.Replace("{0}", "\"\"", StringComparison.Ordinal)));

        // Each attribute's Fix, a request's and a swap's beside it, leads with the same component, and shows none that sends another method.
        var fixes = refused.Errors.Where(d => d.Id == "LEVEE035").Select(Shown).ToList();
        Assert.NotEmpty(fixes);
        const string Wired = @"<(?<component>Hx(?:Region|Form|Button)) (?<parameter>Get|Post)=""@(?<code>TicketList\.For\(Team\))"">";
        var shown = fixes.Select(f => Regex.Match(f, Wired)).ToList();
        Assert.All(shown, s => Assert.Equal(component, s.Groups["component"].Value));
        Assert.All(fixes.SelectMany(f => Regex.Matches(f, Wired)), m => Assert.Equal(method, m.Groups["parameter"].Value));
        Assert.All(fixes, f => Assert.Contains(method == "Post" ? "[Fragment(\"/{team}/tickets\", Method = FragmentMethod.Post)]" : "[Fragment(\"/{team}/tickets\")]", f, StringComparison.Ordinal));
        var url = Pasted(fixes[0], @"<Hx(?:Region|Form|Button) (?:Get|Post)=""@(?<code>TicketList\.For\(Team\))"">");
        var output = await FragmentRulesTests.Web(
            FragmentRulesTests.Files(("Components/Pages/Tickets.razor", Page.Replace("{0}", $"<{component} {shown[0].Groups["parameter"].Value}=\"@{url}\"></{component}>", StringComparison.Ordinal))),
            FragmentRulesTests.Program + fragment, page.ToDictionary(p => p.Key, p => p.Value.Replace("{0}", url, StringComparison.Ordinal)));
        Assert.Empty(output.Errors);

        var html = await Rendered(output, "App.Web.Components.Pages.Tickets", component, shown[0].Groups["parameter"].Value);
        Assert.Contains($"hx-{method.ToLowerInvariant()}=\"/acme/tickets\"", html, StringComparison.Ordinal);
    }

    /// <summary>The Fix keeps the region's URL as the markup wrote it, a string argument whole; pasted, it builds and names the fragment.</summary>
    [Theory]
    [InlineData("@TicketList.For(Team)")]
    [InlineData("@TicketList.For(\"acme\")")]
    public async Task A_rendered_regions_fix_keeps_its_fragment_and_pasted_builds_clean(string get)
    {
        const string Page = "@page \"/{team}\"\n{0}\n@code { [Parameter] public string Team { get; set; } = \"\"; }";
        var page = new Dictionary<string, string>(TicketRazor)
        {
            ["/app/App.Web/obj/Tickets.razor.g.cs"] = """
                namespace App.Web.Components.Pages
                {
                    using App.Web.Components;
                    public partial class Tickets : global::Microsoft.AspNetCore.Components.ComponentBase
                    {
                        [global::Microsoft.AspNetCore.Components.Parameter] public string Team { get; set; } = "";
                        public object Url => {0};
                    }
                }
                """,
        };
        var refused = await FragmentRulesTests.Web(FragmentRulesTests.Files(("Components/Pages/Tickets.razor",
            Page.Replace("{0}", $"<HxRegion Get=\"{get}\" Rendered=\"true\">\n    <p>Loading</p>\n</HxRegion>", StringComparison.Ordinal))),
            FragmentRulesTests.Program + TicketList, page.ToDictionary(p => p.Key, p => p.Value.Replace("{0}", "\"\"", StringComparison.Ordinal)));

        var fix = Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE179"));
        var region = Pasted(fix, @"^Fix: give it no content, (?<code><HxRegion Get=""@(?<url>.+?)"" Rendered=""true"" />); or drop Rendered, and the content is its first paint");
        var url = Regex.Match(region, @"Get=""@(?<url>.+?)"" Rendered").Groups["url"].Value;
        Assert.Equal(get[1..], url);
        var output = await FragmentRulesTests.Web(FragmentRulesTests.Files(("Components/Pages/Tickets.razor", Page.Replace("{0}", region, StringComparison.Ordinal))),
            FragmentRulesTests.Program + TicketList, page.ToDictionary(p => p.Key, p => p.Value.Replace("{0}", url, StringComparison.Ordinal)));

        Assert.Empty(output.Errors);
        Assert.Contains("hx-get=\"/acme/tickets\"", await Rendered(output, "App.Web.Components.Pages.Tickets", "HxRegion", "Get"), StringComparison.Ordinal);
    }

    /// <summary>The page's URL, as the pasted expression makes it for team acme, given to the pasted component and rendered.</summary>
    private static async Task<string> Rendered(Probe.Output output, string page, string component, string parameter)
    {
        using var image = new MemoryStream();
        Assert.True(output.Compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        image.Position = 0;
        var images = new System.Runtime.Loader.AssemblyLoadContext("pasted", isCollectible: true);
        try
        {
            var made = Activator.CreateInstance(images.LoadFromStream(image).GetType(page, throwOnError: true)!)!;
            made.GetType().GetProperty("Team")!.SetValue(made, "acme");
            var url = made.GetType().GetProperty("Url")!.GetValue(made)!;
            var type = typeof(global::Levee.Web.HxRegion).Assembly.GetType($"Levee.Web.{component}", throwOnError: true)!;
            await using var renderer = new Microsoft.AspNetCore.Components.Web.HtmlRenderer(
                new ServiceCollection().BuildServiceProvider(), Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
            return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync(type,
                Microsoft.AspNetCore.Components.ParameterView.FromDictionary(new Dictionary<string, object?> { [parameter] = url }))).ToHtmlString());
        }
        finally
        {
            images.Unload();
        }
    }

    [Fact]
    public async Task A_fragment_url_made_by_hands_fix_calls_that_fragments_For_with_its_values()
    {
        const string Links = """
            namespace App.Web.Components
            {
                public static class Links
                {
                    public static global::Levee.Web.FragmentUrl Tickets(string team) => {0};
                }
            }
            """;
        var refused = await FragmentRulesTests.Web(source: FragmentRulesTests.Program + TicketList
            + Links.Replace("{0}", "global::Levee.Web.FragmentUrl.FromRoute(typeof(TicketList), \"/{team}/tickets\", global::Levee.Web.FragmentMethod.Get, team)", StringComparison.Ordinal),
            razor: TicketRazor);

        var url = Pasted(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE035")), @"for the fragment, (?<code>TicketList\.For\(team\)), on the component marked \[Fragment\(""/\{team\}/tickets""\)\]");
        var output = await FragmentRulesTests.Web(source: FragmentRulesTests.Program + TicketList + Links.Replace("{0}", url, StringComparison.Ordinal), razor: TicketRazor);

        Assert.Empty(output.Errors);
    }

    [Fact]
    public void A_rules_right_shape_is_one_no_rule_refuses()
    {
        var rules = File.ReadAllText(Path.Combine(Root(), "docs", "rules.md"));
        var shown = new List<string>();
        foreach (Match block in Regex.Matches(rules, @"^```\w*\n(?<code>.*?)^```", RegexOptions.Multiline | RegexOptions.Singleline))
        {
            var right = true;
            var part = new List<string>();
            foreach (var line in block.Groups["code"].Value.Split('\n'))
            {
                // A block that shows both says which is which in a comment opening the line: // Wrong, @* Right *@.
                if (Regex.Match(line, @"^\s*(//|@\*|/\*|<!--|#)\s*(?<which>Wrong|Right)\b") is { Success: true } marker)
                {
                    right = marker.Groups["which"].Value == "Right";
                    continue;
                }
                if (right)
                {
                    part.Add(line);
                }
            }
            shown.AddRange(RefusedIn(string.Join('\n', part)).Select(r => $"{r} in {block.Value[..Math.Min(block.Value.Length, 80)]}"));
        }

        Assert.Empty(shown);
    }

    [Fact]
    public void The_scan_finds_what_it_holds_fixes_to()
    {
        // The shapes a trial met in a Fix, and the ones the rules allow, so the scan above can't pass by finding nothing.
        Assert.Contains(RefusedIn("""<section hx-get="/fragment" hx-trigger="load">"""), r => r.StartsWith("LEVEE035", StringComparison.Ordinal));
        Assert.Contains(RefusedIn("@attribute [StreamRendering]"), r => r.StartsWith("LEVEE025", StringComparison.Ordinal));
        Assert.Contains(RefusedIn("document.addEventListener('keydown', onKey)"), r => r.StartsWith("LEVEE033", StringComparison.Ordinal));
        Assert.Contains(RefusedIn("protected override async Task OnInitializedAsync() =>"), r => r.StartsWith("LEVEE036", StringComparison.Ordinal));
        Assert.Contains(RefusedIn("it sends through an @inject'ed LeveeClient in OnInitializedAsync"), r => r.StartsWith("LEVEE036", StringComparison.Ordinal));
        Assert.Contains(RefusedIn("this.innerHTML = html; const r = await fetch(url);"), r => r.StartsWith("LEVEE031", StringComparison.Ordinal));
        Assert.Contains(RefusedIn("const r = await fetch(url);"), r => r.StartsWith("LEVEE032", StringComparison.Ordinal));
        Assert.Contains(RefusedIn("Notes.razor.css"), r => r.StartsWith("LEVEE026", StringComparison.Ordinal));
        Assert.Empty(RefusedIn("""yours to write are hx-target="this" and hx-target="closest x-tag"; document.addEventListener('t', f, { signal }); htmx.ajax('get', url, { target }); no @rendermode, no blazor.web.js; morph:innerHTML; (sse-connect)"""));
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Levee.slnx")))
        {
            dir = dir.Parent;
        }
        return dir.FullName;
    }

    [Fact]
    public void A_subjects_kind_compared_by_hand_is_told_to_leave_it_out_by_the_enum()
    {
        var fix = Fix("LEVEE119", "a kind written by hand");

        Assert.StartsWith("Fix: ask by Levee's enum, as the principal declares it: {2}.By(SubjectKind.Operator) (or !{2}.By(SubjectKind.Operator))", fix, StringComparison.Ordinal);
        Assert.Contains("to leave a kind out of a drain (the company's own staff), o.Filter.WithoutSubjects(SubjectKind.Operator)", fix, StringComparison.Ordinal);
        Assert.Contains("never a flag of the app's own", fix, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_img_naming_a_components_image_is_told_the_picture_the_docs_web_compiles()
    {
        var refused = await FragmentRulesTests.Web(FragmentRulesTests.Files(
            ("obj/Debug/net10.0/levee-images.txt", "Components/Notes/empty-notebook.png|960|640\n"),
            ("Components/Notes/NoNotes.razor", "<img src=\"empty-notebook.png\" alt=\"An empty notebook\" />")));

        var message = Assert.Single(refused.Errors, d => d.Id == "LEVEE042").GetMessage(CultureInfo.InvariantCulture);
        var pasted = Regex.Match(message, "Fix: (<Picture [^>]*) />").Groups[1].Value;
        // What it pastes is what the docs' web, an SDK Razor project the solution builds, renders the same image with.
        Assert.Equal("<Picture Image=\"@NoNotes.Images.EmptyNotebook\" Alt=\"An empty notebook\"", pasted);
        Assert.Contains(pasted, File.ReadAllText(Path.Combine(Root(), "docs", "Examples", "Examples.Web", "Components", "Notes", "NoNotes.razor")), StringComparison.Ordinal);
    }

    [Fact]
    public void An_outcome_no_test_asserts_is_told_the_send_the_assertion_or_the_answer_that_tests_it()
    {
        Assert.Contains("var result = await <yourDispatcher>.{2}(new {1}(<YourArguments>), <YourPrincipal>, <yourCancellationToken>);", Fix("LEVEE127", "no test here sends it"), StringComparison.Ordinal);
        Assert.Contains("InboundCallers.InScope(\"<your-source>\", \"public.<your_table>\", <yourConnection>, <yourScope>) (InboundCallers.UnderParent for a parent's)",
            Fix("LEVEE127", "no test here sends it"), StringComparison.Ordinal);
        Assert.Contains("Outcomes.Failed(await <yourDispatcher>.SendAsync(new {2}(<YourArguments>), <YourPrincipal>, <yourCancellationToken>), ErrorKind.<YourKind>, \"{1}\");",
            Fix("LEVEE127", "asserts it by its kind and code"), StringComparison.Ordinal);
        Assert.Contains("on the wire AddLeveeVendorWire(\"{0}\") returned, kept in a field, property or local, before what sends {1}: <yourWire>.Answers({3}); or, with the body it reads, <yourWire>.AnswersJson({3}, <yourJson>), or, for a document it reads as its bytes, <yourWire>.AnswersBody({3}, \"<your/media-type>\", <yourBytes>);",
            Fix("LEVEE127", "on {0}'s wire"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_code_asserted_on_no_send_is_told_to_assert_the_sends_own_result()
    {
        Assert.Contains("var result = await <yourDispatcher>.{2}; Outcomes.Failed(result, ErrorKind.<YourKind>, \"{0}\");", Fix("LEVEE128", "which no dispatcher's send or subscription here answered"), StringComparison.Ordinal);
        Assert.Contains("Outcomes.Failed(<yourResult>, ErrorKind.<YourKind>, \"<YourCode>\");", Fix("LEVEE128", "isn't a constant"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_ports_property_or_event_is_told_to_be_a_method_taking_the_steps_token()
    {
        var message = Rules.Where(r => r.Id == "LEVEE142").Select(r => r.MessageFormat.ToString(CultureInfo.InvariantCulture))
            .Single(m => m.Contains("whose accessors take no CancellationToken", StringComparison.Ordinal));

        Assert.Contains("a port that runs long declares only methods and indexers, each taking the step's token", message, StringComparison.Ordinal);
        Assert.Contains("Fix: declare a method that takes the step's token, last, and answers what the step waits for: Task<Result<YourResult>> {1}Async(<YourArguments>, CancellationToken ct);",
            message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_ports_method_that_answers_no_task_is_told_to_answer_one()
    {
        Assert.StartsWith("Fix: return a task the step awaits, and take the step's token, last: Task<Result<YourResult>> {1}(<YourArguments>, CancellationToken ct);",
            Fix("LEVEE142", "the long step waits only for a task"), StringComparison.Ordinal);
    }

    private static string Fix(string id, string? saying = null)
    {
        var message = Rules.Where(r => r.Id == id).Select(r => r.MessageFormat.ToString(CultureInfo.InvariantCulture))
            .Single(m => saying is null || m.Contains(saying, StringComparison.Ordinal));
        return message[message.IndexOf("Fix: ", StringComparison.Ordinal)..];
    }

    [Fact]
    public void A_consent_mapped_apart_is_told_the_one_call_and_what_of_its_own_to_delete()
    {
        var callback = Fix("LEVEE253", "maps a consent's callback alone");
        var begin = Fix("LEVEE253", "LeveeConsent.Begin");

        Assert.StartsWith("Fix: map all three at once, the form's page at your form's path, its POST the begin, {1}; ", callback, StringComparison.Ordinal);
        Assert.Contains("then delete the begin's route and the form page's route", callback, StringComparison.Ordinal);
        Assert.Contains("then delete this route, the form page's route and the callback's MapLeveeConsent", begin, StringComparison.Ordinal);
        // What made the consent's request by hand, or its callback, is sent to the same one call.
        Assert.All([Fix("LEVEE250"), Fix("LEVEE252")], fix =>
            Assert.Contains("app.MapLeveeConsent<YourFormPage>(\"<your-form-path>\", (string <yourKey>) => new <YourConnect>(<yourKey>), \"<your-callback>\", "
                + "callback => new <YourFinish>(callback))", fix, StringComparison.Ordinal));
    }

    [Fact]
    public void An_isolation_given_a_type_no_key_is_moves_out_of_the_migration_that_made_the_column()
    {
        var fix = Fix("LEVEE189");

        Assert.StartsWith("Fix: drop it, {0}(\"<your_table>\", \"<YourScopeColumn>\")", fix, StringComparison.Ordinal);
        Assert.Contains("Where the column is of a type no key is (numeric), it moves first: take the call out of this migration", fix, StringComparison.Ordinal);
        Assert.Contains("drop Levee's policy on the table if one exists, alter the column to bigint where every owner is a whole number in its range, "
            + "else to text, one spelling per owner, then the call", fix, StringComparison.Ordinal);
        Assert.Contains("so a new database replaying this one never installs on the old type", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_modules_model_and_its_mapping_name_their_conventional_shapes()
    {
        Assert.Contains("[ModuleModel] internal static void {2}(ModelBuilder modelBuilder)", Fix("LEVEE185"), StringComparison.Ordinal);
        Assert.Contains("in {2}'s OnModelCreating, modelBuilder.MapModules() on the ModelBuilder it's given", Fix("LEVEE186", "doesn't map its model"), StringComparison.Ordinal);
        Assert.Contains("call modelBuilder.MapModules() in {0}'s OnModelCreating", Fix("LEVEE186", "AddLeveePostgres<{0}>"), StringComparison.Ordinal);
        Assert.Contains("map the module with modelBuilder.MapModules() and name nothing else of it", Fix("LEVEE002", "another Adapter project"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_contexts_unmapped_module_is_mapped_by_the_line_its_fix_shows()
    {
        var module = await ModuleModelTests.Module();
        const string Context = "namespace Acme.Adapters;\npublic sealed class AcmeDb : DbContext\n{\n    protected override void OnModelCreating(ModelBuilder modelBuilder) { {0} }\n}";
        var refused = await ModuleModelTests.Compile("Adapter", "Acme.Adapters", Context.Replace("{0}", "", StringComparison.Ordinal), module);

        var line = Pasted(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE186")), @"^Fix: in AcmeDb's OnModelCreating, (?<code>modelBuilder\.MapModules\(\)) on the ModelBuilder");
        var output = await ModuleModelTests.Compile("Adapter", "Acme.Adapters", Context.Replace("{0}", line + ";", StringComparison.Ordinal), module);

        Assert.Empty(output.Errors);
    }

    [Fact]
    public void A_Host_parts_fixes_name_their_conventional_shapes()
    {
        Assert.Contains("public static IEndpointRouteBuilder <YourMapping>(this IEndpointRouteBuilder endpoints, Func<HttpContext, Principal?> caller)",
            Fix("LEVEE021", "in a Host part"), StringComparison.Ordinal);
        Assert.StartsWith("Fix: {2} ", Fix("LEVEE196", "a module's Host part"), StringComparison.Ordinal);
        Assert.Contains("internal sealed class {2} in the project's namespace", Fix("LEVEE197"), StringComparison.Ordinal);
        Assert.Contains("<ProjectReference Include=\"<YourModuleAdapters>\" />, from the Adapter project that declares the app's context", Fix("LEVEE198", "a Host part sending"), StringComparison.Ordinal);
        // The Host side of a module of Levee's own: its fixes are built from its own Add… and Map…, as a part's mapping is.
        Assert.StartsWith("Fix: {3} ", Fix("LEVEE196", "module {2}, and calls none of its mappings"), StringComparison.Ordinal);
        Assert.StartsWith("Fix: {3} ", Fix("LEVEE196", "doesn't activate it"), StringComparison.Ordinal);
        Assert.Contains("reference {2}'s package from the Adapter project that declares the app's context", Fix("LEVEE198", "the Host side of Levee's module"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_providers_development_fixes_name_their_conventional_shapes()
    {
        var undeclared = Fix("LEVEE205");
        Assert.Contains("[StandIn(typeof({0}))] internal sealed class {0}StandIn : I{0}StandIn, a member per action", undeclared, StringComparison.Ordinal);
        foreach (var way in new[] { "Dev = DevUses.Sandbox", "Dev = DevUses.Local", "Dev = DevUses.Off", "Dev = DevUses.Drop", "Dev = DevUses.Real, Because = " })
        {
            Assert.Contains(way, undeclared, StringComparison.Ordinal);
        }
        Assert.Contains("Dev = DevUses.Off", Fix("LEVEE206"), StringComparison.Ordinal);
        Assert.Contains("[StandIn(typeof({0}))]", Fix("LEVEE206"), StringComparison.Ordinal);
        Assert.Contains("Dev = DevUses.Real, Because = \"<what no stand-in, sandbox or emulator gives>\"", Fix("LEVEE207"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_providers_missing_stand_in_is_answered_by_the_class_its_fix_shows()
    {
        const string Provider = """
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            using Levee.Http;

            namespace App.Adapters;

            [Provider("zip_lookup")]
            internal sealed class ZipApi(ProviderClient<ZipApi> zips)
            {
                [ProviderAction("zips.find", Acts.Reads)]
                public Task<Result<ZipPlace>> FindAsync(string zip, CancellationToken ct) => zips.SendAsync<ZipPlace>(ProviderRequest.Get("zips/" + zip), ct);
            }

            internal sealed record ZipPlace(string City);

            """;
        MetadataReference[] references = [MetadataReference.CreateFromFile(typeof(IOperation).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Levee.Http.ProviderClient<>).Assembly.Location)];
        var refused = await Probe.CompileAsync("Adapter", Provider, "App.Adapters", references);

        var line = Pasted(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE205")), @"a stand-in beside it \(the default\), (?<code>\[StandIn\(typeof\(ZipApi\)\)\] internal sealed class ZipApiStandIn : IZipApiStandIn)");
        var output = await Probe.CompileAsync("Adapter", Provider + line + " { public StandInAnswer<ZipPlace> Find(StandInRequest request) => new ZipPlace(\"Springfield\"); }\n",
            "App.Adapters", references);

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_platforms_answer_in_an_earlier_shape_is_rewritten_as_the_member_its_fix_shows()
    {
        const string Provider = """
            using System.Net;
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            using Levee.Http;

            namespace App.Adapters;

            [Provider("billing", Platform = true)]
            internal sealed class BillingApi(ProviderClient<BillingApi> platform)
            {
                [ProviderAction("invoices.find", Acts.Reads)]
                public Task<Result<Invoice?>> FindAsync(Find input, CancellationToken ct) => platform.SendAsync(ProviderRequest.Post("invoices.find", input), static reply => reply.Answer<Invoice?>("?"), ct);
            }

            internal sealed record Find(string Id);
            internal sealed record Invoice(string Id);

            [StandIn(typeof(BillingApi))]
            internal sealed class BillingStandIn : IBillingApiStandIn
            {

            """;
        MetadataReference[] references = [MetadataReference.CreateFromFile(typeof(IOperation).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Levee.Http.ProviderClient<>).Assembly.Location)];
        var refused = await Probe.CompileAsync("Adapter", Provider + "    public StandInAnswer Find(StandInRequest request) => StandInAnswer.Json(HttpStatusCode.OK, new Invoice(\"1\"));\n}\n",
            "App.Adapters", references);

        var line = Pasted(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE213")), @"answer it as IBillingApiStandIn asks, (?<code>public .+ => <YourAnswer>;)", ("<YourAnswer>", "new Invoice(input.Id)"));
        var output = await Probe.CompileAsync("Adapter", Provider + "    " + line + "\n}\n", "App.Adapters", references);

        Assert.Equal("public StandInAnswer<Invoice?>? Find(Find input, StandInRequest request) => new Invoice(input.Id);", line);
        Assert.Empty(output.Errors);
    }

    [Fact]
    public void A_subscriptions_input_read_by_hand_is_told_the_member_that_has_it()
    {
        Assert.Contains("take it as the member's input parameter, as its generated interface declares it: <YourInput> input, StandInRequest request",
            Fix("LEVEE020", "reads what a platform's subscription was asked with"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_stand_in_by_hands_fix_names_its_declaration()
    {
        Assert.Contains("[StandIn(typeof(<YourApi>))] internal sealed class <YourApi>StandIn : I<YourApi>StandIn, a member per action", Fix("LEVEE020", "registers a stand-in by hand"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_deliverys_fixes_name_their_conventional_shapes()
    {
        Assert.Contains("[Delivers(DeliveryChannel.<YourChannel>)] beside its [ProviderAction]", Fix("LEVEE208"), StringComparison.Ordinal);
        Assert.Contains("nameof({0}.<YourAction>)", Fix("LEVEE208"), StringComparison.Ordinal);
        Assert.Contains("[ProviderAction(\"<your-action>\", Acts.ByKey)] where the vendor holds a send to the idempotency key it carries", Fix("LEVEE209"), StringComparison.Ordinal);
        Assert.Contains("[ProviderAction(\"<your-action>\", Acts.Once)] with its landed read where the vendor holds it to none", Fix("LEVEE209"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_test_database_that_says_no_drains_is_told_each_setting_that_does()
    {
        var fix = Fix("LEVEE211");

        Assert.Contains("Plan = LeveeOwnerPlan.Of(<YourRegisteredServices>)", fix, StringComparison.Ordinal);
        Assert.Contains("DrainRole = \"<yourDrainRole>\" for a drain kept on a connection string of its own", fix, StringComparison.Ordinal);
        Assert.Contains("DrainRole = null where no Host under test runs a drain", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_partitions_delivery_alone_is_told_the_organizations_beside_it()
    {
        var fix = Fix("LEVEE212");

        Assert.Contains("an operation of its own declared as {0} is, beside the partition's: .DeliverToParents(invite => new <YourSendOrganizationInvitation>(", fix,
            StringComparison.Ordinal);
        Assert.Contains("invite.Partition, string.Join(\", \", invite.RoleNames), invite.Expires", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void An_external_scheme_without_external_logins_is_told_where_sign_in_composes_them()
    {
        var fix = Fix("LEVEE280");

        Assert.Contains("builder.AddLeveeHost(host => host.Identity(o => o.SignIn.ExternalLogins(), auth => auth.{1}))", fix, StringComparison.Ordinal);
        Assert.Contains("or take the scheme out", fix, StringComparison.Ordinal);
        Assert.Contains("users, passwords and tokens stay the Host's, builder.AddLeveeHost(host => host.Identity(o => <YourSignIn>))", Fix("LEVEE043"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_providers_key_taken_from_the_container_is_told_the_registration_that_sends_it()
    {
        var fix = Fix("LEVEE270");

        Assert.Contains("services.AddLeveeProvider<{2}>(http => http.BaseAddress = <YourVendorUri>).AddLeveeKey(ProviderKey.Bearer<{1}>(key => key.<YourKey>))", fix, StringComparison.Ordinal);
        Assert.Contains("(Header, Headers, Basic or Query where the vendor reads it there)", fix, StringComparison.Ordinal);
        Assert.Contains("from the provider's settings record", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_taken_from_Levees_own_and_a_modules_unnamed_operation_are_told_their_shapes()
    {
        Assert.Contains("[Operation(\"<your-area>.<your-verb>\", \"<your-access>\")]", Fix("LEVEE261", "beginning levee."), StringComparison.Ordinal);
        Assert.Contains("name it levee.<module>.<verb>, its access word levee.<set>.read or levee.<set>.write", Fix("LEVEE261", "is an operation of Levee's module"),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Two_operations_sharing_an_MCP_tool_name_are_told_to_keep_the_one_clients_call() =>
        Assert.Contains("keep the one clients already call", Fix("LEVEE103", "would both be the MCP tool"), StringComparison.Ordinal);

    [Fact]
    public void An_invitations_acceptance_without_the_module_is_told_the_reference_that_composes_it()
    {
        Assert.Contains("reference Levee.Invitations from the Adapter project that declares the app's context (<PackageReference Include=\"Levee.Invitations\" />)",
            Fix("LEVEE235", "Joins = Join.Invited"), StringComparison.Ordinal);
        Assert.Contains("LeveeSchema.Modules(LeveeComposition.Modules)", Fix("LEVEE235", "Joins = Join.Invited"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("composes what takes")]
    [InlineData("configures LeveeOptions")]
    public void A_port_or_options_without_its_module_is_told_the_package_that_composes_it(string saying)
    {
        var fix = Fix("LEVEE235", saying);

        Assert.Contains("from the Adapter project that declares the app's context (<PackageReference Include=", fix, StringComparison.Ordinal);
        Assert.Contains("LeveeSchema.Modules(LeveeComposition.Modules)", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void What_a_modules_Host_side_declares_is_told_its_reference_and_the_modules_place()
    {
        Assert.StartsWith("Fix: reference {2} from {0} (<PackageReference Include=\"{2}\" />), and {3} from the Adapter project that declares the app's context, not from {0}",
            Fix("LEVEE235", "the Host side of Levee's module"), StringComparison.Ordinal);
        Assert.Contains("where {0} calls what {3} declares ({4}), it references {3}, the module's Host side, in {2}'s place (<PackageReference Include=\"{3}\" />)",
            Fix("LEVEE210", "calls what {3} declares"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_credential_handed_on_by_what_reaches_every_holder_is_sent_by_its_holders_call()
    {
        var fix = Fix("LEVEE216");

        Assert.Contains("send it from an operation its holder calls (its caller an IHeldPrincipal)", fix, StringComparison.Ordinal);
        Assert.Contains("Internal = true operation whose input names the holder (IHeldOperation.HolderKey)", fix, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Host_parts_unmapped_part_is_mapped_by_the_line_its_fix_shows()
    {
        var part = await HostPartTests.PartAsync();
        const string Host = "using Acme.Billing.Host;\nnamespace Acme.Host;\npublic static class Program { public static void Map(WebApplication app) { {0} } }";
        var refused = await HostPartTests.Compile("Host", "Acme.Host", Host.Replace("{0}", "", StringComparison.Ordinal), part);

        var line = Pasted(Shown(Assert.Single(refused.Errors, d => d.Id == "LEVEE196")), @"beside MapLeveeOperations: (?<code>app\.MapBilling\(<YourCaller>\))",
            ("<YourCaller>", "http => null"));
        var output = await HostPartTests.Compile("Host", "Acme.Host", Host.Replace("{0}", line + ";", StringComparison.Ordinal), part);

        Assert.Empty(output.Errors);
    }

    [Fact]
    public void Every_rule_is_one_LEVEE006_holds_the_build_configuration_to()
    {
        var held = (string[])typeof(OperationGenerator).Assembly.GetType("Levee.Analyzers.Descriptors")!.GetField("Ids")!.GetValue(null)!;

        Assert.Equal(Rules.Select(r => r.Id).Distinct().Order(StringComparer.Ordinal), held.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_rule_is_explained()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Levee.slnx")))
        {
            dir = dir.Parent;
        }
        var docs = File.ReadAllText(Path.Combine(dir.FullName, "docs", "rules.md"));

        Assert.All(Rules, r => Assert.Contains($"## {r.Id}: {r.Title}", docs, StringComparison.Ordinal));
    }
}
