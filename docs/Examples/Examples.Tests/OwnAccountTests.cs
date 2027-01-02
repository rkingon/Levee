using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace Examples.Tests;

/// <summary>
/// A person's own account, a tenant of one, deleted by them in one write over the Host's ops route with their own token, as the
/// provider signed them in with a texted code.
/// </summary>
[Collection(PipelineFixture.Shared)]
public sealed partial class OwnAccountTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex(@"Your code is (\d+)")]
    private static partial Regex Code();

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex PageToken();

    [Fact]
    public async Task A_person_deletes_their_account_and_its_tenant_in_one_write_refused_from_its_commit_and_signs_up_again_as_someone_new()
    {
        using var http = Client();
        var phone = Phone();
        var (token, person) = await SignInAsync(http, phone);
        var note = Guid.CreateVersion7();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "accounts.open", new { account = person }, token)).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "notes.create", new { id = note, tenant = person, text = "Mine" }, token)).Status);
        pipeline.Payments.Answers(HttpStatusCode.NoContent);

        // The finisher held where it erases the account's user, inside its own transaction, so what refuses the token is the commit alone.
        (HttpStatusCode Status, JsonElement Body) refused;
        long unfinished;
        Task<(HttpStatusCode Status, JsonElement Body)> deleting;
        await using (var owner = new NpgsqlConnection(pipeline.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var held = await owner.BeginTransactionAsync(Ct);
            await using (var hold = new NpgsqlCommand("""select 1 from identity."AspNetUsers" where "Id" = $1 for update""", owner, held) { Parameters = { new() { Value = person } } })
            {
                await hold.ExecuteNonQueryAsync(Ct);
            }
            deleting = SendAsync(http, "accounts.delete", new { account = person }, token);
            await EndedAsync(person);
            refused = await SendAsync(http, "notes.create", new { id = Guid.CreateVersion7(), tenant = person, text = "After" }, token);
            unfinished = await CountAsync("""
                select count(*) from identity.levee_account_endings e join identity."AspNetUsers" u on u."Id" = e.subject
                where e.subject = $1 and e.finished_at is null
                """, person);
        }
        var deleted = await deleting;

        Assert.Equal(HttpStatusCode.Unauthorized, refused.Status);
        Assert.Equal(1, unfinished);
        Assert.Equal(HttpStatusCode.OK, deleted.Status);
        var forgotten = Assert.Single(pipeline.Payments.Sent, s => s.Path.EndsWith(person, StringComparison.Ordinal));
        Assert.Equal((HttpMethod.Delete, "cards.delete", $"cards/{person}"), (forgotten.Method, forgotten.Action, forgotten.Path.TrimStart('/')));
        // Kept, with the phone it was made with; the notes removed as the migration declares; the user erased after the commit.
        Assert.Equal(1, await CountAsync("select count(*) from agreements where \"Account\" = $1 and \"Phone\" = $2 and \"ClosedAt\" is not null", person, phone));
        Assert.Equal(0, await CountAsync("select count(*) from notes where \"Tenant\" = $1", person));
        Assert.Equal(0, await CountAsync("""select count(*) from identity."AspNetUsers" where "Id" = $1""", person));
        Assert.Equal(1, await CountAsync("select count(*) from identity.levee_account_endings where subject = $1 and finished_at is not null", person));

        // The same phone signs up again: someone new, whose own account opens.
        using var again = Client();
        var (anew, someone) = await SignInAsync(again, phone);
        Assert.NotEqual(person, someone);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(again, "accounts.open", new { account = someone }, anew)).Status);
    }

    [Fact]
    public async Task The_last_owner_of_another_tenant_is_refused_with_nothing_kept_but_the_vendors_call_which_sent_again_is_done_already()
    {
        using var http = Client();
        var (token, person) = await SignInAsync(http, Phone());
        var tenant = $"acme-{Guid.NewGuid():N}";
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "accounts.open", new { account = person }, token)).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "notes.create", new { id = Guid.CreateVersion7(), tenant = person, text = "Mine" }, token)).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "tenants.found", new { tenant, team = "Core" }, token)).Status);
        pipeline.Payments.Answers(HttpStatusCode.NoContent);

        // Owning another tenant isn't owning this account: refused before anything is sent.
        var another = await SendAsync(http, "accounts.delete", new { account = tenant }, token);
        var refused = await SendAsync(http, "accounts.delete", new { account = person }, token);
        var after = await SendAsync(http, "notes.create", new { id = Guid.CreateVersion7(), tenant = person, text = "Still mine" }, token);

        Assert.Equal((HttpStatusCode.Forbidden, "access.denied"), (another.Status, another.Body.GetProperty("code").GetString()));
        Assert.DoesNotContain(pipeline.Payments.Sent, s => s.Path.EndsWith(tenant, StringComparison.Ordinal));
        Assert.Equal((HttpStatusCode.Conflict, "scope.last_owner"), (refused.Status, refused.Body.GetProperty("code").GetString()));
        Assert.Equal(1, await CountAsync("select count(*) from agreements where \"Account\" = $1 and \"Phone\" is null and \"ClosedAt\" is null", person));
        Assert.Equal(0, await CountAsync("select count(*) from identity.levee_account_endings where subject = $1", person));
        Assert.Equal(0, await CountAsync("select count(*) from levee_partition_ended where partition = $1", person));
        Assert.Equal(HttpStatusCode.OK, after.Status);
        Assert.Equal(2, await CountAsync("select count(*) from notes where \"Tenant\" = $1", person));

        // The vendor's call alone stood, since no rollback reaches it: sent again once the tenant has another owner, it's done already.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "members.grant", new { tenant, subject = $"bo-{Guid.NewGuid():N}", roles = new[] { "owner" } }, token)).Status);
        pipeline.Payments.Answers(HttpStatusCode.NotFound);
        var deleted = await SendAsync(http, "accounts.delete", new { account = person }, token);

        Assert.Equal(HttpStatusCode.OK, deleted.Status);
        Assert.Equal(2, pipeline.Payments.Sent.Count(s => s.Path.EndsWith(person, StringComparison.Ordinal)));
        Assert.Equal(1, await CountAsync("select count(*) from identity.levee_account_endings where subject = $1", person));
    }

    [Fact]
    public async Task An_mcp_call_and_an_assistants_call_with_the_persons_token_are_refused_before_the_vendor_is_reached()
    {
        using var http = Client();
        var (token, person) = await SignInAsync(http, Phone());
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "accounts.open", new { account = person }, token)).Status);
        pipeline.Payments.Answers(HttpStatusCode.NoContent);

        var assisted = await SendAsync(http, "accounts.delete", new { account = person }, token, origin: "assistant");
        var tool = await CallToolAsync(http, "accounts_delete", new { account = person }, token);

        Assert.Equal((HttpStatusCode.Forbidden, "account.person_only"), (assisted.Status, assisted.Body.GetProperty("code").GetString()));
        Assert.True(tool.GetProperty("isError").GetBoolean(), tool.ToString());
        var problem = JsonDocument.Parse(tool.GetProperty("content")[0].GetProperty("text").GetString()!).RootElement;
        // Refused in the handler's first line, the judgment, for what an MCP call lacks: Levee's proof of the person's own token.
        Assert.Equal("account.person_only", problem.GetProperty("code").GetString());
        Assert.Contains("without the person's own token", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(pipeline.Payments.Sent, s => s.Path.EndsWith(person, StringComparison.Ordinal));
        Assert.Equal(0, await CountAsync("select count(*) from identity.levee_account_endings where subject = $1", person));
        Assert.Equal(1, await CountAsync("select count(*) from agreements where \"Account\" = $1 and \"ClosedAt\" is null", person));
    }

    private HttpClient Client() => pipeline.Host.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost:5443/"), AllowAutoRedirect = false, HandleCookies = true,
    });

    private static string Phone() => "+1555" + Random.Shared.Next(1_000_000, 9_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);

    // begin-snippet: own-account-test-sign-in
    /// <summary>
    /// Signed in by a texted code on the provider's pages, as the web's OpenID Connect handler drives them for the client the Tool
    /// registered: the access token, and the account the phone proved.
    /// </summary>
    private async Task<(string Token, string Subject)> SignInAsync(HttpClient http, string phone)
    {
        var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var challenge = Convert.ToBase64String(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        const string back = "https://web.test/signin-oidc";
        using var authorize = await http.GetAsync($"connect/authorize?client_id=portal&response_type=code&scope=openid%20offline_access"
            + $"&redirect_uri={Uri.EscapeDataString(back)}&code_challenge={challenge}&code_challenge_method=S256&state=s", Ct);
        using var login = await http.GetAsync(authorize.Headers.Location!.PathAndQuery.TrimStart('/'), Ct);
        var returnUrl = System.Web.HttpUtility.ParseQueryString(authorize.Headers.Location!.Query)["ReturnUrl"]!;
        var form = PageToken().Match(await login.Content.ReadAsStringAsync(Ct)).Groups[1].Value;
        pipeline.Texts.Answers(HttpStatusCode.Accepted);
        using var sent = await PostFormAsync(http, "Identity/Account/Code?handler=Send", ("Via", "sms"), ("Address", phone), ("ReturnUrl", returnUrl), ("__RequestVerificationToken", form));
        var code = Code().Match(JsonDocument.Parse(pipeline.Texts.Sent.Last(s => s.Body.Contains(phone[1..], StringComparison.Ordinal)).Body)
            .RootElement.GetProperty("body").GetString()!).Groups[1].Value;
        using var verified = await PostFormAsync(http, "Identity/Account/Code?handler=Verify", ("Code", code), ("__RequestVerificationToken", form));
        using var authorized = await http.GetAsync(verified.Headers.Location!.OriginalString.TrimStart('/'), Ct);
        Assert.StartsWith(back, authorized.Headers.Location?.OriginalString, StringComparison.Ordinal);
        using var tokens = await http.PostAsync("connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = System.Web.HttpUtility.ParseQueryString(authorized.Headers.Location!.Query)["code"]!,
            ["redirect_uri"] = back,
            ["client_id"] = "portal",
            ["client_secret"] = pipeline.PortalSecret,
            ["code_verifier"] = verifier,
        }), Ct);
        var issued = await tokens.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return (issued.GetProperty("access_token").GetString()!, await AccountAsync(phone));
    }
    // end-snippet

    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient http, string path, params (string Key, string Value)[] fields)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent(fields.Select(f => KeyValuePair.Create(f.Key, f.Value))),
        };
        request.Headers.Add("Origin", "https://localhost:5443");
        return await http.SendAsync(request, Ct);
    }

    // begin-snippet: own-account-test-send
    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpClient http, string operation, object input, string token,
        string? origin = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"ops/{operation}") { Content = JsonContent.Create(input) };
        request.Headers.Authorization = new("Bearer", token);
        if (origin is not null)
        {
            request.Headers.Add("Levee-Origin", origin);
        }
        using var response = await http.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text));
    }
    // end-snippet

    /// <summary>
    /// A tool called over the Host's MCP route with the person's own token, initialized as a client does; a session id sent back
    /// where the server issues one.
    /// </summary>
    private static async Task<JsonElement> CallToolAsync(HttpClient http, string tool, object arguments, string token)
    {
        string? session = null;
        async Task<JsonElement> RpcAsync(object message)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "mcp") { Content = JsonContent.Create(message) };
            request.Headers.Authorization = new("Bearer", token);
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.Accept.ParseAdd("text/event-stream");
            if (session is not null)
            {
                request.Headers.Add("Mcp-Session-Id", session);
            }
            using var response = await http.SendAsync(request, Ct);
            Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
            session ??= response.Headers.TryGetValues("Mcp-Session-Id", out var id) ? id.Single() : null;
            var text = await response.Content.ReadAsStringAsync(Ct);
            var json = text.Split('\n').Select(l => l.StartsWith("data:", StringComparison.Ordinal) ? l[5..].Trim() : l.Trim()).FirstOrDefault(l => l.StartsWith('{'));
            return json is null ? default : JsonSerializer.Deserialize<JsonElement>(json);
        }
        var initialized = await RpcAsync(new { jsonrpc = "2.0", id = 1, method = "initialize",
            @params = new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "test", version = "1" } } });
        Assert.True(initialized.TryGetProperty("result", out _), initialized.ToString());
        await RpcAsync(new { jsonrpc = "2.0", method = "notifications/initialized" });
        var called = await RpcAsync(new { jsonrpc = "2.0", id = 2, method = "tools/call", @params = new { name = tool, arguments } });
        Assert.True(called.TryGetProperty("result", out var result), called.ToString());
        return result;
    }

    /// <summary>The account the identity store holds for a confirmed phone.</summary>
    private async Task<string> AccountAsync(string phone)
    {
        await using var owner = new NpgsqlConnection(pipeline.Owner);
        await owner.OpenAsync(Ct);
        await using var find = new NpgsqlCommand("""select "Id" from identity."AspNetUsers" where "PhoneNumberConfirmed" and "PhoneNumber" = $1""", owner)
        {
            Parameters = { new() { Value = phone } },
        };
        return (string)(await find.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>Waits for the account's ending to have committed.</summary>
    private async Task EndedAsync(string subject)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (await CountAsync("select count(*) from identity.levee_account_endings where subject = $1", subject) == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "Waited 20s for the account's ending to commit.");
            await Task.Delay(50, Ct);
        }
    }

    /// <summary>A count read as the owner, across every scope.</summary>
    private async Task<long> CountAsync(string sql, params object[] values)
    {
        await using var owner = new NpgsqlConnection(pipeline.Owner);
        await owner.OpenAsync(Ct);
        await using var transaction = await owner.BeginTransactionAsync(Ct);
        await LeveeOwner.AcrossScopesAsync(transaction, Ct);
        await using var count = new NpgsqlCommand(sql, owner, transaction);
        foreach (var value in values)
        {
            count.Parameters.Add(new() { Value = value });
        }
        return (long)(await count.ExecuteScalarAsync(Ct))!;
    }
}
