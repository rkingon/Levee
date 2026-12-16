using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Identity;
using Levee.Oxbow;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using OpenIddict.Server;
using Sample.Adapters;

namespace Levee.LoadTests;

/// <summary>
/// Bursts of sign-ins against an identity provider Levee composes, in process: a native app's guests started at the token
/// endpoint (each a new account and partition), each refreshed, a tenant's server's client credentials, and people signing
/// in for the first time with an emailed code through the provider's own pages (each a new account). Every caller comes from
/// an address of its own, so sign-in's per-address limits hold at their defaults and what's measured is the work, not the
/// refusals. Direct: sign-in's sweep and consents take session locks.
/// </summary>
internal static partial class SignIn
{
    private const string Native = "load-app";

    private const string NativeRedirect = "com.levee.load:/signed-in";

    private const string Web = "https://web.load/signin-oidc";

    private const string Client = "load-client";

    /// <summary>The address a simulated caller connects from, as a proxy would forward it; read by the Host's load-only middleware.</summary>
    private const string AddressHeader = "X-Load-Address";

    private static int _callers;

    public static async Task RunAsync(LoadDatabase database, CancellationToken ct)
    {
        var args = database.Args;
        var bursts = args.Bursts ?? [50, 200, 1_000];
        await RegisterAsync(database, ct);
        await using var app = await HostAsync(database, ct);
        var server = app.GetTestServer();

        var report = new Report("Load: sign-in bursts");
        foreach (var line in await database.DescribeAsync(ct))
        {
            report.Line(line);
        }
        report.Line("- In process (TestServer), direct, sign-in's limits at their defaults, every caller its own address. Each burst's callers start at once; "
            + "ok/s is the burst's successes over its wall time. A burst of 10 of each runs first, unreported. Tokens are signed and encrypted with RSA keys held in memory.");

        // One small burst of each step first, unreported: the first callers after start would otherwise time the JIT and
        // the caches filling. Every one of them must succeed, or what's measured after it isn't sign-in working.
        var failed = (await BurstsAsync(server, 10, ct)).SelectMany(r => r.Samples).Where(s => s.Error is not null).ToList();
        if (failed.Count > 0)
        {
            throw new InvalidOperationException($"Sign-in's warmup failed {failed.Count} of 40: "
                + string.Join(", ", failed.GroupBy(f => $"{f.Op}: {f.Error}").Select(g => $"{g.Key} ({g.Count()})")));
        }
        var rows = new List<IReadOnlyList<string>>();
        foreach (var size in bursts.Select(b => (int)b))
        {
            foreach (var run in await BurstsAsync(server, size, ct))
            {
                rows.AddRange(run.Summaries().Select(s => (IReadOnlyList<string>)[size.ToString(CultureInfo.InvariantCulture), s.Op, .. Markdown.Timed(s)]));
            }
        }
        report.Heading("Results").Table(["burst", "step", .. Markdown.TimedHeaders], rows, textColumns: 2);
        await report.WriteAsync(Program.Out(args), "signin", DateTimeOffset.UtcNow);
    }

    /// <summary>Each step as a burst of <paramref name="size"/>, in turn: guests started, each refreshed, client credentials, first sign-ins by code.</summary>
    private static async Task<Run[]> BurstsAsync(TestServer server, int size, CancellationToken ct)
    {
        var refresh = new string?[size];
        var guests = await Driver.BurstAsync(size, async (i, token) =>
        {
            using var http = Caller(server, cookies: false);
            var body = await TokenAsync(http, token, ("grant_type", "urn:levee:params:oauth:grant-type:guest"), ("client_id", Native), ("scope", "offline_access"));
            refresh[i] = body.TryGetProperty("refresh_token", out var r) ? r.GetString() : null;
            return Issued("guest grant", body);
        }, ct);
        var refreshed = await Driver.BurstAsync(size, async (i, token) =>
        {
            if (refresh[i] is not { } kept)
            {
                return new("refresh", "no guest to refresh");
            }
            using var http = Caller(server, cookies: false);
            return Issued("refresh", await TokenAsync(http, token, ("grant_type", "refresh_token"), ("refresh_token", kept), ("client_id", Native)));
        }, ct);
        var credentials = await Driver.BurstAsync(size, async (_, token) =>
        {
            using var http = Caller(server, cookies: false);
            return Issued("client credentials", await TokenAsync(http, token, ("grant_type", "client_credentials"), ("client_id", Client),
                ("client_secret", Client + "-secret")));
        }, ct);
        var people = await Driver.BurstAsync(size, async (_, token) =>
        {
            using var http = Caller(server, cookies: true);
            return await CodeSignInAsync(http, $"p{Guid.NewGuid():N}@load.test", token);
        }, ct);
        return [guests, refreshed, credentials, people];
    }

