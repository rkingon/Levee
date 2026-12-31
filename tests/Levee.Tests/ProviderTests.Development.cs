using System.Net;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VendorAnswers = Levee.Http.Vendor;

namespace Levee.Tests;

/// <summary>
/// What a provider's sends reach in Development: answered at the transport's edge, so the pipeline above runs as it does
/// for the vendor, and only where the container's host environment is Development.
/// </summary>
public sealed partial class ProviderTests
{
    private sealed class HostIn(string environment) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environment;
        public string ApplicationName { get; set; } = "Levee.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    /// <summary>The test vendor's stand-in, as its generated interface's dispatch registers it: a test project's provider has none generated.</summary>
    private static void StandIn(IServiceCollection services, Func<string, StandInRequest, StandInAnswer?> answer, string? scenario = null) =>
        StandInRegistry.Add<Vendor>(services, scenario is null ? typeof(VendorStandIn) : typeof(VendorScenario), scenario, (_, action, request) => answer(action, request));

    private sealed class VendorStandIn;

    private sealed class VendorScenario;

    /// <param name="environment">The host environment, or null for a container with none (a unit test's).</param>
    /// <param name="variables">What the process's environment hands the Host.</param>
    private Vendor Developing(string? environment = "Development", Action<IServiceCollection>? more = null, Action<ProviderOptions>? options = null,
        IReadOnlyDictionary<string, string>? variables = null, Action<IHttpClientBuilder>? client = null) =>
        Services(options, client, more: services =>
        {
            if (environment is not null)
            {
                services.AddSingleton<IHostEnvironment>(new HostIn(environment));
            }
            services.AddSingleton(new DevProviderVariables(name => variables?.GetValueOrDefault(name)));
            more?.Invoke(services);
        }).GetRequiredService<Vendor>();

    [Fact]
    public async Task A_stand_ins_answer_is_read_by_the_actions_own_read_and_nothing_reaches_the_transport()
    {
        var vendor = Developing(more: s => StandIn(s, (action, request) => action == "lookup"
            ? (StandInAnswer)(StandInAnswer<Quote>)new Quote(request.Path["parts/".Length..], 4.5m)
            : null));

        var quote = await vendor.LookupAsync("p-1", Ct);

        Assert.Equal(new Quote("p-1", 4.5m), quote.Value);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_stand_ins_vendor_failure_is_the_actions_read_to_make_sense_of()
    {
        var vendor = Developing(more: s => StandIn(s, (_, _) => VendorAnswers.NotFound()));

        var found = await vendor.FindAsync("gone", Ct);

        Assert.True(found.IsSuccess);
        Assert.Null(found.Value);
    }

    [Fact]
    public async Task A_rate_limit_a_stand_in_answers_is_the_callers_to_keep_with_its_wait()
    {
        var vendor = Developing(more: s => StandIn(s, (_, _) => VendorAnswers.RateLimited(TimeSpan.FromSeconds(30))));

        var quote = await vendor.LookupAsync("p", Ct);

        Assert.Equal(LeveeErrors.ProviderRateLimited, quote.Error!.Code);
        Assert.Equal(TimeSpan.FromSeconds(30), quote.Error.RetryAfter);
    }

    [Fact]
    public async Task A_stand_in_that_never_answers_times_out_each_attempt_and_is_tried_again()
    {
        var asked = 0;
        var vendor = Developing(more: s => StandIn(s, (_, _) =>
        {
            Interlocked.Increment(ref asked);
            return VendorAnswers.Timeout();
        }), options: o =>
        {
            o.Retries = 1;
            o.AttemptTimeout = TimeSpan.FromMilliseconds(50);
        });

        var quote = await vendor.LookupAsync("p", Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, quote.Error!.Code);
        Assert.Equal(2, asked);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_run_that_turns_a_provider_off_fails_every_attempt_as_the_vendor_down_and_records_the_billed_send()
    {
        var vendor = Developing(options: o => o.Retries = 2, variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=off" });

        var price = await Charging(() => vendor.PriceAsync("p", Ct));

        Assert.Equal(LeveeErrors.ProviderUnavailable, price.Error!.Code);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task Outside_development_a_stand_in_is_never_asked()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var vendor = Developing(environment: "Production", more: s => StandIn(s, (_, _) => throw new InvalidOperationException("asked")));
        var quote = await vendor.LookupAsync("p", Ct);

        Assert.Equal(2m, quote.Value.Price);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_container_with_no_host_environment_sends_to_the_vendor()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Developing(environment: null, more: s => StandIn(s, (_, _) => throw new InvalidOperationException("asked"))).LookupAsync("p", Ct);

        Assert.Equal(2m, quote.Value.Price);
    }

    [Fact]
    public async Task A_provider_a_test_fakes_meets_nothing_of_developments()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Developing(more: s =>
        {
            StandIn(s, (_, _) => throw new InvalidOperationException("asked"));
            s.AddSingleton(new FakedWire("vendor"));
        }).LookupAsync("p", Ct);

        Assert.Equal(2m, quote.Value.Price);
    }

    [Fact]
    public async Task A_scenario_the_run_chooses_answers_in_the_stand_ins_place()
    {
        var vendor = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor:scenario=slow" }, more: s =>
        {
            StandIn(s, (_, _) => (StandInAnswer)(StandInAnswer<Quote>)new Quote("p", 1m));
            StandIn(s, (_, request) => (StandInAnswer)(StandInAnswer<Quote>)new Quote(request.Scenario!, 9m), scenario: "slow");
        });

        var quote = await vendor.LookupAsync("p", Ct);

        Assert.Equal(new Quote("slow", 9m), quote.Value);
    }

    [Fact]
    public async Task A_stand_in_answering_what_was_recorded_with_nothing_recorded_is_refused_with_how_to_record_it()
    {
        var vendor = Developing(more: s => StandIn(s, (_, _) => VendorAnswers.Recorded()));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.LookupAsync("p", Ct));

        Assert.Contains("dotnet levee dev --record vendor", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_recorded_answer_is_kept_without_its_credential_and_replayed_without_sending_again()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
            var recording = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings },
                more: s => StandIn(s, (_, _) => VendorAnswers.Recorded()), options: _ => { });

