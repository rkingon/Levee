using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Levee.Identity;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Levee.IntegrationTests;

/// <summary>
/// Third-party clients as an app develops and runs them: a local client's port, a partition's name on the consent page, a
/// document served from the developer's machine, and an app that marks no delegate.
/// </summary>
public sealed partial class IdentityHostTests
{
    [Fact]
    public async Task A_loopback_redirect_matches_on_any_port_and_on_nothing_else()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, registration: true);
        using var http = Connector(app);
        var ann = await UserAsync(app, "ann@example.test", "Correct-horse-20");
        await MemberAsync(db, "acme", ann, "owner");

        // IPv4 on this run's port, through PKCE; redeemed from another port, the code is refused: it's bound to where it was sent.
        const string v4 = "http://127.0.0.1:53123/callback";
        var first = Start(Local, redirect: v4);
        var code = Returned(await AnswerAsync(http, await SignedInAsync(http, first.Authorize, "ann@example.test", "Correct-horse-20")), v4)["code"]!;
        var moved = await ExchangeAsync(http, first, code, Local, redirect: "http://127.0.0.1:53124/callback");
        Assert.Equal("invalid_grant", moved.GetProperty("error").GetString());
        // IPv6, and localhost, each on another port.
        foreach (var redirect in new[] { "http://[::1]:61000/callback", "http://localhost:5999/callback" })
        {
            var flow = Start(Local, redirect: redirect);
            var issued = Returned(await AnswerAsync(http, await http.GetAsync(flow.Authorize, Ct)), redirect)["code"]!;
            Assert.True((await ExchangeAsync(http, flow, issued, Local, redirect: redirect)).TryGetProperty("access_token", out _));
        }
        // A client that registered itself, its loopback redirect with a port of the run that registered it.
        using var registered = await http.PostAsync("connect/register",
            JsonContent.Create(new { client_name = "Registered CLI", redirect_uris = new[] { "http://127.0.0.1:40001/cb" } }), Ct);
        var registeredId = (await registered.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("client_id").GetString()!;
        var later = Start(registeredId, redirect: "http://127.0.0.1:40002/cb");
        Assert.NotNull(Returned(await AnswerAsync(http, await http.GetAsync(later.Authorize, Ct)), "http://127.0.0.1:40002/cb")["code"]);

        // Only the port: another path, an unresolved dot segment, another query, another host's spelling, another loopback
        // address, a user, https; and an https redirect's port is its own.
        foreach (var (client, redirect) in new[]
        {
            (Local, "http://127.0.0.1:5000/other"), (Local, "http://127.0.0.1:5000/a/../callback"), (Local, "http://127.0.0.1:5000/callback?x=1"),
            (Local, "http://LOCALHOST:5000/callback"), (Local, "http://127.0.0.2:5000/callback"), (Local, "http://user@127.0.0.1:5000/callback"),
            (Local, "https://127.0.0.1:5000/callback"), (ClientId, "https://client.example:444/callback"),
        })
        {
            using var refused = await http.GetAsync(Start(client, redirect: redirect).Authorize, Ct);
            Assert.True(refused.StatusCode == HttpStatusCode.BadRequest, $"{redirect}: {(int)refused.StatusCode}");
            Assert.Null(refused.Headers.Location);
        }
        // The Tool's own clients are held exactly, loopback or not.
        await using var owner = Npgsql.NpgsqlDataSource.Create(db.Owner);
        await LeveeIdentitySetup.WebClientAsync(owner, "local-web", "local-web-secret", new Uri("http://127.0.0.1:7000/signin-oidc"),
            new Uri("http://127.0.0.1:7000/signout-callback-oidc"), Ct);
        using var tool = await http.GetAsync(Start("local-web", redirect: "http://127.0.0.1:7001/signin-oidc").Authorize, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, tool.StatusCode);
    }

    [Fact]
    public async Task A_member_consenting_again_replaces_the_consent_before_it_and_its_tokens()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var eli = await UserAsync(app, "eli@example.test", "Correct-horse-24");
        await MemberAsync(db, "acme", eli, "owner");
        var before = await ConnectAsync(http, "eli@example.test", "Correct-horse-24");

        // The connector reconnects: the member answers again, in the same partition, for the same resource.
        var again = Start();
        var code = Returned(await AnswerAsync(http, await http.GetAsync(again.Authorize, Ct)))["code"]!;
        var after = await ExchangeAsync(http, again, code);

        Assert.True(after.TryGetProperty("access_token", out _), after.ToString());
        Assert.Equal("invalid_grant", (await RenewAsync(http, before)).GetProperty("error").GetString());
        Assert.True((await RenewAsync(http, after)).TryGetProperty("access_token", out _));
    }

    [Fact]
    public async Task A_delegate_is_listed_what_it_was_consented_and_is_held_to_its_partitions_own_key()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var bea = await UserAsync(app, "bea@example.test", "Correct-horse-21");
        await MemberAsync(db, "acme", bea, "owner");
        var token = (await ConnectAsync(http, "bea@example.test", "Correct-horse-21")).GetProperty("access_token").GetString();

        var listed = await McpAsync(http, "tools/list", new { }, token);
        var tools = listed.Body.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToList();
        Assert.Contains("identity_tenant_read", tools);
        Assert.DoesNotContain("identity_keys_list", tools);
        // The partition's own key alone: none of its sub-scopes, though the member is the partition's.
        var own = await McpAsync(http, "tools/call", Call("identity_tenant_read", new { scope = "acme" }), token);
        Assert.False(own.Body.GetProperty("result").TryGetProperty("isError", out var failed) && failed.GetBoolean(), own.Body.ToString());
        var live = await McpAsync(http, "tools/call", Call("identity_tenant_read", new { scope = "acme:live" }), token);
        Assert.True(live.Body.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Contains("scope.violation", live.Body.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_consent_page_and_connected_apps_name_a_members_partitions_and_never_one_theyve_left()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: t => t.PartitionNames(partition => new NamePartition(partition)));
        using var http = Connector(app);
        var cal = await UserAsync(app, "cal@example.test", "Correct-horse-22");
        foreach (var partition in new[] { "acme", "blank", "broken" })
        {
            await MemberAsync(db, partition, cal, "owner");
        }

        var flow = Start();
        var asked = await SignedInAsync(http, flow.Authorize, "cal@example.test", "Correct-horse-22");
        var page = WebUtility.HtmlDecode(await http.GetStringAsync(asked.Headers.Location!.ToString().TrimStart('/'), Ct));
        // Its name where the app gives one; the key where it answers none, or fails; the key is still what's posted.
        Assert.Matches("value=\"acme\"[^>]*/> Acme Corporation</label>", page);
        Assert.Matches("value=\"blank\"[^>]*/> blank</label>", page);
        Assert.Matches("value=\"broken\"[^>]*/> broken</label>", page);
        Returned(await AnswerAsync(http, asked, partition: "acme"));
        Assert.Contains("in Acme Corporation:", WebUtility.HtmlDecode(await http.GetStringAsync("Identity/Account/Consents", Ct)), StringComparison.Ordinal);

        // Removed from it, the member is never told its name again.
        await RemoveAsync(db, "acme", cal);
        NamePartitionHandler.Asked.Clear();
        Assert.Contains(" in acme:", WebUtility.HtmlDecode(await http.GetStringAsync("Identity/Account/Consents", Ct)), StringComparison.Ordinal);
        Assert.DoesNotContain("acme", NamePartitionHandler.Asked);

        // Sent directly, the read answers as the page shows it.
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var system = new SystemPrincipal("levee.identity");
        Assert.Equal("Acme Corporation", (await dispatcher.SendAsync(new NamePartition("acme"), system, Ct)).Value);
        Outcomes.Failed(await dispatcher.SendAsync(new NamePartition("broken"), system, Ct), ErrorKind.Conflict, "partition.unreadable");
        Assert.Equal("acme", (await dispatcher.SendAsync(new NameByWrite("acme"), system, Ct)).Value);
    }

    [Fact]
    public async Task With_no_partition_names_the_consent_page_and_connected_apps_show_each_partitions_key()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var eve = await UserAsync(app, "eve@example.test", "Correct-horse-24");
        await MemberAsync(db, "acme", eve, "owner");

        var asked = await SignedInAsync(http, Start().Authorize, "eve@example.test", "Correct-horse-24");
        var page = WebUtility.HtmlDecode(await http.GetStringAsync(asked.Headers.Location!.ToString().TrimStart('/'), Ct));
        Assert.Matches("value=\"acme\"[^>]*/> acme</label>", page);
        Returned(await AnswerAsync(http, asked, partition: "acme"));
        Assert.Contains(" in acme:", WebUtility.HtmlDecode(await http.GetStringAsync("Identity/Account/Consents", Ct)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_name_made_for_another_partition_is_never_sent_and_the_key_stands_in()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, clients: t => t.PartitionNames(_ => new NamePartition("globex")));
        using var http = Connector(app);
        var dot = await UserAsync(app, "dot@example.test", "Correct-horse-23");
        await MemberAsync(db, "acme", dot, "owner");
        NamePartitionHandler.Asked.Clear();

        var asked = await SignedInAsync(http, Start().Authorize, "dot@example.test", "Correct-horse-23");
        var page = WebUtility.HtmlDecode(await http.GetStringAsync(asked.Headers.Location!.ToString().TrimStart('/'), Ct));

        Assert.Matches("value=\"acme\"[^>]*/> acme</label>", page);
        Assert.Empty(NamePartitionHandler.Asked);
    }

    [Fact]
    public async Task A_host_that_takes_third_party_clients_starts_only_with_a_naming_read_as_declared()
    {
        var db = await DatabaseAsync();

        // A naming read that isn't one: a write, or not the catalog's.
        var write = await Assert.ThrowsAsync<InvalidOperationException>(() => ThirdPartyHostAsync(db, clients: t => t.PartitionNames(p => new NameByWrite(p))));
        Assert.StartsWith("NameByWrite, named by o.ThirdPartyClients(t => t.PartitionNames(...)), isn't declared as sign-in sends it. Fix: declare it an internal read",
            write.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_that_makes_its_delegates_in_a_mapping_of_its_own_starts_and_its_client_acts()
    {
        var db = await DatabaseAsync();
        // The Host's own assembly marks no delegate's record (LEVEE180 judges that at build), and its mapping makes the delegate itself.
        var made = 0;
        await using var app = await ThirdPartyHostAsync(db, application: typeof(LeveePostgres).Assembly.GetName().Name,
            mapping: user =>
            {
                if (user.FindFirst(LeveeClaims.Caller)?.Value != "delegate")
                {
                    return Levee.Generated.LeveeSignIn.Principal(user);
                }
                Interlocked.Increment(ref made);
                return new MappedConnector(user.FindFirst(LeveeClaims.Subject)!.Value, user.FindFirst(LeveeClaims.Scope)!.Value, user.FindFirst(LeveeClaims.Client)!.Value,
                    user.FindAll(LeveeClaims.Access).Select(c => c.Value).ToHashSet(StringComparer.Ordinal));
            });
        using var http = Connector(app);
        var eve = await UserAsync(app, "eve@example.test", "Correct-horse-31");
        await MemberAsync(db, "acme", eve, "owner");

        var tokens = await ConnectAsync(http, "eve@example.test", "Correct-horse-31");
        var called = await McpAsync(http, "tools/call", Call("identity_touch", new { scope = "acme" }), tokens.GetProperty("access_token").GetString());

        Assert.Equal(HttpStatusCode.OK, called.Status);
        Assert.False(called.Body.GetProperty("result").TryGetProperty("isError", out var error) && error.GetBoolean(), called.Body.ToString());
        Assert.True(Volatile.Read(ref made) > 0);
    }

    [Fact]
    public async Task A_metadata_document_on_this_machine_is_fetched_in_Development_alone_with_the_provider_on_loopback()
    {
        var db = await DatabaseAsync();
        const string onThisMachine = "https://localhost/connector.json";

        // By default it's refused, and the refusal says how to take it in Development.
        await using (var production = await ThirdPartyHostAsync(db))
        {
            using var http = Connector(production);
            using var refused = await http.GetAsync(Start(onThisMachine).Authorize, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            Assert.Contains("its host resolved to an address that's loopback. Fix: in Development, with the issuer on this machine, take documents from it: "
                + "o.ThirdPartyClients(localhost: true)", WebUtility.UrlDecode(await refused.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
        }
        // Taken in Development, the provider's issuer on loopback: on to the member's sign-in.
        await using (var development = await ThirdPartyHostAsync(db, localhost: true, issuer: "https://localhost/", environment: "Development"))
        {
            using var http = Connector(development);
            using var fetched = await http.GetAsync(Start(onThisMachine, resource: "https://localhost/mcp").Authorize, Ct);
            Assert.Equal(HttpStatusCode.Redirect, fetched.StatusCode);
            Assert.Contains("/Identity/Account/Login", fetched.Headers.Location!.ToString(), StringComparison.Ordinal);
        }
        // Anywhere else, or with the provider elsewhere, the Host doesn't start.
        var outside = await Assert.ThrowsAsync<InvalidOperationException>(() => ThirdPartyHostAsync(db, localhost: true, issuer: "https://localhost/"));
        Assert.StartsWith("The Host's sign-in fetches third-party clients' metadata documents from this machine (ThirdPartyClients(localhost: true)), and the environment is Production",
            outside.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: take it in Development alone, o.ThirdPartyClients(localhost: builder.Environment.IsDevelopment())", outside.Message, StringComparison.Ordinal);
        var elsewhere = await Assert.ThrowsAsync<InvalidOperationException>(() => ThirdPartyHostAsync(db, localhost: true, environment: "Development"));
        Assert.Contains("the environment is Development, its issuer and what it listens on https://app.test/", elsewhere.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_code_its_limit_refuses_is_logged_for_the_operator_and_the_page_answers_alike()
    {
        var db = await DatabaseAsync();
        var logged = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await using var app = await HostAsync(db, m =>
            {
                Codes(m);
                m.CodesPerClientPerHour = 8;
            },
            services: s => s.AddLogging(l => l.AddProvider(new TestOutputLogs(logged.Enqueue))));
        using var http = Client(app);
        var capped = Address();
        var fresh = Address();

        for (var i = 0; i < 5; i++)
        {
            using var sent = await SendCodeAsync(http, capped);
        }
        Assert.DoesNotContain(logged, l => l.Contains("A sign-in code wasn't sent", StringComparison.Ordinal));
        using (var sixth = await SendCodeAsync(http, capped))
        {
        }
        var limited = Page(await http.GetStringAsync("Identity/Account/Code", Ct), capped);
        using (var other = await SendCodeAsync(http, fresh))
        {
        }
        var unlimited = Page(await http.GetStringAsync("Identity/Account/Code", Ct), fresh);
        for (var i = 0; i < 3; i++)
        {
            using var more = await SendCodeAsync(http, Address());
        }

        // The operator reads which limit it was, never the address; the person reads the same page either way.
        Assert.Contains("warn: Levee.Identity.SignInCodeStore: A sign-in code wasn't sent: the address has had its 5 codes this hour (CodesPerAddressPerHour).", logged);
        Assert.Contains("warn: Levee.Identity.SignInCodeStore: A sign-in code wasn't sent: the client address has had its 8 codes this hour (CodesPerClientPerHour).", logged);
        Assert.DoesNotContain(logged, l => l.Contains(capped, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(unlimited, limited);
        Assert.Contains("An address is sent 5 codes an hour at most; past that, none is sent until the hour is up.", limited, StringComparison.Ordinal);

        static string Page(string html, string address) =>
            FlowValue().Replace(AntiforgeryValue().Replace(WebUtility.HtmlDecode(html).Replace(address, "<address>", StringComparison.Ordinal), ""), "");
    }

    [System.Text.RegularExpressions.GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"[^\"]*\"")]
    private static partial System.Text.RegularExpressions.Regex AntiforgeryValue();

    /// <summary>Each code page's own flow, one per address sent to.</summary>
    [System.Text.RegularExpressions.GeneratedRegex("name=\"flow\" value=\"[^\"]*\"")]
    private static partial System.Text.RegularExpressions.Regex FlowValue();
}

/// <summary>A partition's name made as a write: not what the consent page sends.</summary>
[Operation("identity.partition_name_by_write", "partition-names", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record NameByWrite(string Partition) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Partition;
}

internal sealed class NameByWriteHandler : IOperationHandler<NameByWrite, string>
{
    public Task<Result<string>> HandleAsync(NameByWrite operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<string>>(operation.Partition);
}