    private static async Task RegisterAsync(LoadDatabase database, CancellationToken ct)
    {
        await LeveeIdentitySetup.NativeClientAsync(database.Owner, Native, "The load's app", new Uri(NativeRedirect), guests: true, ct);
        await LeveeIdentitySetup.WebClientAsync(database.Owner, "web", "web-secret", new Uri(Web), new Uri("https://web.load/signout-callback-oidc"), ct);
        await LeveeIdentitySetup.ScopedClientAsync(database.Owner, Client, Client + "-secret", "load-tenant", ["member"], ct);
    }

    /// <summary>A Host as an app composes sign-in: the Sample's operations, Identity on its own role, the load's code delivery and guest promotion.</summary>
    private static async Task<WebApplication> HostAsync(LoadDatabase database, CancellationToken ct)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development,
            ApplicationName = database.Environment.ApplicationName,
        });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddConfiguration(LoadDatabase.Settings(database.Args.Postgres, LoadDatabase.Name));
        builder.Configuration["Sample:BannedWords"] = "none";
        var services = builder.Services;
        services.AddSingleton(_ => LeveeDataSource.Create(builder.Configuration, builder.Environment, "app"));
        services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddLeveeOperations(builder.Configuration, o => o.Membership(m => m.Role("owner", "member")));
        services.AddLeveePostgres<SampleDbContext>();
        services.AddLeveeOxbow(_ => LeveeDataSource.Create(builder.Configuration, builder.Environment, "jobs")).AddLeveeJobs();
        services.AddSingleton<IAccessPolicy, LoadAccess>();
        services.AddScoped<IJobPrincipals, LoadRestore>();
        services.AddLeveeIdentity(builder.Configuration, builder.Environment, o => o.SignIn
            .EmailCodes(code => new SendLoadCode(code.Address, code.Code))
            .Guests(guest => new KeepLoadGuestWork(guest.Partition, guest.Member)));
        // Keys in memory: a certificate's key on macOS signs through the keychain, about a hundred times a second for the
        // whole process however many ask, which would measure the Mac rather than sign-in. Each from its parameters: a key
        // over an RSA instance works out on first use whether it's private, and callers asking at once can be told it isn't.
        var signing = new RsaSecurityKey(RSA.Create(2048).ExportParameters(includePrivateParameters: true)) { KeyId = "load-signing" };
        var encryption = new RsaSecurityKey(RSA.Create(2048).ExportParameters(includePrivateParameters: true)) { KeyId = "load-encryption" };
        services.Configure<OpenIddictServerOptions>(o =>
        {
            o.SigningCredentials.Clear();
            o.SigningCredentials.Add(new SigningCredentials(signing, SecurityAlgorithms.RsaSha256));
            o.EncryptionCredentials.Clear();
            o.EncryptionCredentials.Add(new EncryptingCredentials(encryption, SecurityAlgorithms.RsaOAEP, SecurityAlgorithms.Aes256CbcHmacSha512));
        });
        var app = builder.Build();
        // Load-only: every simulated caller is its own address, as a proxy's forwarded one would be, so per-address limits
        // count each caller apart.
        app.Use((http, next) =>
        {
            if (http.Request.Headers[AddressHeader] is [{ } address] && IPAddress.TryParse(address, out var parsed))
            {
                http.Connection.RemoteIpAddress = parsed;
            }
            return next(http);
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapLeveeIdentity();
        await app.StartAsync(ct);
        return app;
    }

    private static HttpClient Caller(TestServer server, bool cookies)
    {
        var n = Interlocked.Increment(ref _callers);
        var http = new HttpClient(cookies ? new Cookies(server.CreateHandler()) : server.CreateHandler()) { BaseAddress = new Uri("https://localhost/") };
        http.DefaultRequestHeaders.Add(AddressHeader, $"10.{(n >> 16) & 255}.{(n >> 8) & 255}.{n & 255}");
        return http;
    }

    private static Outcome Issued(string step, JsonElement body) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty("access_token", out _) ? new(step)
            : new(step, body.ValueKind == JsonValueKind.Object && body.TryGetProperty("error", out var error) ? error.GetString() : "no token");

    private static async Task<JsonElement> TokenAsync(HttpClient http, CancellationToken ct, params (string Key, string Value)[] form)
    {
        using var response = await http.PostAsync("connect/token", new FormUrlEncodedContent(form.Select(f => KeyValuePair.Create(f.Key, f.Value))), ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        return text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text);
    }

    /// <summary>
    /// A person's first sign-in as a web's OpenID Connect handler drives it: authorize, the code sent and entered on the
    /// provider's page, back to the web with the authorization's code, redeemed. Fails unless a code was delivered and the
    /// tokens were issued.
    /// </summary>
    private static async Task<Outcome> CodeSignInAsync(HttpClient http, string address, CancellationToken ct)
    {
        const string Step = "first sign-in by code";
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier)));
        using var first = await http.GetAsync($"connect/authorize?client_id=web&response_type=code&scope=openid%20offline_access&redirect_uri={Uri.EscapeDataString(Web)}"
            + $"&code_challenge={challenge}&code_challenge_method=S256&state=s", ct);
        if (first.Headers.Location is not { } toLogin)
        {
            return new(Step, $"authorize answered {(int)first.StatusCode}");
        }
        var back = HttpUtility.ParseQueryString(new Uri(new Uri("https://localhost/"), toLogin).Query)["ReturnUrl"];
        if (back is null)
        {
            return new(Step, "no return address");
        }
        using (var sent = await PostAsync(http, "Identity/Account/Code", "Send", ct, ("Via", "email"), ("Address", address), ("ReturnUrl", back)))
        {
            if (!SentCodes.Last.TryGetValue(address, out _))
            {
                return new(Step, $"no code delivered ({(int)sent.StatusCode})");
            }
        }
        string proved;
        using (var verified = await PostAsync(http, "Identity/Account/Code", "Verify", ct, ("Code", SentCodes.Last[address])))
        {
            // The way back is the authorization request bound to the sign-in it just wrote, its proof beside the request's own parameters.
            if (verified.Headers.Location?.ToString() is not { } to || to.Split('?')[0] != back.Split('?')[0])
            {
                return new(Step, $"the code wasn't taken ({(int)verified.StatusCode})");
            }
            proved = to;
        }
        using var coded = await http.GetAsync(proved.TrimStart('/'), ct);
        if (coded.Headers.Location is not { } toWeb || !toWeb.ToString().StartsWith(Web, StringComparison.Ordinal))
        {
            return new(Step, $"no code back to the web ({(int)coded.StatusCode})");
        }
        var code = HttpUtility.ParseQueryString(toWeb.Query)["code"] ?? "";
        return Issued(Step, await TokenAsync(http, ct, ("grant_type", "authorization_code"), ("code", code), ("redirect_uri", Web), ("client_id", "web"),
            ("client_secret", "web-secret"), ("code_verifier", verifier)));
    }

    /// <summary>A form posted as a browser posts it: the sign-in page's antiforgery token, and where it's from.</summary>
    private static async Task<HttpResponseMessage> PostAsync(HttpClient http, string page, string handler, CancellationToken ct, params (string Key, string Value)[] fields)
    {
        var token = Antiforgery().Match(await http.GetStringAsync("Identity/Account/Login", ct)).Groups[1].Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{page}?handler={handler}")
        {
            Content = new FormUrlEncodedContent(fields.Select(f => KeyValuePair.Create(f.Key, f.Value)).Append(KeyValuePair.Create("__RequestVerificationToken", token))),
        };
        request.Headers.Add("Origin", "https://localhost");
        return await http.SendAsync(request, ct);
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex Antiforgery();

    /// <summary>A browser's cookie jar, which the test server's handler doesn't keep: one per simulated person.</summary>
    private sealed class Cookies(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private readonly CookieContainer _jar = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_jar.GetCookieHeader(request.RequestUri!) is { Length: > 0 } cookies)
            {
                request.Headers.Add("Cookie", cookies);
            }
            var response = await base.SendAsync(request, cancellationToken);
            foreach (var set in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
            {
                _jar.SetCookies(request.RequestUri!, set);
            }
            return response;
        }
    }
}