            Assert.Equal(2m, (await recording.LookupAsync("p", Ct)).Value.Price);
            Assert.Equal(2m, (await recording.LookupAsync("p", Ct)).Value.Price);
            Assert.Single(_transport.Sent);

            var kept = Directory.GetFiles(recordings, "*.json", SearchOption.AllDirectories);
            Assert.DoesNotContain(kept, f => File.ReadAllText(f).Contains("Bearer", StringComparison.Ordinal));
            Assert.Equal("*\n", File.ReadAllText(Path.Combine(recordings, ".gitignore")));

            var replaying = Developing(variables: new Dictionary<string, string> { [DevProviders.RecordingsVariable] = recordings },
                more: s => StandIn(s, (_, _) => VendorAnswers.Recorded()));
            Assert.Equal(2m, (await replaying.LookupAsync("p", Ct)).Value.Price);
            Assert.Single(_transport.Sent);
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task A_recorded_answer_keeps_only_the_record_its_action_reads()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            // A member the record doesn't name (a vendor's session token, added without notice) is never written back.
            _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2,"session_token":"live-secret"}""");
            var vendor = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings });

            await vendor.LookupAsync("p", Ct);

            var kept = Assert.Single(Directory.GetFiles(recordings, "*.json", SearchOption.AllDirectories));
            using var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllText(kept));
            var body = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(saved.RootElement.GetProperty("body").GetString()!));
            Assert.Contains("\"price\"", body, StringComparison.Ordinal);
            Assert.DoesNotContain("live-secret", body, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task An_answer_read_by_the_actions_own_read_is_passed_through_and_not_kept()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
            var vendor = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings });

            Assert.Equal(2m, (await vendor.FindAsync("p", Ct)).Value!.Price);
            Assert.Empty(Directory.GetFiles(recordings, "*.json", SearchOption.AllDirectories));
            Assert.Contains(_logs.Written, w => w.Contains("wasn't recorded", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task Reads_that_differ_only_in_a_member_named_like_a_credential_or_a_persons_are_recordings_of_their_own()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            _transport.Then(HttpStatusCode.OK, """{"part_number":"a","price":1}""").Then(HttpStatusCode.OK, """{"part_number":"b","price":2}""")
                .Then(HttpStatusCode.OK, """{"part_number":"c","price":3}""");
            var vendor = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings });

            var a = await vendor.SearchAsync(new Search("a", "ada"), Ct);
            var b = await vendor.SearchAsync(new Search("b", "ada"), Ct);
            var c = await vendor.SearchAsync(new Search("a", "bob"), Ct);

            Assert.Equal(("a", "b", "c"), (a.Value.PartNumber, b.Value.PartNumber, c.Value.PartNumber));
            Assert.Equal(3, _transport.Sent.Count);
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task An_answer_its_secrets_replaced_couldnt_be_read_as_is_passed_through_and_not_kept()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            _transport.Then(HttpStatusCode.OK, """{"token_count":12}""");
            var vendor = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings });

            Assert.Equal(12, (await vendor.UsageAsync(Ct)).Value.TokenCount);
            Assert.Empty(Directory.GetFiles(recordings, "*.json", SearchOption.AllDirectories));
            Assert.Contains(_logs.Written, w => w.Contains("no longer Usage", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task An_answer_whose_record_refuses_its_secrets_marker_is_read_as_sent_and_not_kept()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            var token = Guid.NewGuid().ToString();
            _transport.Then(HttpStatusCode.OK, $$"""{"token":"{{token}}"}""");
            var vendor = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings });

            Assert.Equal(token, (await vendor.LeaseAsync(Ct)).Value.Token);
            Assert.Empty(Directory.GetFiles(recordings, "*.json", SearchOption.AllDirectories));
            Assert.Contains(_logs.Written, w => w.Contains("no longer Lease", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task An_empty_answer_to_a_record_is_the_actions_to_refuse_and_isnt_kept()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            _transport.Then(HttpStatusCode.OK, "");
            var vendor = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings });

            Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, (await vendor.LookupAsync("p", Ct)).Error!.Code);
            Assert.Empty(Directory.GetFiles(recordings, "*.json", SearchOption.AllDirectories));
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task A_header_the_action_sets_names_its_recording()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            _transport.Then(HttpStatusCode.OK, """{"part_number":"en","price":1}""").Then(HttpStatusCode.OK, """{"part_number":"fr","price":1}""");
            var vendor = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings });

            var english = await vendor.PriceHeadedAsync("Accept-Language", "en", Ct);
            var french = await vendor.PriceHeadedAsync("Accept-Language", "fr", Ct);
            var again = await vendor.PriceHeadedAsync("Accept-Language", "en", Ct);

            Assert.Equal(("en", "fr", "en"), (english.Value.PartNumber, french.Value.PartNumber, again.Value.PartNumber));
            Assert.Equal(2, _transport.Sent.Count);
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task A_body_names_its_recording_as_the_wire_wrote_it_but_for_a_secret_that_rotates()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            _transport.Then(HttpStatusCode.OK, """{"part_number":"utc","price":1}""").Then(HttpStatusCode.OK, """{"part_number":"plus_two","price":1}""");
            var vendor = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings });
            var at = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

            var utc = await vendor.SignedAsync(new Signed("p", at, "assertion-1"), Ct);
            var plusTwo = await vendor.SignedAsync(new Signed("p", at.ToOffset(TimeSpan.FromHours(2)), "assertion-1"), Ct);
            var rotated = await vendor.SignedAsync(new Signed("p", at, "assertion-2"), Ct);

            Assert.Equal(("utc", "plus_two", "utc"), (utc.Value.PartNumber, plusTwo.Value.PartNumber, rotated.Value.PartNumber));
            Assert.Equal(2, _transport.Sent.Count);
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task A_shipped_provider_inheriting_an_action_that_isnt_a_delivery_needs_its_stand_in_to_start()
    {
        var services = Services(more: s =>
        {
            s.AddSingleton<IHostEnvironment>(new HostIn("Development"));
            s.AddSingleton(new DevProviderVariables(_ => null));
            Shipped<LettersAndLookups>(s, "https://letters.test/");
            Shipped<LettersOnly>(s, "https://letters-only.test/");
            Shipped<LettersCounted>(s, "https://letters-counted.test/");
            Shipped<LettersBooked>(s, "https://letters-booked.test/");
        });

        var problem = Assert.Single(await ProviderDevAtStart.Instance.ProblemsAsync(services, Ct));
        Assert.StartsWith("letters_and_lookups is answered by a stand-in", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_body_with_a_getter_that_runs_once_is_recorded_from_what_was_sent()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            _transport.Then(HttpStatusCode.OK, "");
            var vendor = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings });

            Assert.True((await vendor.StampAsync(new Flaky(), Ct)).IsSuccess);
            Assert.Single(_transport.Sent);
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task A_recording_is_named_by_the_address_as_resolved_and_a_query_a_headers_credential_shares_a_name_with()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            _transport.Then(HttpStatusCode.OK, """{"part_number":"one","price":1}""").Then(HttpStatusCode.OK, """{"part_number":"two","price":1}""")
                .Then(HttpStatusCode.OK, """{"part_number":"elsewhere","price":1}""");
            var variables = new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings };
            var vendor = Developing(variables: variables);
            var credential = ProviderCredential.Header("conn-acme", "api_key", "header-mark");

            var one = await vendor.PriceQueriedAsync("one", credential, Ct);
            var two = await vendor.PriceQueriedAsync("two", credential, Ct);
            var elsewhere = await Developing(variables: variables, client: c => c.ConfigureHttpClient(h => h.BaseAddress = new Uri("https://vendor.test/v2/")))
                .PriceQueriedAsync("one", credential, Ct);

            Assert.Equal(("one", "two", "elsewhere"), (one.Value.PartNumber, two.Value.PartNumber, elsewhere.Value.PartNumber));
            Assert.Equal(3, _transport.Sent.Count);
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task A_recording_is_named_by_the_request_target_its_fragment_never_sent()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            _transport.Then(HttpStatusCode.OK, """{"part_number":"x","price":1}""");
            var vendor = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings });

            Assert.True((await vendor.FetchAsync("parts/x#a", Ct)).IsSuccess);
            Assert.True((await vendor.FetchAsync("parts/x#b", Ct)).IsSuccess);
            Assert.Single(_transport.Sent);
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task An_answer_holding_an_object_a_converter_reads_as_it_will_is_read_and_not_kept()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            _transport.Then(HttpStatusCode.OK, """{"profile":{"name":"ada","address":"1 Main St"}}""");
            var vendor = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings });

            Assert.Equal("ada", (await vendor.CustomerAsync(Ct)).Value.Profile.Name);
            Assert.Empty(Directory.GetFiles(recordings, "*.json", SearchOption.AllDirectories));
            Assert.Contains(_logs.Written, w => w.Contains("can't all be told", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public void A_tenant_endpoints_recording_is_named_by_where_it_resolves_never_by_what_is_shown_of_it()
    {
        // As an endpoint's send is snapshotted: shown as its origin and its placeholder, sent to where it resolves.
        static ProviderSnapshot To(string target)
        {
            var opened = new OpenedEndpoint(new Uri(target), "https://tenant.test", new SealedSlot("app", "public", "connections", "endpoint", Guid.Empty));
            return new(HttpMethod.Post, opened.Target, new Uri("https://vendor.test/v1/"), [], null, null, null, null, shown: opened.Shown, endpoint: opened);
        }

        Assert.NotEqual(ProviderDev.Address(To("https://tenant.test/hooks/a?x=1")), ProviderDev.Address(To("https://tenant.test/hooks/b?x=1")));
    }

    [Fact]
    public async Task A_recorded_answers_values_a_converter_writes_whole_are_kept_as_their_marker()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            _transport.Then(HttpStatusCode.OK, """{"to":"ada@example.com","cc":["bob@example.com"]}""");
            var vendor = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings });

            Assert.True((await vendor.MailingAsync(Ct)).IsSuccess);

            var kept = Assert.Single(Directory.GetFiles(recordings, "*.json", SearchOption.AllDirectories));
            using var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllText(kept));
            var body = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(saved.RootElement.GetProperty("body").GetString()!));
            Assert.DoesNotContain("@example.com", body, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task A_query_credential_is_left_out_of_its_recording_where_it_was_placed()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            _transport.Then(HttpStatusCode.OK, """{"part_number":"one","price":1}""");
            var vendor = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings });

            var first = await vendor.PriceQueriedAsync("one", ProviderCredential.Query("conn-acme", "key", "key-mark-1"), Ct);
            var rotated = await vendor.PriceQueriedAsync("one", ProviderCredential.Query("conn-acme", "key", "key-mark-2"), Ct);

            Assert.Equal(("one", "one"), (first.Value.PartNumber, rotated.Value.PartNumber));
            Assert.Single(_transport.Sent);
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task An_answer_whose_getter_refuses_what_it_holds_is_read_and_kept_from_what_the_vendor_sent()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            _transport.Then(HttpStatusCode.OK, """{"level":-1}""");
            var vendor = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings });

            Assert.True((await vendor.GaugeAsync(Ct)).IsSuccess);
            Assert.True((await vendor.GaugeAsync(Ct)).IsSuccess);
            Assert.Single(_transport.Sent);
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    /// <summary>The provider registered as one a shipping project declares: a test project's never needs a stand-in.</summary>
    private static void Shipped<TClient>(IServiceCollection services, string address)
        where TClient : class
    {
        services.AddLeveeProvider<TClient>(http => http.BaseAddress = new Uri(address));
        var registered = services.Single(d => d.ImplementationInstance is ProviderRegistration { Client: var client } && client == typeof(TClient));
        services.Remove(registered);
        services.AddSingleton(((ProviderRegistration)registered.ImplementationInstance!) with { Ships = true });
    }

    [Fact]
    public async Task A_recorded_answer_past_the_cap_that_names_no_length_fails_as_it_would_unrecorded()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            // Whitespace before the record, past the cap: what a read stopped at leaves a remainder that's a record on its own.
            var body = System.Text.Encoding.UTF8.GetBytes(new string(' ', 100 * 1024) + """{"part_number":"p","price":2}""");
            _transport.Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Unsized(body)) }));
            var vendor = Developing(options: o => o.MaxAnswerBytes = 64 * 1024,
                variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings });

            var quote = await vendor.LookupAsync("p", Ct);

            Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, quote.Error!.Code);
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task A_recording_that_fails_before_the_send_leaves_no_credential_on_the_request()
    {
        // Recordings where a directory can't be made: the fixture's reservation fails.
        var recordings = Path.GetTempFileName();
        try
        {
            var seen = new Seen();
            var vendor = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings },
                options: o => o.Retries = 0, client: c => c.AddHttpMessageHandler(() => seen));

            // Failed, as a result or thrown: what matters is what the handler above saw as it failed.
            await Record.ExceptionAsync(() => vendor.PathedAsync("{credential}/info.json", ProviderCredential.Path("conn-zip", "path-mark"), Ct));

            Assert.Equal("https://vendor.test/v1/%7Bcredential%7D/info.json", seen.Failed?.AbsoluteUri);
        }
        finally
        {
            File.Delete(recordings);
        }
    }

    [Fact]
    public async Task A_test_projects_provider_that_declares_nothing_is_sent_to_its_vendor()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Developing().LookupAsync("p", Ct);

        Assert.Equal(2m, quote.Value.Price);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public void A_way_none_of_the_six_name_stops_the_registration()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<Undeclarable>(http => http.BaseAddress = new Uri("https://undeclarable.test/")));

        Assert.Contains("declares (DevUses)42, which isn't one of the six ways", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_shipped_provider_declaring_a_stand_in_whose_every_action_is_a_delivery_starts_as_it_builds()
    {
        var services = Services(more: s =>
        {
            s.AddSingleton<IHostEnvironment>(new HostIn("Development"));
            s.AddSingleton(new DevProviderVariables(_ => null));
            Shipped<Letters>(s, "https://letters.test/");
        });

        Assert.Empty(await ProviderDevAtStart.Instance.ProblemsAsync(services, Ct));
    }

    /// <summary>What a handler above the edge sees of a request whose send failed.</summary>
    private sealed class Seen : DelegatingHandler
    {
        public Uri? Failed { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try
            {
                return await base.SendAsync(request, cancellationToken);
            }
            catch
            {
                Failed = request.RequestUri;
                throw;
            }
        }
    }

    /// <summary>A body that can't say its length.</summary>
    private sealed class Unsized(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    [Fact]
    public async Task A_run_choosing_its_providers_outside_development_refuses_the_start()
    {
        var services = Services(more: s =>
        {
            s.AddSingleton<IHostEnvironment>(new HostIn("Production"));
            s.AddSingleton(new DevProviderVariables(name => name == DevProviders.Variable ? "vendor=off" : null));
        });

        var problems = await ProviderDevAtStart.Instance.ProblemsAsync(services, Ct);

        Assert.Contains(problems, p => p.Contains("outside Development", StringComparison.Ordinal) && p.Contains(DevProviders.Variable, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_scenario_its_provider_doesnt_declare_refuses_the_start_naming_those_it_does()
    {
        var services = Services(more: s =>
        {
            s.AddSingleton<IHostEnvironment>(new HostIn("Development"));
            s.AddSingleton(new DevProviderVariables(name => name == DevProviders.Variable ? "vendor:scenario=slwo" : null));
            StandIn(s, (_, _) => null);
            StandIn(s, (_, _) => null, scenario: "slow");
        });

        var problems = await ProviderDevAtStart.Instance.ProblemsAsync(services, Ct);

        Assert.Contains(problems, p => p.Contains("'slwo'", StringComparison.Ordinal) && p.Contains("'slow'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("vendor=real;acme=off;geo=record;vendor:scenario=slow")]
    [InlineData("")]
    public void A_runs_choices_read_back_as_written(string written)
    {
        var (read, problem) = DevProviders.Parse(written);

        Assert.Null(problem);
        Assert.Equal(written.Split(';', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal),
            read!.Written().Split(';', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("vendor=drop", "isn't one of")]
    [InlineData("vendor=off;vendor=real", "a second way")]
    [InlineData("vendor", "isn't <provider>=<way>")]
    public void A_runs_choices_Levee_didnt_write_are_refused(string written, string why)
    {
        var (read, problem) = DevProviders.Parse(written);

        Assert.Null(read);
        Assert.Contains(why, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_drop_log_shows_what_would_have_been_sent_with_its_secrets_left_out()
    {
        var redacted = System.Text.Encoding.UTF8.GetString(ProviderDev.Redacted("""{"to":"ada@example.com","api_key":"k-1","nested":{"session":"s"}}"""u8.ToArray())!);

        Assert.Contains("ada@example.com", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("k-1", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("\"s\"", redacted, StringComparison.Ordinal);
    }
}

/// <summary>A provider declaring a way none of the six name.</summary>
[Provider("undeclarable", Dev = (DevUses)42)]
internal sealed class Undeclarable(ProviderClient<Undeclarable> undeclarable)
{
    [ProviderAction("ping", Acts.Reads)]
    public Task<Result<Unit>> PingAsync(CancellationToken ct) => undeclarable.SendAsync<Unit>(ProviderRequest.Get("ping"), ct);
}

/// <summary>A provider whose every action is a delivery, declaring a stand-in: its deliveries' capture is what answers it.</summary>
[Provider("letters", Dev = DevUses.StandIn)]
internal sealed class Letters(ProviderClient<Letters> letters)
{
    [ProviderAction("letters.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> SendAsync(MailMessage message, string key, CancellationToken ct) =>
        letters.SendAsync<Unit>(ProviderRequest.Post("letters", message).WithIdempotencyKey(key), ct);
}

/// <summary>A lookup several of a vendor's clients send, which each inherits as its own action.</summary>
internal abstract class Lookups<TClient>(ProviderClient<TClient> client)
    where TClient : class
{
    protected ProviderClient<TClient> Client { get; } = client;

    [ProviderAction("addresses.lookup", Acts.Reads)]
    public Task<Result<Quote>> LookupAsync(string part, CancellationToken ct) => Client.SendAsync<Quote>(ProviderRequest.Get($"addresses/{part}"), ct);
}

/// <summary>A provider declaring a delivery and inheriting a lookup, which a stand-in answers.</summary>
[Provider("letters_and_lookups", Dev = DevUses.StandIn)]
internal sealed class LettersAndLookups(ProviderClient<LettersAndLookups> letters) : Lookups<LettersAndLookups>(letters)
{
    [ProviderAction("letters.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> SendAsync(MailMessage message, string key, CancellationToken ct) =>
        Client.SendAsync<Unit>(ProviderRequest.Post("letters", message).WithIdempotencyKey(key), ct);
}

/// <summary>A delivery several of a vendor's clients send.</summary>
internal abstract class Mailing<TClient>(ProviderClient<TClient> client)
    where TClient : class
{
    [ProviderAction("letters.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> SendAsync(MailMessage message, string key, CancellationToken ct) =>
        client.SendAsync<Unit>(ProviderRequest.Post("letters", message).WithIdempotencyKey(key), ct);
}

/// <summary>A provider whose every action, inherited, is a delivery: its capture answers it.</summary>
[Provider("letters_only", Dev = DevUses.StandIn)]
internal sealed class LettersOnly(ProviderClient<LettersOnly> letters) : Mailing<LettersOnly>(letters);

/// <summary>A static a base declares as an action: a provider deriving from it doesn't inherit it as one, so a send from it finds none.</summary>
internal abstract class Counting
{
    [ProviderAction("letters.count", Acts.Reads)]
    public static Task<Result<Unit>> CountAsync(CancellationToken ct) => Task.FromResult(Result<Unit>.Success(Unit.Value));
}

internal interface IAddressBook
{
    Task<Result<Quote>> FindAsync(string part, CancellationToken ct);
}

/// <summary>
/// A provider whose own actions all deliver, beside an explicit implementation marked as an action: a send from it names
/// FindAsync, which no action of its is, so it's none, and its capture answers the provider, as the build holds it.
/// </summary>
[Provider("letters_booked", Dev = DevUses.StandIn)]
internal sealed class LettersBooked(ProviderClient<LettersBooked> letters) : IAddressBook
{
    [ProviderAction("letters.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> SendAsync(MailMessage message, string key, CancellationToken ct) =>
        letters.SendAsync<Unit>(ProviderRequest.Post("letters", message).WithIdempotencyKey(key), ct);

    [ProviderAction("addresses.find", Acts.Reads)]
    Task<Result<Quote>> IAddressBook.FindAsync(string part, CancellationToken ct) => letters.SendAsync<Quote>(ProviderRequest.Get($"addresses/{part}"), ct);
}

/// <summary>A provider whose own actions all deliver, beside a base's static: its capture answers it, as the build holds it.</summary>
[Provider("letters_counted", Dev = DevUses.StandIn)]
internal sealed class LettersCounted(ProviderClient<LettersCounted> letters) : Counting
{
    [ProviderAction("letters.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> SendAsync(MailMessage message, string key, CancellationToken ct) =>
        letters.SendAsync<Unit>(ProviderRequest.Post("letters", message).WithIdempotencyKey(key), ct);
}

/// <summary>A pixel's beacon, dropped in Development: a Unit action whose read takes only a 204, which a drop answers as sent all the same.</summary>
[Provider("beacon", Dev = DevUses.Drop)]
internal sealed class Beacon(ProviderClient<Beacon> beacon)
{
    [ProviderAction("visits.track", Acts.Idempotently)]
    public Task<Result<Unit>> TrackAsync(BeaconVisit visit, CancellationToken ct) =>
        beacon.SendAsync(ProviderRequest.Put($"visits/{visit.Page}", visit),
            (ProviderReply reply) => reply.Status == HttpStatusCode.NoContent ? Result<Unit>.Success(Unit.Value) : reply.Unexpected(), ct);

    [ProviderAction("rosters.track", Acts.Idempotently)]
    public Task<Result<Unit>> RosterAsync(BeaconRoster roster, CancellationToken ct) =>
        beacon.SendAsync(ProviderRequest.Put("rosters", roster),
            (ProviderReply reply) => reply.Status == HttpStatusCode.NoContent ? Result<Unit>.Success(Unit.Value) : reply.Unexpected(), ct);

    [ProviderAction("badges.track", Acts.Idempotently)]
    public Task<Result<Unit>> BadgeAsync(BeaconBadge badge, CancellationToken ct) =>
        beacon.SendAsync(ProviderRequest.Put("badges", badge),
            (ProviderReply reply) => reply.Status == HttpStatusCode.NoContent ? Result<Unit>.Success(Unit.Value) : reply.Unexpected(), ct);

    [ProviderAction("stops.track", Acts.Idempotently)]
    public Task<Result<Unit>> StopAsync(BeaconStop stop, CancellationToken ct) =>
        beacon.SendAsync(ProviderRequest.Put("stops", stop),
            (ProviderReply reply) => reply.Status == HttpStatusCode.NoContent ? Result<Unit>.Success(Unit.Value) : reply.Unexpected(), ct);
}

/// <summary>Another platform's subscription, dropped in Development.</summary>
[Provider("sister_beacon", Platform = true, Dev = DevUses.Drop)]
internal sealed class SisterBeacon(ProviderClient<SisterBeacon> platform)
{
    [ProviderAction("notes.watch", Acts.Reads)]
    public Task<Result<ProviderStream<int>>> WatchAsync(string id, CancellationToken ct) =>
        platform.StreamAsync(ProviderRequest.Watch("notes.watch", new FindSisterNote(id)), static reply => reply.Items<int>(), ct);
}

internal sealed record BeaconVisit(string Page, [property: Secret] string Visitor);

/// <summary>A sealed body holding a pass its converter writes whole, from a getter a derived pass's override marks personal.</summary>
internal sealed record BeaconBadge(Pass Pass);

/// <summary>A sealed body holding a list its property's converter writes as one value, a derived list's override marked personal.</summary>
internal sealed record BeaconRoster([property: System.Text.Json.Serialization.JsonConverter(typeof(RosterLead))] Roster Roster);

internal class Roster : List<string>
{
    public virtual string Lead => "";
}

internal sealed class NamedRoster(string lead) : Roster
{
    [Personal]
    public override string Lead => lead;
}

internal sealed class RosterLead : System.Text.Json.Serialization.JsonConverter<Roster>
{
    public override Roster Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
        new NamedRoster(reader.GetString()!);

    public override void Write(System.Text.Json.Utf8JsonWriter writer, Roster value, System.Text.Json.JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Lead);
}

[System.Text.Json.Serialization.JsonConverter(typeof(PassWriter))]
internal class Pass
{
    public virtual string Holder => "";
}

internal sealed class NamedPass(string holder) : Pass
{
    [Personal]
    public override string Holder => holder;
}

internal sealed class PassWriter : System.Text.Json.Serialization.JsonConverter<Pass>
{
    public override Pass Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
        new NamedPass(reader.GetString()!);

    public override void Write(System.Text.Json.Utf8JsonWriter writer, Pass value, System.Text.Json.JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Holder);
}

/// <summary>A stop whose page a derived stop's override marks secret: the base's contract says nothing of it.</summary>
internal record BeaconStop
{
    public BeaconStop(string page)
    {
        Page = page;
    }

    public virtual string Page { get; }
}

internal sealed record SecretStop : BeaconStop
{
    public SecretStop(string page)
        : base(page)
    {
    }

    [Secret]
    public override string Page => base.Page;
}

public sealed class DroppedProviderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_dropped_body_its_declared_contract_cant_mark_is_logged_as_not_shown()
    {
        var logs = new Logs();
        var services = new ServiceCollection().AddLogging(l => l.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        services.AddSingleton<IHostEnvironment>(new Development());
        services.AddLeveeProvider<Beacon>(http => http.BaseAddress = new Uri("https://beacon.test/")).ConfigurePrimaryHttpMessageHandler(() => new Transport());
        using var built = services.BuildServiceProvider();

        Result<Unit> tracked;
        using (AmbientOperation.Enter(new OperationContext(new Member("ada", "acme"), Levee.Generated.LeveeComposition.Catalog.Find("probe.charge")!,
            new WorkScope("acme", ReadOnly: false), DateTimeOffset.UnixEpoch)))
        {
            tracked = await built.GetRequiredService<Beacon>().StopAsync(new SecretStop("page-mark"), Ct);
        }

        Assert.True(tracked.IsSuccess);
        var dropped = Assert.Single(logs.Written, w => w.Contains("dropped in Development", StringComparison.Ordinal));
        Assert.Contains("a body, not shown", dropped, StringComparison.Ordinal);
        Assert.DoesNotContain("page-mark", dropped, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_dropped_body_with_a_member_its_own_converter_writes_is_logged_as_not_shown()
    {
        var logs = new Logs();
        var services = new ServiceCollection().AddLogging(l => l.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        services.AddSingleton<IHostEnvironment>(new Development());
        services.AddLeveeProvider<Beacon>(http => http.BaseAddress = new Uri("https://beacon.test/")).ConfigurePrimaryHttpMessageHandler(() => new Transport());
        using var built = services.BuildServiceProvider();

        Result<Unit> tracked;
        using (AmbientOperation.Enter(new OperationContext(new Member("ada", "acme"), Levee.Generated.LeveeComposition.Catalog.Find("probe.charge")!,
            new WorkScope("acme", ReadOnly: false), DateTimeOffset.UnixEpoch)))
        {
            tracked = await built.GetRequiredService<Beacon>().RosterAsync(new BeaconRoster(new NamedRoster("lead-mark")), Ct);
        }

        Assert.True(tracked.IsSuccess);
        var dropped = Assert.Single(logs.Written, w => w.Contains("dropped in Development", StringComparison.Ordinal));
        Assert.Contains("a body, not shown", dropped, StringComparison.Ordinal);
        Assert.DoesNotContain("lead-mark", dropped, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_dropped_body_holding_a_value_its_converter_writes_from_a_type_that_isnt_sealed_is_logged_as_not_shown()
    {
        var logs = new Logs();
        var services = new ServiceCollection().AddLogging(l => l.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        services.AddSingleton<IHostEnvironment>(new Development());
        services.AddLeveeProvider<Beacon>(http => http.BaseAddress = new Uri("https://beacon.test/")).ConfigurePrimaryHttpMessageHandler(() => new Transport());
        using var built = services.BuildServiceProvider();

        Result<Unit> tracked;
        using (AmbientOperation.Enter(new OperationContext(new Member("ada", "acme"), Levee.Generated.LeveeComposition.Catalog.Find("probe.charge")!,
            new WorkScope("acme", ReadOnly: false), DateTimeOffset.UnixEpoch)))
        {
            tracked = await built.GetRequiredService<Beacon>().BadgeAsync(new BeaconBadge(new NamedPass("holder-mark")), Ct);
        }

        Assert.True(tracked.IsSuccess);
        var dropped = Assert.Single(logs.Written, w => w.Contains("dropped in Development", StringComparison.Ordinal));
        Assert.Contains("a body, not shown", dropped, StringComparison.Ordinal);
        Assert.DoesNotContain("holder-mark", dropped, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_dropped_unit_action_succeeds_whatever_its_read_takes_sends_nothing_and_logs_what_it_would_have_sent_without_its_secrets()
    {
        var logs = new Logs();
        var transport = new Transport();
        var services = new ServiceCollection().AddLogging(l => l.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        services.AddSingleton<IHostEnvironment>(new Development());
        services.AddLeveeProvider<Beacon>(http => http.BaseAddress = new Uri("https://beacon.test/")).ConfigurePrimaryHttpMessageHandler(() => transport);
        using var built = services.BuildServiceProvider();

        Result<Unit> tracked;
        using (AmbientOperation.Enter(new OperationContext(new Member("ada", "acme"), Levee.Generated.LeveeComposition.Catalog.Find("probe.charge")!,
            new WorkScope("acme", ReadOnly: false), DateTimeOffset.UnixEpoch)))
        {
            tracked = await built.GetRequiredService<Beacon>().TrackAsync(new BeaconVisit("home", "visitor-42"), Ct);
        }

        Assert.True(tracked.IsSuccess);
        Assert.Empty(transport.Sent);
        var dropped = Assert.Single(logs.Written, w => w.Contains("dropped in Development", StringComparison.Ordinal));
        Assert.Contains("home", dropped, StringComparison.Ordinal);
        Assert.DoesNotContain("visitor-42", dropped, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_dropped_platforms_subscription_is_logged_without_its_input()
    {
        var logs = new Logs();
        var services = new ServiceCollection().AddLogging(l => l.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        services.AddSingleton<IHostEnvironment>(new Development());
        services.AddLeveeProvider<SisterBeacon>(http => http.BaseAddress = new Uri("https://sister.test/ops/")).ConfigurePrimaryHttpMessageHandler(() => new Transport());
        using var built = services.BuildServiceProvider();

        var watched = await built.GetRequiredService<SisterBeacon>().WatchAsync("ada@personal.example", Ct);
        if (watched.IsSuccess)
        {
            await watched.Value.DisposeAsync();
        }

        var dropped = Assert.Single(logs.Written, w => w.Contains("dropped in Development", StringComparison.Ordinal));
        Assert.Contains("notes.watch/events with", dropped, StringComparison.Ordinal);
        Assert.DoesNotContain(logs.Written, w => w.Contains("personal.example", StringComparison.Ordinal));
    }

    internal sealed class Development : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Levee.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

/// <summary>A recorded provider's sends as a call's trace shows them: through to the vendor once, answered by the recording after.</summary>
[Collection(nameof(DevCaptureAlone))]
public sealed class RecordedProviderTraceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_recordings_replay_is_traced_as_replayed_and_the_send_it_saved_as_passed_through()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            var transport = new Transport();
            transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
            await using var built = Build(transport, recordings, record: true, standIn: false);

            var trace = await TracedAsync(built.GetRequiredService<Vendor>(), times: 2);

            // Captured still on the wire, which an earlier collector reads; replayed said beside it.
            Assert.Equal([(DevDisposition.PassedThrough, (bool?)null), (DevDisposition.Captured, true)],
                trace.Steps.Where(s => s.Name == DevStepName.Provider).Select(s => (s.Call!.Disposition, s.Call.Replayed)));
            Assert.Single(transport.Sent);
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task A_stand_ins_recorded_answer_is_traced_as_replayed()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            var transport = new Transport();
            transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
            await using (var recording = Build(transport, recordings, record: true, standIn: false))
            {
                await recording.GetRequiredService<Vendor>().LookupAsync("p", Ct);
            }
            await using var built = Build(transport, recordings, record: false, standIn: true);

            var trace = await TracedAsync(built.GetRequiredService<Vendor>(), times: 1);

            Assert.Equal((DevDisposition.Captured, true), trace.Steps.Where(s => s.Name == DevStepName.Provider).Select(s => (s.Call!.Disposition, s.Call.Replayed)).Single());
            Assert.Single(transport.Sent);
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task A_retry_answered_otherwise_after_a_replayed_attempt_is_traced_as_its_own_answer()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            var transport = new Transport();
            transport.Then(HttpStatusCode.ServiceUnavailable, "");
            await using (var recording = Build(transport, recordings, record: true, standIn: false, retries: 0))
            {
                await recording.GetRequiredService<Vendor>().LookupAsync("p", Ct);
            }
            // The first attempt the recorded 503, the retry the stand-in's own answer.
            await using var built = Build(transport, recordings, record: false, standIn: true, retries: 1,
                answer: request => request.Attempt == 1 ? VendorAnswers.Recorded() : (StandInAnswer<Quote>)new Quote("p", 3m));

            var trace = await TracedAsync(built.GetRequiredService<Vendor>(), times: 1);

            Assert.Equal((DevDisposition.Captured, (bool?)null), trace.Steps.Where(s => s.Name == DevStepName.Provider).Select(s => (s.Call!.Disposition, s.Call.Replayed)).Single());
            Assert.Single(transport.Sent);
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task A_retry_a_handler_of_the_apps_answers_before_the_wire_after_a_replayed_attempt_isnt_said_replayed()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            var transport = new Transport();
            transport.Then(HttpStatusCode.ServiceUnavailable, "");
            await using (var recording = Build(transport, recordings, record: true, standIn: false, retries: 0))
            {
                await recording.GetRequiredService<Vendor>().LookupAsync("p", Ct);
            }
            // The first attempt the recorded 503; the retry answered by the app's own handler, from its cache, say.
            await using var built = Build(transport, recordings, record: true, standIn: false, retries: 1, handler: () => new SecondFromCache());

            var trace = await TracedAsync(built.GetRequiredService<Vendor>(), times: 1);

            Assert.Null(trace.Steps.Single(s => s.Name == DevStepName.Provider).Call!.Replayed);
            Assert.Single(transport.Sent);
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    private sealed class SecondFromCache : DelegatingHandler
    {
        private int _sent;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Interlocked.Increment(ref _sent) == 1
                ? base.SendAsync(request, cancellationToken)
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"part_number":"p","price":3}""", System.Text.Encoding.UTF8, "application/json"),
                });
    }

    private static ServiceProvider Build(Transport transport, string recordings, bool record, bool standIn, int? retries = null,
        Func<StandInRequest, StandInAnswer?>? answer = null, Func<DelegatingHandler>? handler = null)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IHostEnvironment>(new DroppedProviderTests.Development());
        services.AddSingleton(new DevProviderVariables(name => name switch
        {
            DevProviders.Variable when record => "vendor=record",
            DevProviders.RecordingsVariable => recordings,
            _ => null,
        }));
        services.AddSingleton<IBilledSendLedger>(new Ledger(transport));
        services.AddSingleton<IVendorKeyring>(FixedVendorKeyring.Testing);
        if (standIn)
        {
            StandInRegistry.Add<Vendor>(services, typeof(RecordedStandIn), null, (_, _, request) => answer?.Invoke(request) ?? VendorAnswers.Recorded());
        }
        var client = services.AddLeveeProvider<Vendor>(http => http.BaseAddress = new Uri("https://vendor.test/v1/"), o =>
            {
                if (retries is { } most)
                {
                    (o.Retries, o.RetryDelay) = (most, TimeSpan.Zero);
                }
            })
            .ConfigurePrimaryHttpMessageHandler(() => transport);
        if (handler is not null)
        {
            client.AddHttpMessageHandler(handler);
        }
        return services.BuildServiceProvider();
    }

    private static async Task<DevTrace> TracedAsync(Vendor vendor, int times)
    {
        using var sink = new RecordingSink();
        var capture = DevCapture.Run(sink, DevCallKind.Operation, "probe.recorded", "app", null, null, DateTimeOffset.UnixEpoch)!;
        using (DevCapture.Enter(capture))
        {
            for (var i = 0; i < times; i++)
            {
                await vendor.LookupAsync("p", Ct);
            }
        }
        capture.EndRun(DevRunEnding.Completed);
        return Assert.Single(sink.Traces);
    }

    private sealed class RecordedStandIn;
}
