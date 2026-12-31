using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Identity;
using Levee.Mcp;
using Levee.Oxbow;
using Levee.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;

namespace Levee.IntegrationTests;

/// <summary>
/// A third-party MCP client, as Claude's and ChatGPT's connectors are, connecting as a member: discovery from the resource's
/// 401, its metadata document fetched through the outbound checks, the member's consent, a token for that resource alone,
/// and a tool called as the delegate the member consented to.
/// </summary>
public sealed partial class IdentityHostTests
{
    private const string Origin = "https://app.test/";
    private const string Mcp = "https://app.test/mcp";
    private const string ClientId = "https://client.example/oauth/client.json";
    private const string Callback = "https://client.example/callback";

    /// <summary>The client's documents, as their hosts would answer them: each fetch judged by the guard as production's connection is.</summary>
    private sealed class Documents(EndpointGuard guard, IReadOnlyDictionary<string, string> documents, bool localhost = false) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try
            {
                await guard.VetAsync(request.RequestUri!.Host, localhost, cancellationToken);
            }
            catch (DestinationRefusedException refused)
            {
                throw new HttpRequestException("Refused.", refused);
            }
            if (request.RequestUri.AbsoluteUri == "https://client.example/oauth/stalls.json")
            {
                // Its headers at once, then a body that never comes.
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Stalling()) };
            }
            return documents.TryGetValue(request.RequestUri.AbsoluteUri, out var json)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private sealed class Stalling : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }

    private static string Document(string clientId, string redirect, string extra = "") =>
        $$"""{"client_id":"{{clientId}}","client_name":"Example connector","redirect_uris":["{{redirect}}"],"grant_types":["authorization_code","refresh_token"]{{extra}}}""";

    private static readonly Dictionary<string, string> Clients = new()
    {
        [ClientId] = Document(ClientId, Callback, ""","token_endpoint_auth_method":"none" """),
        // ChatGPT's shape: a key preferred, none supported.
        ["https://client.example/oauth/prefers-a-key.json"] = Document("https://client.example/oauth/prefers-a-key.json", Callback,
            ""","token_endpoint_auth_method":"private_key_jwt","token_endpoint_auth_methods_supported":["none","private_key_jwt"],"jwks_uri":"https://client.example/jwks.json" """),
        ["https://inside.example/client.json"] = Document("https://inside.example/client.json", Callback),
        // A local client (a CLI, a desktop app), on whatever port is free each run.
        [Local] = $$"""{"client_id":"{{Local}}","client_name":"Local connector","redirect_uris":["http://127.0.0.1/callback","http://[::1]/callback","http://localhost/callback"],"token_endpoint_auth_method":"none"}""",
        // A connector developed beside the Host, its document served from this machine.
        ["https://localhost/connector.json"] = Document("https://localhost/connector.json", Callback, ""","token_endpoint_auth_method":"none" """),
    };

    private const string Local = "https://client.example/oauth/local.json";

    /// <summary>A Host that takes third-party clients, its MCP server a resource marked for the tenant's reads and its keys.</summary>
    private Task<WebApplication> ThirdPartyHostAsync(Database db, bool registration = false, bool thirdParty = true, Action<SignInMethods>? methods = null,
        Action<LeveeThirdPartyClients>? clients = null, bool localhost = false, string issuer = Origin, string environment = "Production", string? application = null,
        IReadOnlyDictionary<string, string?>? settings = null, Action<IServiceCollection>? services = null,
        Func<System.Security.Claims.ClaimsPrincipal, Principal?>? mapping = null, Action<WebApplication>? front = null, Action<WebApplication>? map = null,
        Action<LeveeIdentityOptions>? identity = null, bool staff = false, string[]? staffAccess = null, Action<RouteGroupBuilder>? ops = null) =>
        HostAsync(db, methods, identity: o =>
            {
                o.Issuer = new Uri(issuer);
                if (thirdParty)
                {
                    o.ThirdPartyClients(t =>
                    {
                        if (registration)
                        {
                            t.DynamicRegistration();
                        }
                        clients?.Invoke(t);
                    }, localhost);
                }
                identity?.Invoke(o);
            },
            services: s =>
            {
                s.AddLeveeEndpointResolver().Resolves("client.example", "93.184.216.34").Resolves("inside.example", "10.0.0.7").Resolves("localhost", "127.0.0.1");
                s.AddSingleton(p => new ClientMetadataWire(() => new Documents(p.GetRequiredService<EndpointGuard>(), Clients, localhost)));
                s.AddMcpServer().WithHttpTransport(o => o.Stateless = true)
                    .WithLeveeOperations(o => o.Principal = request => ValueTask.FromResult(request.User is { } user ? (mapping ?? LeveeSignIn.Principal)(user) : null));
                services?.Invoke(s);
            },
            map: app =>
            {
                if (thirdParty)
                {
                    var mcp = app.MapMcp("/mcp").LeveeResource("Example tenant", "integration", "keys");
                    if (staffAccess is not null)
                    {
                        mcp.LeveeStaffAccess(staffAccess);
                    }
                    app.MapPost("/other", () => "other").LeveeResource("Elsewhere", "integration");
                    app.MapPost("/guarded", () => "guarded").RequireAuthorization().LeveeResource("Guarded", "integration");
                }
                map?.Invoke(app);
            },
            roles: m => m.Role("owner", "member.read", "keys", "integration", "anywhere", "signed-in", "anyone").Role("viewer", "integration", "signed-in").Role("keyholder", "keys").Assignable("keys"),
            environment: environment, application: application, settings: settings, front: front, staff: staff, ops: ops);

    private HttpClient Connector(WebApplication app)
    {
        var jar = new Cookies(app.GetTestServer().CreateHandler());
        var http = new HttpClient(jar) { BaseAddress = new Uri(Origin) };
        Jars.AddOrUpdate(http, jar);
        return http;
    }

    private async Task MemberAsync(Database db, string partition, string subject, params string[] roles)
    {
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var transaction = await owner.BeginTransactionAsync(Ct);
        await LeveeOwner.GrantMembershipAsync(transaction, partition, subject, [.. roles], Ct);
        await transaction.CommitAsync(Ct);
    }

    private async Task RemoveAsync(Database db, string partition, string subject)
    {
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var remove = new NpgsqlCommand("delete from levee_membership where partition = $1 and subject = $2", owner);
        remove.Parameters.Add(new() { Value = partition });
        remove.Parameters.Add(new() { Value = subject });
        await remove.ExecuteNonQueryAsync(Ct);
    }

    private sealed record Flow(string Verifier, string Authorize);

    private static Flow Start(string clientId = ClientId, string resource = Mcp, string? scope = "integration", string redirect = Callback)
    {
        var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return new(verifier, $"connect/authorize?client_id={Uri.EscapeDataString(clientId)}&response_type=code&redirect_uri={Uri.EscapeDataString(redirect)}"
            + $"&code_challenge={challenge}&code_challenge_method=S256&state=s1&resource={Uri.EscapeDataString(resource)}"
            + (scope is null ? "" : $"&scope={Uri.EscapeDataString(scope)}"));
    }

    /// <summary>Signs the member in on the provider's page, from the authorization request it sent them to.</summary>
    private static async Task<HttpResponseMessage> SignedInAsync(HttpClient http, string authorize, string email, string password)
    {
        using var first = await http.GetAsync(authorize, Ct);
        if (first.StatusCode != HttpStatusCode.Redirect || first.Headers.Location!.ToString().Contains("/Identity/Account/Login", StringComparison.Ordinal) is false)
        {
            return await http.GetAsync(authorize, Ct);
        }
        var login = new Uri(new Uri(Origin), first.Headers.Location!);
        var page = await http.GetStringAsync(login, Ct);
        var back = System.Web.HttpUtility.ParseQueryString(login.Query)["ReturnUrl"]!;
        using var signedIn = await http.PostAsync(login.AbsolutePath + "?handler=Password", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Name"] = email, ["Password"] = password, ["ReturnUrl"] = back, ["__RequestVerificationToken"] = Antiforgery().Match(page).Groups[1].Value,
        }), Ct);
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        return await http.GetAsync(back.TrimStart('/'), Ct);
    }

    /// <summary>
    /// The consent page's form, answered: the request it holds posted back with the member's decision, after what
    /// <paramref name="meanwhile"/> does once the page is shown.
    /// </summary>
    private static async Task<HttpResponseMessage> AnswerAsync(HttpClient http, HttpResponseMessage asked, string decision = "allow", string? partition = null,
        Action<Dictionary<string, string>>? tamper = null, Func<Task>? meanwhile = null)
    {
        Assert.True(asked.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.SeeOther, await asked.Content.ReadAsStringAsync(Ct));
        Assert.StartsWith("/Identity/Account/Consent", asked.Headers.Location!.ToString(), StringComparison.Ordinal);
        var page = await http.GetStringAsync(asked.Headers.Location!.ToString().TrimStart('/'), Ct);
        var form = Hidden().Matches(page).ToDictionary(m => WebUtility.HtmlDecode(m.Groups[1].Value), m => WebUtility.HtmlDecode(m.Groups[2].Value));
        form["levee_decision"] = decision;
        form["levee_partition"] = partition ?? Partition().Match(page).Groups[1].Value;
        tamper?.Invoke(form);
        if (meanwhile is not null)
        {
            await meanwhile();
        }
        return await http.PostAsync("connect/authorize", new FormUrlEncodedContent(form), Ct);
    }

    [System.Text.RegularExpressions.GeneratedRegex("<input (?=[^>]*type=\"hidden\")[^>]*?name=\"([^\"]+)\"[^>]*?value=\"([^\"]*)\"")]
    private static partial System.Text.RegularExpressions.Regex Hidden();

    [System.Text.RegularExpressions.GeneratedRegex("name=\"levee_partition\" value=\"([^\"]+)\"")]
    private static partial System.Text.RegularExpressions.Regex Partition();

    private static System.Collections.Specialized.NameValueCollection Returned(HttpResponseMessage response, string redirect = Callback)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(redirect + "?", response.Headers.Location!.OriginalString, StringComparison.Ordinal);
        return System.Web.HttpUtility.ParseQueryString(response.Headers.Location!.Query);
    }

    private static Task<JsonElement> ExchangeAsync(HttpClient http, Flow flow, string code, string clientId = ClientId, string resource = Mcp, string redirect = Callback) =>
        TokenAsync(http, ("grant_type", "authorization_code"), ("code", code), ("redirect_uri", redirect), ("client_id", clientId),
            ("code_verifier", flow.Verifier), ("resource", resource));

    private static Task<JsonElement> RenewAsync(HttpClient http, JsonElement tokens, string clientId = ClientId, string? resource = Mcp) =>
        TokenAsync(http, [("grant_type", "refresh_token"), ("refresh_token", tokens.GetProperty("refresh_token").GetString()!), ("client_id", clientId),
            .. resource is null ? Array.Empty<(string, string)>() : [("resource", resource)]]);

    /// <summary>The whole connection: the member signs in, consents, and the client exchanges its code for the delegate's tokens.</summary>
    private async Task<JsonElement> ConnectAsync(HttpClient http, string email, string password, string clientId = ClientId, string? scope = "integration")
    {
        var flow = Start(clientId, scope: scope);
        var code = Returned(await AnswerAsync(http, await SignedInAsync(http, flow.Authorize, email, password)))["code"]!;
        var tokens = await ExchangeAsync(http, flow, code, clientId);
        Assert.True(tokens.TryGetProperty("access_token", out _), tokens.ToString());
        return tokens;
    }

    /// <summary>A JSON-RPC call to the MCP server, as a client over streamable HTTP sends it.</summary>
    private static async Task<(HttpStatusCode Status, string? Challenge, JsonElement Body)> McpAsync(HttpClient http, string method, object parameters, string? token,
        string path = "mcp")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method, @params = parameters }),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        if (token is not null)
        {
            request.Headers.Authorization = new("Bearer", token);
        }
        using var response = await http.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        var json = text.Split('\n').Select(l => l.StartsWith("data:", StringComparison.Ordinal) ? l[5..].Trim() : l.Trim()).FirstOrDefault(l => l.StartsWith('{'));
        return (response.StatusCode, response.Headers.WwwAuthenticate.ToString(), json is null ? default : JsonSerializer.Deserialize<JsonElement>(json));
    }

    private static object Call(string tool, object arguments) => new { name = tool, arguments };

    [Fact]
    public async Task A_third_party_mcp_client_connects_as_the_member_who_consented_and_acts_in_their_partition_alone()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var ada = await UserAsync(app, "ada@example.test", "Correct-horse-1");
        await MemberAsync(db, "acme", ada, "owner");

        // Discovery, from the resource's own 401.
        var unauthenticated = await McpAsync(http, "tools/list", new { }, token: null);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.Status);
        Assert.Contains("resource_metadata=\"https://app.test/.well-known/oauth-protected-resource/mcp\"", unauthenticated.Challenge, StringComparison.Ordinal);
        var resource = await http.GetFromJsonAsync<JsonElement>(".well-known/oauth-protected-resource/mcp", Ct);
        Assert.Equal(Mcp, resource.GetProperty("resource").GetString());
        Assert.Equal(Origin, resource.GetProperty("authorization_servers")[0].GetString());
        Assert.Equal(["integration", "keys"], resource.GetProperty("scopes_supported").EnumerateArray().Select(s => s.GetString()));
        var server = await http.GetFromJsonAsync<JsonElement>(".well-known/oauth-authorization-server", Ct);
        Assert.Equal(Origin, server.GetProperty("issuer").GetString());
        Assert.Equal("https://app.test/connect/authorize", server.GetProperty("authorization_endpoint").GetString());
        Assert.Equal("https://app.test/connect/token", server.GetProperty("token_endpoint").GetString());
        Assert.True(server.GetProperty("client_id_metadata_document_supported").GetBoolean());
        Assert.Equal(["S256"], server.GetProperty("code_challenge_methods_supported").EnumerateArray().Select(s => s.GetString()));
        Assert.Contains("none", server.GetProperty("token_endpoint_auth_methods_supported").EnumerateArray().Select(s => s.GetString()));
        Assert.False(server.TryGetProperty("registration_endpoint", out _));

        // The member signs in, and the consent page names the client, where it returns and what it would do.
        var flow = Start();
        var asked = await SignedInAsync(http, flow.Authorize, "ada@example.test", "Correct-horse-1");
        var page = await http.GetStringAsync(asked.Headers.Location!.ToString().TrimStart('/'), Ct);
        Assert.Contains("Example connector", page, StringComparison.Ordinal);
        Assert.Contains("client.example", page, StringComparison.Ordinal);
        Assert.Contains("<code>integration</code>", page, StringComparison.Ordinal);
        Assert.Contains("value=\"acme\"", page, StringComparison.Ordinal);
        var returned = Returned(await AnswerAsync(http, asked));
        Assert.Equal("s1", returned["state"]);
        Assert.Equal(Origin, returned["iss"]);
        var tokens = await ExchangeAsync(http, flow, returned["code"]!);
        var token = tokens.GetProperty("access_token").GetString();

        // A tool, as the delegate: the member's partition, the words they consented to, and the client that acted, in the audit.
        var called = await McpAsync(http, "tools/call", Call("identity_tenant_read", new { scope = "acme" }), token);
        Assert.Equal(HttpStatusCode.OK, called.Status);
        Assert.False(called.Body.GetProperty("result").TryGetProperty("isError", out var error) && error.GetBoolean(), called.Body.ToString());
        var who = await McpAsync(http, "tools/call", Call("identity_touch", new { scope = "acme" }), token);
        Assert.False(who.Body.GetProperty("result").TryGetProperty("isError", out var failed) && failed.GetBoolean(), who.Body.ToString());
        await using (var owner = new NpgsqlConnection(db.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var audit = new NpgsqlCommand("select subject, client from levee_audit where operation = 'identity.touch'", owner);
            await using var row = await audit.ExecuteReaderAsync(Ct);
            Assert.True(await row.ReadAsync(Ct));
            Assert.Equal((ada, ClientId), (row.GetString(0), row.GetString(1)));
        }
        // Another partition, or a tool it wasn't consented to, is refused: the second as HTTP's insufficient scope, naming the word.
        var elsewhere = await McpAsync(http, "tools/call", Call("identity_tenant_read", new { scope = "globex" }), token);
        Assert.True(elsewhere.Body.GetProperty("result").GetProperty("isError").GetBoolean());
        var keys = await McpAsync(http, "tools/call", Call("identity_keys_list", new { scope = "acme" }), token);
        Assert.Equal(HttpStatusCode.Forbidden, keys.Status);
        Assert.Contains("error=\"insufficient_scope\", scope=\"integration keys\"", keys.Challenge, StringComparison.Ordinal);

        // A token in the address is refused, whatever it is.
        var addressed = await McpAsync(http, "tools/list", new { }, token: null, path: "mcp?access_token=" + token);
        Assert.Equal(HttpStatusCode.Unauthorized, addressed.Status);
        Assert.Contains("error=\"invalid_request\"", addressed.Challenge, StringComparison.Ordinal);

        // Kept going by its refresh token, as a connector reconnects for weeks; one asking for no word it was granted gets none.
        var renewed = await RenewAsync(http, tokens);
        Assert.True(renewed.TryGetProperty("access_token", out _), renewed.ToString());
        var none = await TokenAsync(http, ("grant_type", "refresh_token"), ("refresh_token", renewed.GetProperty("refresh_token").GetString()!),
            ("client_id", ClientId), ("resource", Mcp), ("scope", "offline_access"));
        Assert.Equal("invalid_scope", none.GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_token_for_a_resource_is_refused_everywhere_else_and_a_resource_not_marked_is_never_issued()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var bo = await UserAsync(app, "bo@example.test", "Correct-horse-2");
        await MemberAsync(db, "acme", bo, "owner");
        var token = (await ConnectAsync(http, "bo@example.test", "Correct-horse-2")).GetProperty("access_token").GetString();

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.tenant_read", new { scope = "acme" }, token)).Status);
        using var other = new HttpRequestMessage(HttpMethod.Post, "other");
        other.Headers.Authorization = new("Bearer", token);
        using var refused = await http.SendAsync(other, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Contains("error=\"invalid_token\"", refused.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);

        // A resource the Host didn't mark, or none named, is no token's.
        using var unmarked = await http.GetAsync(Start(resource: "https://app.test/elsewhere").Authorize, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, unmarked.StatusCode);
        Assert.Contains("invalid_target", await unmarked.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        // Nor does the web's own client get a resource's token.
        using var first = await http.GetAsync(Authorize + "&resource=" + Uri.EscapeDataString(Mcp), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, first.StatusCode);
    }

    /// <summary>
    /// The identity and app logins at the least ceiling Levee takes: a consent holds its turn on one of the identity login's
    /// connections while its store reads and writes on another, beside the one the sweep holds, and the Host listens for
    /// signals on one of the app's while an operation takes another.
    /// </summary>
    [Fact]
    public async Task A_member_consents_and_the_client_connects_with_each_login_at_its_least_ceiling()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, settings: new Dictionary<string, string?>
        {
            ["Postgres:Logins:identity:MaxConnections"] = "4",
            ["Postgres:Logins:app:MaxConnections"] = "3",
        });
        using var http = Connector(app);
        var fay = await UserAsync(app, "fay@example.test", "Correct-horse-30");
        await MemberAsync(db, "acme", fay, "owner");

        var tokens = await ConnectAsync(http, "fay@example.test", "Correct-horse-30");

        Assert.Equal(HttpStatusCode.OK, (await McpAsync(http, "tools/list", new { }, tokens.GetProperty("access_token").GetString())).Status);
    }

    [Fact]
    public async Task A_member_consents_to_no_word_their_role_doesnt_grant_nor_to_a_partition_not_offered()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var cy = await UserAsync(app, "cy@example.test", "Correct-horse-3");
        await MemberAsync(db, "acme", cy, "viewer");

        // A word their role doesn't grant is left out, the rest granted.
        var beyond = Start(scope: "integration keys");
        var narrowed = await ExchangeAsync(http, beyond, Returned(await AnswerAsync(http, await SignedInAsync(http, beyond.Authorize, "cy@example.test", "Correct-horse-3")))["code"]!);
        Assert.Equal(["integration"], WordsOf(narrowed));

        var elsewhere = Start();
        Assert.Equal("access_denied", Returned(await AnswerAsync(http, await http.GetAsync(elsewhere.Authorize, Ct), partition: "globex"))["error"]);
        var denied = Start();
        Assert.Equal("access_denied", Returned(await AnswerAsync(http, await http.GetAsync(denied.Authorize, Ct), decision: "deny"))["error"]);
        // A consent answered once grants nothing a second time, and one edited on its way back grants nothing.
        var once = Start();
        var asked = await http.GetAsync(once.Authorize, Ct);
        var location = asked.Headers.Location!.ToString().TrimStart('/');
        var page = await http.GetStringAsync(location, Ct);
        var form = Hidden().Matches(page).ToDictionary(m => WebUtility.HtmlDecode(m.Groups[1].Value), m => WebUtility.HtmlDecode(m.Groups[2].Value));
        form["levee_decision"] = "allow";
        form["levee_partition"] = "acme";
        Assert.NotNull(Returned(await http.PostAsync("connect/authorize", new FormUrlEncodedContent(form), Ct))["code"]);
        Assert.Equal("access_denied", Returned(await http.PostAsync("connect/authorize", new FormUrlEncodedContent(form), Ct))["error"]);
        var edited = Start();
        Assert.Equal("access_denied", Returned(await AnswerAsync(http, await http.GetAsync(edited.Authorize, Ct), tamper: f => f["state"] = "other"))["error"]);
        // Asking with no one signed in and no page to show is an error, never a code.
        using var stranger = Connector(app);
        Assert.Equal("consent_required", Returned(await stranger.GetAsync(Start().Authorize + "&prompt=none", Ct))["error"]);
    }

    [Fact]
    public async Task A_member_consents_to_what_any_of_their_roles_there_grants_together()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var kim = await UserAsync(app, "kim@example.test", "Correct-horse-3");
        await MemberAsync(db, "acme", kim, "viewer", "keyholder");

        var both = Start(scope: "integration keys");
        var answered = Returned(await AnswerAsync(http, await SignedInAsync(http, both.Authorize, "kim@example.test", "Correct-horse-3")));

        Assert.NotNull(answered["code"]);
    }

    /// <summary>A delegate's consent is held to what the member's roles there grant as it's asked: a tenant's role edited since grants it no longer.</summary>
    [Fact]
    public async Task A_member_consents_to_what_a_tenant_role_grants_them_there_as_it_is_now()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var kim = await UserAsync(app, "kim@example.test", "Correct-horse-3");
        await MemberAsync(db, "acme", kim, "viewer");
        var role = Guid.CreateVersion7();
        await OwnerAsync(db, $"""
            insert into levee_tenant_role (id, partition, name, access) values ('{role}', 'acme', 'Keyholder', array['keys']);
            update levee_membership set tenant_roles = array['{role}']::uuid[] where partition = 'acme' and subject = '{kim}';
            """);

        var first = Start(scope: "integration keys");
        var granted = await ExchangeAsync(http, first, Returned(await AnswerAsync(http, await SignedInAsync(http, first.Authorize, "kim@example.test", "Correct-horse-3")))["code"]!);
        await OwnerAsync(db, $"update levee_tenant_role set access = array['integration'] where id = '{role}'");
        var second = Start(scope: "integration keys");
        var narrowed = await ExchangeAsync(http, second, Returned(await AnswerAsync(http, await http.GetAsync(second.Authorize, Ct)))["code"]!);

        Assert.Equal(["integration", "keys"], WordsOf(granted));
        Assert.Equal(["integration"], WordsOf(narrowed));
    }

    [Fact]
    public async Task A_metadata_document_is_held_to_its_redirect_uris_and_fetched_from_no_private_address()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var dee = await UserAsync(app, "dee@example.test", "Correct-horse-4");
        await MemberAsync(db, "acme", dee, "owner");

        // A redirect the document doesn't name is never redirected to.
        using var stray = await http.GetAsync(Start(redirect: "https://elsewhere.example/callback").Authorize, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, stray.StatusCode);
        // A document whose host resolves to a private address is never fetched, and makes no client.
        using var inside = await http.GetAsync(Start("https://inside.example/client.json").Authorize, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, inside.StatusCode);
        Assert.Contains("private", await inside.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        using var scope = app.Services.CreateScope();
        var applications = scope.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictApplicationManager>();
        Assert.Null(await applications.FindByClientIdAsync("https://inside.example/client.json", Ct));
        // An id that reads other than it's written (a direction override) is no client's: refused before anything is fetched.
        using var reversed = await http.GetAsync(Start("https://client.example/oauth/\u202Enosj.tneilc").Authorize, Ct);
        Assert.Contains("format", await reversed.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        // A host that answers its headers and stalls its body holds the fetch no longer than its deadline.
        using var stalled = await http.GetAsync(Start("https://client.example/oauth/stalls.json").Authorize, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, stalled.StatusCode);
        Assert.Contains("within ten seconds", await stalled.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        // A client that prefers a key and can do without one connects as a public client.
        var tokens = await ConnectAsync(http, "dee@example.test", "Correct-horse-4", "https://client.example/oauth/prefers-a-key.json");
        Assert.True(tokens.TryGetProperty("refresh_token", out _));
        // A Tool's client is never a document's to take, nor a document's the Tool's.
        await using var owner = NpgsqlDataSource.Create(db.Owner);
        await LeveeIdentitySetup.WebClientAsync(owner, "https://client.example/tool", "tool-secret", new Uri(Callback), new Uri(Callback), Ct);
        using var taken = await http.GetAsync(Start("https://client.example/tool").Authorize, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, taken.StatusCode);
        Assert.Contains("another client's", await taken.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidOperationException>(() => LeveeIdentitySetup.WebClientAsync(owner, ClientId, "secret", new Uri(Callback), new Uri(Callback), Ct));
    }

    [Fact]
    public async Task Dynamic_registration_is_off_unless_the_app_allows_it_and_then_limited()
    {
        var db = await DatabaseAsync();
        var metadata = JsonContent.Create(new { client_name = "Registered", redirect_uris = new[] { Callback }, token_endpoint_auth_method = "none" });
        await using (var off = await ThirdPartyHostAsync(db))
        {
            using var http = Connector(off);
            using var refused = await http.PostAsync("connect/register", metadata, Ct);
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        }
        await using var on = await ThirdPartyHostAsync(db, registration: true);
        using var client = Connector(on);
        Assert.Equal("https://app.test/connect/register",
            (await client.GetFromJsonAsync<JsonElement>(".well-known/openid-configuration", Ct)).GetProperty("registration_endpoint").GetString());
        using var secret = await client.PostAsync("connect/register",
            JsonContent.Create(new { client_name = "Secret", redirect_uris = new[] { Callback }, token_endpoint_auth_method = "client_secret_basic" }), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, secret.StatusCode);
        var registered = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++)
        {
            using var response = await client.PostAsync("connect/register",
                JsonContent.Create(new { client_name = "Registered", redirect_uris = new[] { Callback } }), Ct);
            registered.Add(response.StatusCode);
        }
        Assert.Equal([.. Enumerable.Repeat(HttpStatusCode.Created, 10), HttpStatusCode.TooManyRequests], registered);
    }

    [Fact]
    public async Task A_revoked_consent_and_a_removed_member_end_the_clients_tokens()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var fay = await UserAsync(app, "fay@example.test", "Correct-horse-6");
        await MemberAsync(db, "acme", fay, "owner");
        await MemberAsync(db, "globex", fay, "owner");

        // The person's own operations list and revoke it, at once: its refresh token and its access token are refused.
        var tokens = await ConnectAsync(http, "fay@example.test", "Correct-horse-6");
        var person = await SignInAsync(Client(app), "fay@example.test", "Correct-horse-6");
        var personal = person.GetProperty("access_token").GetString();
        var mine = await SendAsync(http, "identity.consents_mine", new { }, personal);
        var consent = Assert.Single(mine.Body.EnumerateArray());
        Assert.Equal(ClientId, consent.GetProperty("client").GetString());
        Assert.Equal("acme", consent.GetProperty("scope").GetString());
        // A delegate manages no consents: its token is its resource's alone.
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.consents_mine", new { }, tokens.GetProperty("access_token").GetString())).Status);
        Assert.True((await SendAsync(http, "identity.consents_revoke", new { id = consent.GetProperty("id").GetGuid() }, personal)).Body.GetBoolean());
        Assert.Equal("invalid_grant", (await RenewAsync(http, tokens)).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await McpAsync(http, "tools/list", new { }, tokens.GetProperty("access_token").GetString())).Status);

        // Removed from the partition: refused there at once, its refresh refused and its consent gone.
        var again = await ConnectAsync(http, "fay@example.test", "Correct-horse-6");
        await RemoveAsync(db, "acme", fay);
        var called = await McpAsync(http, "tools/call", Call("identity_tenant_read", new { scope = "acme" }), again.GetProperty("access_token").GetString());
        Assert.True(called.Body.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Equal("invalid_grant", (await RenewAsync(http, again)).GetProperty("error").GetString());
        Assert.Empty((await SendAsync(http, "identity.consents_mine", new { }, personal)).Body.EnumerateArray());
    }

    [Fact]
    public async Task A_members_consent_is_the_apps_to_decide_as_a_persons_and_asked_again_for_every_token()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, methods: m => Decided(m.Passwords()));
        using var http = Connector(app);
        var gil = await UserAsync(app, "gil@example.test", "Correct-horse-21");
        var hal = await UserAsync(app, "hal.staff@example.test", "Correct-horse-22");
        await MemberAsync(db, "acme", gil, "owner");
        await MemberAsync(db, "acme", hal, "owner");
        Staffing.Staff[hal] = true;

        // Asked at the consent, the client a third party's, and at every token after it, with how the member signed in.
        var tokens = await ConnectAsync(http, "gil@example.test", "Correct-horse-21");
        Assert.Contains(Staffing.Asked[gil], d => (d.Client, d.Method, d.ThirdParty) == (ClientId, "pwd", true));
        var asked = Staffing.Asked[gil].Count;
        var renewed = await RenewAsync(http, tokens);
        Assert.True(renewed.TryGetProperty("access_token", out _), renewed.ToString());
        Assert.All(Staffing.Asked[gil].Skip(asked), d => Assert.Equal((ClientId, "pwd", true), (d.Client, d.Method, d.ThirdParty)));
        Assert.True(Staffing.Asked[gil].Count > asked);

        // A decision that can't answer refuses nothing for good.
        Staffing.FailingOnce[gil] = true;
        Assert.Equal("temporarily_unavailable", (await RenewAsync(http, renewed)).GetProperty("error").GetString());
        var held = await RenewAsync(http, renewed);
        Assert.True(held.TryGetProperty("access_token", out _), held.ToString());

        // The app refusing the client ends the consent for good, and everything issued under it.
        Staffing.RefusedClients[ClientId] = true;
        try
        {
            Assert.Equal("invalid_grant", (await RenewAsync(http, held)).GetProperty("error").GetString());
            Assert.Equal("access_denied", Returned(await http.GetAsync(Start().Authorize, Ct))["error"]);
        }
        finally
        {
            Staffing.RefusedClients.TryRemove(ClientId, out _);
        }
        Assert.Equal("invalid_grant", (await RenewAsync(http, held)).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await McpAsync(http, "tools/list", new { }, held.GetProperty("access_token").GetString())).Status);
        var personal = (await SignInAsync(Client(app), "gil@example.test", "Correct-horse-21")).GetProperty("access_token").GetString();
        Assert.Empty((await SendAsync(http, "identity.consents_mine", new { }, personal)).Body.EnumerateArray());

        // Staff consent to nothing: a delegate holds what its member's memberships grant, so only a person's is admitted.
        using var staff = Connector(app);
        Assert.Equal("access_denied", Returned(await SignedInAsync(staff, Start().Authorize, "hal.staff@example.test", "Correct-horse-22"))["error"]);
    }

    [Fact]
    public async Task A_member_consents_to_what_their_organizations_role_grants_in_a_project_under_it()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var ivy = await UserAsync(app, "ivy@example.test", "Correct-horse-23");
        await OrganizationOwnerAsync(db, ivy);
        // A viewer in the project, whose role there grants no keys; the organization's owner role does.
        await MemberAsync(db, "rocket", ivy, "viewer");

        var tokens = await ConnectAsync(http, "ivy@example.test", "Correct-horse-23", scope: "integration keys");
        var keys = await McpAsync(http, "tools/call", Call("identity_keys_list", new { scope = "rocket" }), tokens.GetProperty("access_token").GetString());
        Assert.Equal(HttpStatusCode.OK, keys.Status);
        Assert.False(keys.Body.GetProperty("result").TryGetProperty("isError", out var error) && error.GetBoolean(), keys.Body.ToString());

        // Off the project, still under the organization: the consent holds by its role alone; off both, it ends.
        await RemoveAsync(db, "rocket", ivy);
        var renewed = await RenewAsync(http, tokens);
        Assert.True(renewed.TryGetProperty("access_token", out _), renewed.ToString());
        await using (var owner = new NpgsqlConnection(db.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var remove = new NpgsqlCommand($"delete from levee_parent_membership where subject = '{ivy}'", owner);
            await remove.ExecuteNonQueryAsync(Ct);
        }
        Assert.Equal("invalid_grant", (await RenewAsync(http, renewed)).GetProperty("error").GetString());
    }

    /// <summary>The project <c>rocket</c> under the organization <c>acme-org</c>, <paramref name="subject"/> the organization's owner.</summary>
    private async Task OrganizationOwnerAsync(Database db, string subject)
    {
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var transaction = await owner.BeginTransactionAsync(Ct);
        await using var setup = new NpgsqlCommand($"""
            create table projects (id text primary key, organization_id text not null);
            {LeveeSchema.ParentIsolation("projects", "organization_id")}
            {LeveeSchema.ScopeParents("projects", "id", "organization_id")}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into projects values ('rocket', 'acme-org');
            insert into levee_parent_membership (parent, subject, declared_roles) values ('acme-org', '{subject}', array['owner']);
            """, owner, transaction);
        await setup.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }

    [Fact]
    public async Task What_a_client_is_told_is_the_issuers_whatever_host_the_request_names()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);

        foreach (var path in new[] { ".well-known/oauth-protected-resource/mcp", ".well-known/oauth-authorization-server",
            ".well-known/openid-configuration" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Host = "evil.example";
            using var response = await http.SendAsync(request, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.DoesNotContain("evil.example", text, StringComparison.Ordinal);
            Assert.Contains("https://app.test/", text, StringComparison.Ordinal);
        }
        // A resource the Host's own authorization guards challenges with its metadata too.
        using var guarded = await http.PostAsync("guarded", null, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, guarded.StatusCode);
        Assert.Contains("resource_metadata=\"https://app.test/.well-known/oauth-protected-resource/guarded\"", guarded.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        using var challenged = new HttpRequestMessage(HttpMethod.Post, "mcp") { Content = JsonContent.Create(new { }) };
        challenged.Headers.Host = "evil.example";
        using var answer = await http.SendAsync(challenged, Ct);
        Assert.Contains("resource_metadata=\"https://app.test/", answer.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_app_that_stops_taking_third_party_clients_honors_none_it_took()
    {
        var db = await DatabaseAsync();
        JsonElement tokens;
        await using (var app = await ThirdPartyHostAsync(db))
        {
            using var http = Connector(app);
            var gus = await UserAsync(app, "gus@example.test", "Correct-horse-7");
            await MemberAsync(db, "acme", gus, "owner");
            tokens = await ConnectAsync(http, "gus@example.test", "Correct-horse-7");
        }
        await using var without = await ThirdPartyHostAsync(db, thirdParty: false);
        using var client = Connector(without);
        Assert.Equal("invalid_grant", (await RenewAsync(client, tokens, resource: null)).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, "identity.whoami", new { }, tokens.GetProperty("access_token").GetString())).Status);
        using var asked = await client.GetAsync(Start(scope: null).Authorize.Replace("&resource=" + Uri.EscapeDataString(Mcp), "", StringComparison.Ordinal), Ct);
        Assert.Equal("unauthorized_client", Returned(asked)["error"]);
        using var discovery = await client.GetAsync(".well-known/oauth-protected-resource/mcp", Ct);
        Assert.Equal(HttpStatusCode.NotFound, discovery.StatusCode);
    }

    [Fact]
    public async Task The_consent_page_says_each_word_by_its_line_and_how_the_client_became_known()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, registration: true);
        using var http = Connector(app);
        var gus = await UserAsync(app, "gus@example.test", "Correct-horse-30");
        await MemberAsync(db, "acme", gus, "owner");
        async Task<string> PageAsync(HttpResponseMessage asked) =>
            WebUtility.HtmlDecode(await http.GetStringAsync(asked.Headers.Location!.ToString().TrimStart('/'), Ct));

        // A client known by its metadata document: its host, and that no one vouches for who runs it.
        var asked = await SignedInAsync(http, Start(scope: "integration keys").Authorize, "gus@example.test", "Correct-horse-30");
        var page = await PageAsync(asked);
        // Each by its line first, the word beside it, in a group of its own; a member's consent has no boxes to tick.
        Assert.Matches("(?s)<legend>integration</legend>.*<span class=\"consent-line\">Read and touch the tenant's integration probes.</span>\\s*<span class=\"consent-meta\">\\s*<code>integration</code>", page);
        Assert.Matches("(?s)<legend>keys</legend>.*<span class=\"consent-line\">Issue the tenant's keys and hand its clients over.</span>\\s*<span class=\"consent-meta\">\\s*<code>keys</code>", page);
        Assert.DoesNotContain("type=\"checkbox\"", page, StringComparison.Ordinal);
        Assert.Contains("Its name is the one its own document at <code>client.example</code> gives; who runs it hasn't been verified.", page, StringComparison.Ordinal);
        Assert.DoesNotContain("It registered itself", page, StringComparison.Ordinal);

        // One that registered itself.
        using var registration = await http.PostAsync("connect/register", JsonContent.Create(new { client_name = "Registered", redirect_uris = new[] { Callback } }), Ct);
        var registered = (await registration.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("client_id").GetString()!;
        var registeredPage = await PageAsync(await http.GetAsync(Start(registered).Authorize, Ct));
        Assert.Contains("It registered itself here, under the name it gave; who runs it hasn't been verified.", registeredPage, StringComparison.Ordinal);
        Assert.DoesNotContain("Its name is the one its own document", registeredPage, StringComparison.Ordinal);

        // A request asked before a deploy took a word off the resource (member.read, still described): asked again, never shown with it.
        await using (var owner = new NpgsqlConnection(db.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var stale = new NpgsqlCommand("update identity.levee_consent_requests set request = jsonb_set(request, '{levee_words}', '\"integration member.read\"') where id = $1", owner);
            stale.Parameters.Add(new() { Value = Guid.Parse(System.Web.HttpUtility.ParseQueryString(new Uri(new Uri(Origin), asked.Headers.Location!).Query)["id"]!) });
            Assert.Equal(1, await stale.ExecuteNonQueryAsync(Ct));
        }
        var refused = await PageAsync(asked);
        Assert.Contains("That request isn't one waiting for your answer. Start again from the app.", refused, StringComparison.Ordinal);
        Assert.DoesNotContain("<code>member.read</code>", refused, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_that_takes_third_party_clients_starts_only_with_an_issuer_and_words_its_operations_declare()
    {
        var db = await DatabaseAsync();
        var unset = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, identity: o => o.ThirdPartyClients()));
        Assert.StartsWith("The Host's sign-in takes third-party clients and its issuer isn't an https address with no query", unset.Message, StringComparison.Ordinal);
        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, identity: o => (o.Issuer, _) = (new Uri(Origin), o.ThirdPartyClients()),
            map: app => app.MapPost("/other", () => "other").LeveeResource("Elsewhere", "nothing.declares")));
        Assert.StartsWith("The resource Elsewhere is marked for 'nothing.declares'", unknown.Message, StringComparison.Ordinal);
        // signed-in is declared (identity.whoami) and no line describes it: the Host starts with it until a resource offers it.
        var undescribed = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, identity: o => (o.Issuer, _) = (new Uri(Origin), o.ThirdPartyClients()),
            map: app => app.MapPost("/other", () => "other").LeveeResource("Elsewhere", "integration", "signed-in")));
        Assert.Equal("The resource Elsewhere offers 'signed-in', and no [assembly: AccessWord] describes it, so a member asked to let a client do it would be shown the "
            + "word and nothing a person reads. Fix: describe it once, in the project whose own operations declare it, [assembly: AccessWord(\"signed-in\", "
            + "\"<YourLine>\")], a line saying what they let an app do (LEVEE154).", undescribed.Message);
        var untaken = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, map: app => app.MapPost("/other", () => "other").LeveeResource("Elsewhere", "integration")));
        Assert.StartsWith("The resource Elsewhere is marked (.LeveeResource), and the Host's sign-in takes no third-party clients", untaken.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_issuer_is_the_Identity_Issuer_setting_where_the_app_sets_none_and_the_apps_own_where_it_does()
    {
        var db = await DatabaseAsync();
        var setting = new Dictionary<string, string?> { ["Identity:Issuer"] = Origin };
        await using var configured = await HostAsync(db, identity: o => o.ThirdPartyClients(), settings: setting);
        await using var own = await HostAsync(db, identity: o => (o.Issuer, _) = (new Uri("https://own.test/"), o.ThirdPartyClients()), settings: setting);
        var malformed = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, identity: o => o.ThirdPartyClients(),
            settings: new Dictionary<string, string?> { ["Identity:Issuer"] = "app.test" }));

        Assert.Equal(Origin, (await Client(configured).GetFromJsonAsync<JsonElement>(".well-known/oauth-authorization-server", Ct)).GetProperty("issuer").GetString());
        Assert.Equal("https://own.test/", (await Client(own).GetFromJsonAsync<JsonElement>(".well-known/oauth-authorization-server", Ct)).GetProperty("issuer").GetString());
        Assert.Contains("Fix: set Identity:Issuer to the Host's public https address", malformed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_refused_once_it_listens_never_sweeps_and_one_that_starts_does()
    {
        var db = await DatabaseAsync();
        using var sweeps = new SweepsHeard();

        Task refused;
        using (var root = Traced.Root())
        {
            refused = sweeps.Begun(root.TraceId);
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, identity: o => (o.Issuer, _) = (new Uri(Origin), o.ThirdPartyClients()),
                map: app => app.MapPost("/other", () => "other").LeveeResource("Elsewhere", "integration", "signed-in")));
            Assert.StartsWith("The resource Elsewhere offers 'signed-in'", refusal.Message, StringComparison.Ordinal);
        }
        using (var root = Traced.Root())
        {
            var swept = sweeps.Begun(root.TraceId);
            await using var started = await HostAsync(db);
            await swept.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            await started.StopAsync(Ct);
        }

        // Begun before the refusal, a sweep would meet a container being disposed, logged beside it as a database's failure.
        Assert.False(refused.IsCompleted);
    }

    [Fact]
    public async Task A_host_refused_once_it_listens_begins_no_job_and_logs_no_connections_failure()
    {
        var db = await DatabaseAsync();
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"{OxbowSql.Sql}\n{LeveeSchema.ProcessJobTable()}\n{PostgresFixture.Grants}");
        // Due as the Host starts: Levee's own upkeep, which a node that had begun work would fetch at once.
        await PostgresFixture.ExecuteOnAsync(db.Owner, "insert into oxbow_job (kind, args) values ('levee_job_ends', '{}')");
        var jobs = new NpgsqlConnectionStringBuilder(postgres.Jobs) { Database = db.Name }.ConnectionString;
        // Oxbow logs that it started (its event 1) as it launches its loops, before any of them runs: heard whatever the
        // disposal that follows a refusal cancels before it's written.
        static bool Started((string Category, LogLevel Level, int EventId, string Message) e) => e.Category == "Oxbow" && e.EventId == 1;
        Action<IServiceCollection> Jobs(EventLogs logs) => s =>
        {
            s.AddLogging(l => l.AddFilter("Oxbow", LogLevel.Information));
            s.AddSingleton<ILoggerProvider>(logs);
            s.AddLeveeOxbow(_ => NpgsqlDataSource.Create(jobs), o => o.Queues["default"] = new QueueOptions()).AddLeveeJobs();
        };

        var refused = new EventLogs();
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, identity: o => (o.Issuer, _) = (new Uri(Origin), o.ThirdPartyClients()),
            services: Jobs(refused), map: app => app.MapPost("/other", () => "other").LeveeResource("Elsewhere", "integration", "signed-in")));
        Assert.StartsWith("The resource Elsewhere offers 'signed-in'", refusal.Message, StringComparison.Ordinal);

        // Oxbow works once the Host has started: refused before then, it never started, took no job, joined no queue and never
        // led, and nothing met the Host being disposed to be logged beside the refusal as the database's failure.
        Assert.DoesNotContain(refused.Entries, Started);
        Assert.Equal("available 0", await OwnerScalarAsync(db, "select state::text || ' ' || attempt from oxbow_job"));
        Assert.Equal(0L, await OwnerScalarAsync(db, "select (select count(*) from oxbow_queue) + (select count(*) from oxbow_leader) + (select count(*) from oxbow_periodic_job)"));
        Assert.DoesNotContain(refused.Entries, e => e.Category == "Microsoft.EntityFrameworkCore.Database.Connection");

        // The same Host, started: Oxbow says so, and takes the job.
        var started = new EventLogs();
        await using (await HostAsync(db, services: Jobs(started)))
        {
            Assert.Contains(started.Entries, Started);
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (await OwnerScalarAsync(db, "select attempt from oxbow_job") is (short)0 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100, Ct);
            }
            Assert.NotEqual((short)0, await OwnerScalarAsync(db, "select attempt from oxbow_job"));
        }
    }

    /// <summary>A sweep begun in a trace the test asked after: its advisory lock taken, as Npgsql traces the command.</summary>
    private sealed class SweepsHeard : IDisposable
    {
        private readonly ActivityListener _listener;
        private readonly ConcurrentQueue<(ActivityTraceId Trace, TaskCompletionSource Sweep)> _asked = new();

        public SweepsHeard()
        {
            _listener = new()
            {
                ShouldListenTo = source => source.Name == "Npgsql",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = a =>
                {
                    foreach (var (trace, sweep) in _asked)
                    {
                        if (trace == a.TraceId && a.TagObjects.Any(t => $"{t.Value}".Contains("pg_try_advisory_lock", StringComparison.Ordinal)))
                        {
                            sweep.TrySetResult();
                        }
                    }
                },
            };
            ActivitySource.AddActivityListener(_listener);
        }

        /// <summary>Completed once a sweep begins in <paramref name="trace"/>, asked before anything in it runs.</summary>
        public Task Begun(ActivityTraceId trace)
        {
            var sweep = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _asked.Enqueue((trace, sweep));
            return sweep.Task;
        }

        public void Dispose() => _listener.Dispose();
    }

    [Fact]
    public async Task Consents_are_a_persons_own_revoked_only_by_their_declared_write()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db);
        using var http = Connector(app);
        var hal = await UserAsync(app, "hal@example.test", "Correct-horse-8");
        await MemberAsync(db, "acme", hal, "owner");
        var tokens = await ConnectAsync(http, "hal@example.test", "Correct-horse-8");
        var personal = (await SignInAsync(Client(app), "hal@example.test", "Correct-horse-8")).GetProperty("access_token").GetString();
        var id = Assert.Single((await SendAsync(http, "identity.consents_mine", new { }, personal)).Body.EnumerateArray()).GetProperty("id").GetGuid();

        // A read that would revoke is refused, and the consent holds.
        Assert.Equal(HttpStatusCode.InternalServerError, (await SendAsync(http, "identity.consents_revoke_in_read", new { id }, personal)).Status);
        // So is one declaring only a vendor's effect, writable as it is.
        Assert.Equal(ConsentChecks.FromRead.Format("identity.consents_revoke_outside"),
            (await SendAsync(http, "identity.consents_revoke_outside", new { id }, personal)).Body.GetString());
        Assert.True((await RenewAsync(http, tokens)).TryGetProperty("access_token", out _));
        // Another person's consent isn't theirs to revoke.
        await UserAsync(app, "ivy@example.test", "Correct-horse-9");
        var theirs = (await SignInAsync(Client(app), "ivy@example.test", "Correct-horse-9")).GetProperty("access_token").GetString();
        Assert.False((await SendAsync(http, "identity.consents_revoke", new { id }, theirs)).Body.GetBoolean());
    }

    [Fact]
    public async Task A_third_party_client_neither_starts_a_guest_nor_carries_one()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, methods: m => Guests(m.Passwords()));
        using var http = Connector(app);

        // Asking for a guest as a web does starts none: the stranger is sent to sign in.
        using var asked = await http.GetAsync(Start().Authorize + "&levee_guest=1", Ct);
        Assert.Equal(HttpStatusCode.Redirect, asked.StatusCode);
        Assert.Contains("/Identity/Account/Login", asked.Headers.Location!.ToString(), StringComparison.Ordinal);
        // Nor does the native app's guest grant start one for it.
        var granted = await TokenAsync(http, ("grant_type", "urn:levee:params:oauth:grant-type:guest"), ("client_id", ClientId), ("scope", "offline_access"));
        Assert.False(granted.TryGetProperty("access_token", out _), granted.ToString());
        await using (var owner = new NpgsqlConnection(db.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var count = new NpgsqlCommand("select count(*) from identity.levee_guests", owner);
            Assert.Equal(0L, await count.ExecuteScalarAsync(Ct));
        }
        // A browser that's a guest (a web started it) is asked to sign in, never asked to consent as the guest.
        using (var started = await http.GetAsync(Authorize + "&levee_guest=1", Ct))
        {
            Assert.StartsWith(Web, started.Headers.Location!.ToString(), StringComparison.Ordinal);
        }
        using var carried = await http.GetAsync(Start().Authorize, Ct);
        Assert.Contains("/Identity/Account/Login", carried.Headers.Location!.ToString(), StringComparison.Ordinal);
    }
}
