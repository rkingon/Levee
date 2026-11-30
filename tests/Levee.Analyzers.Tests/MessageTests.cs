using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;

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
    private static readonly string[] FixFromCallSite = ["LEVEE008", "LEVEE011", "LEVEE104", "LEVEE108", "LEVEE115", "LEVEE119"];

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
        Assert.Contains("None is only for a write that must never run twice and is never a job", fix, StringComparison.Ordinal);
        Assert.True(fix.IndexOf("None", StringComparison.Ordinal) > fix.IndexOf("Conflicts", StringComparison.Ordinal), fix);
    }

    [Fact]
    public void A_read_secret_tells_the_two_marks_apart()
    {
        var fix = Fix("LEVEE116");

        Assert.Contains("[property: Personal]", fix, StringComparison.Ordinal);
        Assert.Contains("answered only by the write that makes it", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Projections_caller_and_a_Tools_composition_name_their_conventional_shapes()
    {
        var messages = Rules.Select(r => r.MessageFormat.ToString(CultureInfo.InvariantCulture)).ToList();

        Assert.Contains(messages, m => m.Contains("in a Projection project", StringComparison.Ordinal)
            && m.Contains("MapSharedNote(this IEndpointRouteBuilder endpoints, Func<HttpContext, ValueTask<Principal>> caller)", StringComparison.Ordinal)
            && m.Contains("a LinkPrincipal for that one note", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("which a Tool may not use", StringComparison.Ordinal)
            && m.Contains("call the Composition's registration alone (AddX), never its mapping (MapX)", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("LEVEE012", "does I/O of its own in a Web project")]
    [InlineData("LEVEE008", "which reaches the database or the queue")]
    public void A_webs_own_IO_is_told_to_send_through_its_client(string id, string saying)
    {
        var fix = Fix(id, saying);

        Assert.StartsWith("Fix: ", fix, StringComparison.Ordinal);
        Assert.Contains("through the LeveeClient", fix, StringComparison.Ordinal);
        Assert.Contains("services.AddLeveeClient(LeveeCatalog.Catalog, http => http.BaseAddress = platform)", fix, StringComparison.Ordinal);
        Assert.Contains("a DelegatingHandler added to what that returns", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_webs_package_is_told_where_a_vendor_a_pure_library_and_a_browser_script_go()
    {
        var fix = Fix("LEVEE008", "a web is ASP.NET Core");

        Assert.Contains("a port in Application, implemented by an Adapter, and the web sends the operation whose handler takes it through the LeveeClient", fix, StringComparison.Ordinal);
        Assert.Contains("(no I/O, like Markdig or Humanizer) goes in <LeveeAllowedReferences>", fix, StringComparison.Ordinal);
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
    public void A_web_is_named_where_it_reaches_the_platform_and_takes_the_clock()
    {
        Assert.Contains("a Client or a Web reaches the application only by sending its operations through the LeveeClient", Fix("LEVEE002", "it may reference only"),
            StringComparison.Ordinal);
        Assert.Contains("a Client or a Web sends the operation whose handler takes that port", Fix("LEVEE002", "Levee.Http, the provider client"), StringComparison.Ordinal);
        Assert.Contains("Only Composition, a Host, a Tool or a Web uses TimeProvider.System", Fix("LEVEE003", "uses TimeProvider.System"), StringComparison.Ordinal);
    }

    [Fact]
    public void An_effect_outside_the_platform_is_held_to_Idempotent_by_how_Levee_Http_acts()
    {
        var fix = Fix("LEVEE105", "acts outside the platform");

        Assert.StartsWith("Fix: declare Idempotency = Idempotency.Idempotent", fix, StringComparison.Ordinal);
        Assert.Contains("the vendor's idempotency key taken from this operation's input", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_check_that_acts_is_told_where_acting_belongs()
    {
        var fix = Fix("LEVEE117", "and what it would send, enqueue or call");

        Assert.Contains("from the handler of the operation that does it", fix, StringComparison.Ordinal);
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

        Assert.StartsWith("Fix: the port's adapter reads, and holds nothing that sends, enqueues or resolves services", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_vendor_key_is_told_what_to_write_it_of_and_where()
    {
        var made = Fix("LEVEE023", "which isn't what the action was handed");
        var missing = Fix("LEVEE023", "isn't written in the send with one");

        // A key of the thing's id alone makes every send about it one act: the second is answered as the first.
        Assert.StartsWith("Fix: take the key as a parameter of the action, a send id naming the one send it's for (WithIdempotencyKey(sendId))", made, StringComparison.Ordinal);
        Assert.Contains("(WithIdempotencyKey(sendId)): give each intended send its own stable key, made of what durably names it (an entity and its period, the event that calls for it) and kept in the input of the job that sends", made, StringComparison.Ordinal);
        Assert.Contains("the entity's id alone only for an action meant once per entity, ever", made, StringComparison.Ordinal);
        Assert.Contains("the action's other parameters", made, StringComparison.Ordinal);
        Assert.Contains("vendor.SendAsync(ProviderRequest.Post(\"charges\", charge).WithIdempotencyKey(sendId), ct)", missing, StringComparison.Ordinal);
        Assert.DoesNotContain("orderId", made + missing, StringComparison.Ordinal);
    }

    [Fact]
    public void A_vendor_key_made_of_a_parameter_the_action_writes_is_told_to_leave_it_as_handed()
    {
        var fix = Fix("LEVEE023", "which it {2}");

        Assert.StartsWith("Fix: take a key's parameters by value and never write them or their members in the action", fix, StringComparison.Ordinal);
        Assert.Contains("WithIdempotencyKey(sendId)", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_vendor_key_that_may_read_another_each_run_is_told_what_can_hold_it()
    {
        var fix = Fix("LEVEE023", "which may read another each run");

        Assert.StartsWith("Fix: take the stable key as a parameter", fix, StringComparison.Ordinal);
        Assert.Contains("public sealed record Charge(string SendId)", fix, StringComparison.Ordinal);
        Assert.Contains("WithIdempotencyKey(charge.SendId)", fix, StringComparison.Ordinal);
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

        Assert.StartsWith("Fix: declare it in Contracts, [ProductEvent] public sealed record FirstInvoiceSent(Guid InvoiceId, int Cents)", fix, StringComparison.Ordinal);
        Assert.Contains("context.Track(new FirstInvoiceSent(invoice.Id, invoice.Cents))", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void An_events_name_compared_by_hand_is_told_to_ask_by_type()
    {
        var fix = Fix("LEVEE119", "is compared to");

        Assert.StartsWith("Fix: ask by type, e.Is<IssueInvoice>()", fix, StringComparison.Ordinal);
        Assert.Contains("o.Filter.On<IssueInvoice>()", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_webs_rules_name_the_conventional_shape()
    {
        Assert.Contains("export default class XName extends LeveeElement", Fix("LEVEE025", "makes this web interactive"), StringComparison.Ordinal);
        Assert.Contains("a component marked [Fragment(\"/route\")]) that <HxRegion Get=\"@Name.For(...)\"> fetches", Fix("LEVEE025", "makes this web interactive"), StringComparison.Ordinal);
        Assert.Contains("app.MapLeveeWeb<App>()", Fix("LEVEE025", "Razor Pages or MVC view"), StringComparison.Ordinal);
        Assert.Contains("hx-trigger=\"load\"", Fix("LEVEE025", "streams its render"), StringComparison.Ordinal);
        Assert.Contains("ui/src/main.css, under @layer components", Fix("LEVEE026", "is scoped CSS"), StringComparison.Ordinal);
        Assert.Contains("@import \"./money.css\";", Fix("LEVEE026", "a stylesheet, from a script"), StringComparison.Ordinal);
        Assert.StartsWith("Fix: add ui/src/elements/{0}.ts (in the app's shared Web project when more than one web shows it), export default class {2} extends LeveeElement", Fix("LEVEE027", "nothing ever defines it"), StringComparison.Ordinal);
        Assert.Contains("connected(signal)", Fix("LEVEE028"), StringComparison.Ordinal);
        Assert.Contains("this.on({1}, 'type', listener)", Fix("LEVEE033"), StringComparison.Ordinal);
        Assert.StartsWith("Fix: a web that has to run it in the browser raises its budget, levee({{ scriptBudget: n }}) in ui/vite.config.ts", Fix("LEVEE034"), StringComparison.Ordinal);
        Assert.Contains("move the heavy element to a page of its own, so only that page loads it, or use a lighter library", Fix("LEVEE034"), StringComparison.Ordinal);
    }

    [Fact]
    public void Htmx_by_hand_is_told_which_component_writes_it_and_what_stays_the_markups()
    {
        var fix = Fix("LEVEE035", "by hand: htmx wired by strings");

        Assert.StartsWith("Fix: let Levee.Web's components write it, to the URL the build writes for a fragment (a component marked [Fragment(\"/{{team}}/products/list\")], ProductList.For(team))", fix, StringComparison.Ordinal);
        Assert.Contains("<HxRegion Get=\"@ProductList.For(Team)\"> fetches into itself (its content the first paint; Push=\"@ProductEvents.Changed\" morphs in what its page's stream pushes", fix, StringComparison.Ordinal);
        Assert.Contains("<HxForm Post=\"@SaveNote.For(Tenant)\"> posts and is answered in its own place", fix, StringComparison.Ordinal);
        Assert.Contains("<HxButton Post=\"@ArchiveNote.For(Tenant, note.Id)\"> sends one thing and morphs its region", fix, StringComparison.Ordinal);
        Assert.Contains("yours to write are hx-target=\"this\" and hx-target=\"closest x-tag\"", fix, StringComparison.Ordinal);
        Assert.Contains("<HxLive Stream=\"@($\"/{{Team}}/products/live\")\"> opens the page's one stream (sse-connect)", fix, StringComparison.Ordinal);
        Assert.Contains("<HxFeed Html=\"@event\"> adds what it streams (sse-swap)", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void An_event_the_build_cant_type_is_told_its_declaration_and_how_its_raised()
    {
        var fix = Fix("LEVEE035", "declares an HxEvent");

        Assert.StartsWith("Fix: declare it once, made from its name, its detail a record of what TypeScript reads as it's sent", fix, StringComparison.Ordinal);
        Assert.Contains("public static readonly HxEvent<NoteSaved> Saved = new(\"note-saved\");", fix, StringComparison.Ordinal);
        Assert.Contains("Http.Response.Trigger(NoteEvents.Saved, new NoteSaved(...))", fix, StringComparison.Ordinal);
        Assert.Contains("ui/.levee/events.d.ts", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_fragment_the_build_cant_write_a_url_for_is_told_its_conventional_shape()
    {
        Assert.Contains("@attribute [Fragment(\"/{{team}}/products/list\")] with [Parameter] public string Team {{ get; set; }} = \"\"", Fix("LEVEE035", "so the build can't write its URL"), StringComparison.Ordinal);
        Assert.StartsWith("Fix: declare it on the component itself, by that name, as a type a route carries: [Parameter] public string {3} {{ get; set; }}", Fix("LEVEE035", "'s route names"), StringComparison.Ordinal);
        Assert.Contains("value object that parses, IParsable<T>", Fix("LEVEE035", "'s route names"), StringComparison.Ordinal);
        Assert.StartsWith("Fix: call the URL the build writes for the fragment, ProductList.For(team)", Fix("LEVEE035", "makes a fragment's URL by hand"), StringComparison.Ordinal);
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

        Assert.Contains("Chart.register(...) or dayjs.extend(...) goes in the connected hook of the element that uses it, where registering again is a no-op", fix, StringComparison.Ordinal);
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
        Assert.Contains("a TimeProvider taken through the constructor", fix, StringComparison.Ordinal);
        Assert.Contains("a form's id is rendered by the server with the form (a hidden input) and kept across a 422, so a resubmit conflicts", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void An_element_that_builds_dom_is_told_to_clone_the_servers_template()
    {
        var fix = Fix("LEVEE031");

        Assert.Contains("never a shadow root or an element made with document.createElement", fix, StringComparison.Ordinal);
        Assert.Contains("template.content.cloneNode(true)", fix, StringComparison.Ordinal);
    }

    private static string Fix(string id, string? saying = null)
    {
        var message = Rules.Where(r => r.Id == id).Select(r => r.MessageFormat.ToString(CultureInfo.InvariantCulture))
            .Single(m => saying is null || m.Contains(saying, StringComparison.Ordinal));
        return message[message.IndexOf("Fix: ", StringComparison.Ordinal)..];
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
