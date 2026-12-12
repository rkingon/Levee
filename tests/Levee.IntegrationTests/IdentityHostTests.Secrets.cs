using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Levee.Testing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A confidential supplied scheme's client secret: sealed on its provider's row, opened by Levee only as its code is redeemed,
/// sent to its own issuer's token endpoint and nowhere else; and every supplied provider's discovery, keys and tokens fetched
/// as a tenant's endpoint is, never from an address of the platform's own.
/// </summary>
public sealed partial class IdentityHostTests
{
    private const string Public = "93.184.216.34";

    private static string ConfidentialName() => Guid.NewGuid().ToString("D");

    /// <summary>The app's context with the providers' table beside the Sample's, and where their secrets are sealed.</summary>
    private static void SignOnContext(IServiceCollection s)
    {
        s.AddDbContext<SignOnDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        s.AddLeveePostgres<SignOnDb>();
        s.AddScoped<ISignOnRows, EfSignOnRows>();
        s.AddLeveeSchemeSecrets<SignOnRow, SignOnClient>(r => r.Client, c => c.Issuer, c => c.Secret);
    }

    private async Task SignOnTableAsync(Database db) =>
        await PostgresFixture.ExecuteOnAsync(db.Owner, SignOnDb.Sql + PostgresFixture.Held<SignOnDb>() + LeveeSchema.Grants("app"));

    private static async Task KeepAsync(WebApplication app, string name, string issuer, string secret, string? tenant = null)
    {
        var kept = await app.Services.GetRequiredService<Dispatcher>().SendAsync(new KeepSignOnClient(Guid.Parse(name), issuer, secret, tenant),
            new SystemPrincipal("levee.identity"), Ct);
        Assert.True(kept.IsSuccess, kept.IsSuccess ? null : kept.Error.Message);
    }

    private static async Task<byte[]?> StoredAsync(Database db, string name)
    {
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"select client from {SignOnDb.Table} where id = @id", owner);
        command.Parameters.AddWithValue("id", Guid.Parse(name));
        return await command.ExecuteScalarAsync(Ct) as byte[];
    }

    /// <summary>Signs in with the scheme as far as its callback: the page the browser lands on.</summary>
    private static async Task<HttpResponseMessage> CalledBackFromAsync(WebApplication app, FakeProvider provider, string name)
    {
        using var http = Client(app);
        using var challenged = await ChallengeAsync(http, name);
        return await CalledBackAsync(http, provider.Approve(challenged, Guid.NewGuid().ToString("N")));
    }

    [Fact]
    public async Task A_confidential_schemes_secret_is_sealed_at_rest_and_sent_with_its_code_alone()
    {
        var db = await DatabaseAsync();
        await SignOnTableAsync(db);
        var (provider, name, keys) = (Provider(), ConfidentialName(), Keys());
        var (open, open2) = (Provider(), SchemeName());
        Supply(name, provider, confidential: true);
        Supply(open2, open);
        var heard = new OpeningsHeard();
        await using var app = await HostAsync(db, Supplied, context: SignOnContext, services: s =>
        {
            Reaching(keys, provider, open)(s);
            s.AddSingleton<ICredentialOpenings>(heard);
        });
        var secret = $"secret-{Guid.NewGuid():N}";
        await KeepAsync(app, name, provider.Authority, secret);

        using var signedIn = await CalledBackFromAsync(app, provider, name);
        using var publicly = await CalledBackFromAsync(app, open, open2);
        var rotated = $"rotated-{Guid.NewGuid():N}";
        await KeepAsync(app, name, provider.Authority, rotated);
        using var again = await CalledBackFromAsync(app, provider, name);

        Assert.DoesNotContain("didn't finish", await TextAsync(signedIn), StringComparison.Ordinal);
        Assert.DoesNotContain("didn't finish", await TextAsync(publicly), StringComparison.Ordinal);
        Assert.Equal([secret, rotated], provider.Secrets);
        Assert.Empty(open.Secrets);
        var stored = (await StoredAsync(db, name))!;
        Assert.False(stored.AsSpan().IndexOf(Encoding.UTF8.GetBytes(rotated)) >= 0);
        var openings = await heard.AtLeastAsync(2);
        Assert.All(openings, o => Assert.Equal((name, "token", CredentialOpened.Opened, Guid.Parse(name), "levee.identity"), (o.Provider, o.Action, o.Outcome, o.Key, o.Caller?.Subject)));
    }

    [Fact]
    public async Task A_secret_entered_for_another_issuer_or_copied_from_another_row_is_sent_nowhere()
    {
        var db = await DatabaseAsync();
        await SignOnTableAsync(db);
        var (provider, moved, copied, keys) = (Provider(), ConfidentialName(), ConfidentialName(), Keys());
        Supply(moved, provider, confidential: true);
        Supply(copied, provider, confidential: true);
        await using var app = await HostAsync(db, Supplied, context: SignOnContext, services: Reaching(keys, provider));
        // The issuer a tenant changed to another path on the same host, its secret not entered again.
        await KeepAsync(app, moved, provider.Authority + "previous/", "the-old-providers");
        await KeepAsync(app, copied, provider.Authority, "its-own");
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"update {SignOnDb.Table} set client = (select client from {SignOnDb.Table} where id = '{moved}') where id = '{copied}'");

        using var fromMoved = await CalledBackFromAsync(app, provider, moved);
        using var fromCopied = await CalledBackFromAsync(app, provider, copied);

        Assert.Contains("didn't finish", await TextAsync(fromMoved), StringComparison.Ordinal);
        Assert.Contains("didn't finish", await TextAsync(fromCopied), StringComparison.Ordinal);
        Assert.Empty(provider.Secrets);
    }

    [Fact]
    public async Task A_confidential_schemes_secret_is_read_only_in_its_reads_own_scope()
    {
        var db = await DatabaseAsync();
        await SignOnTableAsync(db);
        var (provider, name, keys) = (Provider(), ConfidentialName(), Keys());
        Supply(name, provider, confidential: true);
        await using var app = await HostAsync(db, Supplied, context: SignOnContext, services: Reaching(keys, provider));
        // Its row, but in another tenant's scope than the one its scheme's read is sent in.
        await KeepAsync(app, name, provider.Authority, "another-tenants", tenant: "sso:someone-else");

        using var landed = await CalledBackFromAsync(app, provider, name);

        Assert.Contains("didn't finish", await TextAsync(landed), StringComparison.Ordinal);
        Assert.Empty(provider.Secrets);
    }

    [Fact]
    public async Task A_confidential_schemes_secret_is_read_in_the_scope_its_read_ran_in_never_one_taken_again()
    {
        var db = await DatabaseAsync();
        await SignOnTableAsync(db);
        var (provider, name, keys) = (Provider(), ConfidentialName(), Keys());
        Supply(name, provider, confidential: true);
        // Each read made in its own scope; its handler's answer moves the next taking of its scope elsewhere.
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins(n =>
            {
                DriftingSchemes.Answered.TryRemove(n, out _);
                return new ReadDriftingScheme(n);
            }, (SuppliedProvider p) => Scheme(p))),
            context: SignOnContext, services: Reaching(keys, provider));
        var secret = $"secret-{Guid.NewGuid():N}";
        await KeepAsync(app, name, provider.Authority, secret);

        OfferedScheme? offered;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            offered = await scope.ServiceProvider.GetRequiredService<ExternalSchemes>().FindAsync(name, Ct);
        }
        using var landed = await CalledBackFromAsync(app, provider, name);

        Assert.Equal(($"sso:{name}", true), (offered?.Scope?.Key, offered?.Scope?.ReadOnly == true));
        Assert.DoesNotContain("didn't finish", await TextAsync(landed), StringComparison.Ordinal);
        Assert.Equal([secret], provider.Secrets);
    }

    [Fact]
    public async Task A_confidential_scheme_not_named_by_its_rows_key_or_with_nowhere_its_secret_is_sealed_is_offered_nowhere()
    {
        var db = await DatabaseAsync();
        await SignOnTableAsync(db);
        var (provider, misnamed, keys) = (Provider(), SchemeName(), Keys());
        Supply(misnamed, provider, confidential: true);
        await using var app = await HostAsync(db, Supplied, context: SignOnContext, services: Reaching(keys, provider));
        using var http = Client(app);

        using var challenged = await ChallengeAsync(http, misnamed);

        Assert.DoesNotContain(provider.Authority, challenged.Headers.Location?.ToString() ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task Where_secrets_are_sealed_is_refused_at_start_with_no_supplied_schemes()
    {
        var db = await DatabaseAsync();
        await SignOnTableAsync(db);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, m => m.Passwords(), context: SignOnContext));

        Assert.Contains("AddLeveeSchemeSecrets says where the secrets", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Where_secrets_are_sealed_is_refused_at_start_in_a_root_the_apps_store_doesnt_map()
    {
        var db = await DatabaseAsync();
        await SignOnTableAsync(db);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, Supplied, context: s =>
        {
            s.AddDbContext<SignOnDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            s.AddLeveePostgres<SignOnDb>();
            s.AddLeveeSchemeSecrets<CliConnection, CliKey>(c => c.Key, k => k.Account, k => k.Secret);
        }));

        Assert.Contains("SignOnDb doesn't map CliConnection", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Providers_on_this_machine_are_refused_at_start_outside_Development()
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, m => Supplied(m.ReachesLocalhost(true))));

        Assert.Contains("ReachesLocalhost(builder.Environment.IsDevelopment())", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_supplied_authority_at_a_private_address_is_refused_before_anything_is_sent()
    {
        var db = await DatabaseAsync();
        var (inside, name, keys) = (Provider(), SchemeName(), Keys());
        Supply(name, inside);
        var logs = new Logs();
        await using var app = await HostAsync(db, Supplied, services: s =>
        {
            Reaching(keys, r => r.Resolves(new Uri(inside.Authority).IdnHost, "10.0.0.5"))(s);
            s.AddSingleton<ILoggerProvider>(logs);
        });
        using var http = Client(app);

        using var challenged = await ChallengeAsync(http, name);

        Assert.Equal(HttpStatusCode.Redirect, challenged.StatusCode);
        Assert.EndsWith("/Identity/Account/Login", challenged.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(ProviderNet.Reached, url => url.StartsWith(inside.Authority, StringComparison.Ordinal));
        Assert.Contains(logs.Entries, e => e.Message.Contains($"{name}'s provider wasn't reached", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_token_endpoint_its_discovery_puts_at_a_private_or_cleartext_address_is_sent_no_code_or_secret()
    {
        var db = await DatabaseAsync();
        await SignOnTableAsync(db);
        var (privately, cleartext, first, second, keys) = (Provider(), Provider(), ConfidentialName(), ConfidentialName(), Keys());
        var inside = $"inside-{Guid.NewGuid():N}.test";
        privately.TokenAt = $"https://{inside}/token";
        cleartext.TokenAt = cleartext.Authority.Replace("https://", "http://", StringComparison.Ordinal) + "token";
        Supply(first, privately, confidential: true);
        Supply(second, cleartext, confidential: true);
        await using var app = await HostAsync(db, Supplied, context: SignOnContext,
            services: Reaching(keys, r => r.Resolves(inside, "10.0.0.9"), privately, cleartext));
        await KeepAsync(app, first, privately.Authority, "for-the-private");
        await KeepAsync(app, second, cleartext.Authority, "for-the-cleartext");

        using var fromPrivate = await CalledBackFromAsync(app, privately, first);
        using var fromCleartext = await CalledBackFromAsync(app, cleartext, second);

        Assert.Contains("didn't finish", await TextAsync(fromPrivate), StringComparison.Ordinal);
        Assert.Contains("didn't finish", await TextAsync(fromCleartext), StringComparison.Ordinal);
        Assert.DoesNotContain(ProviderNet.Reached, url => url.Contains(inside, StringComparison.Ordinal) || url == cleartext.TokenAt);
        Assert.Empty(privately.Secrets);
        Assert.Empty(cleartext.Secrets);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"invalid_client","error_description":"you sent {0}"}""")]
    [InlineData(HttpStatusCode.OK, """{"error":"invalid_grant","error_description":"you sent {0}"}""")]
    [InlineData(HttpStatusCode.OK, """you sent {0}""")]
    [InlineData(HttpStatusCode.OK, """{"access_token":"a","token_type":"Bearer","id_token":"{jwt}"}""")]
    public async Task A_providers_refusal_echoing_the_secret_is_never_logged_or_shown(HttpStatusCode status, string answer)
    {
        var db = await DatabaseAsync();
        await SignOnTableAsync(db);
        var (provider, name, keys) = (Provider(), ConfidentialName(), Keys());
        // A token whose key id is the secret it was sent: validating it would log that key id.
        static string Token(string posted)
        {
            var header = Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode($$"""{"alg":"RS256","kid":"{{System.Web.HttpUtility.ParseQueryString(posted)["client_secret"]}}"}""");
            return $"{header}.{Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode("{}")}.c2ln";
        }
        provider.TokenAnswer = (status, posted => answer.Replace("{0}", posted, StringComparison.Ordinal).Replace("{jwt}", Token(posted), StringComparison.Ordinal));
        Supply(name, provider, confidential: true);
        var logs = new Logs();
        await using var app = await HostAsync(db, Supplied, context: SignOnContext, services: s =>
        {
            Reaching(keys, provider)(s);
            s.AddSingleton<ILoggerProvider>(logs);
        });
        var secret = $"echoed-{Guid.NewGuid():N}";
        await KeepAsync(app, name, provider.Authority, secret);

        using var landed = await CalledBackFromAsync(app, provider, name);

        var page = await TextAsync(landed);
        Assert.Contains("didn't finish", page, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, page, StringComparison.Ordinal);
        Assert.DoesNotContain(logs.Entries, e => e.Message.Contains(secret, StringComparison.Ordinal)
            || e.Exception?.ToString().Contains(secret, StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task A_scheme_added_at_start_keeps_its_own_secret_beside_confidential_supplied_ones()
    {
        var db = await DatabaseAsync();
        await SignOnTableAsync(db);
        var (corp, keys) = (Provider(), Keys());
        await using var app = await HostAsync(db, Supplied, context: SignOnContext, services: s =>
        {
            Reaching(keys, corp)(s);
            s.AddAuthentication().AddOpenIdConnect("Corp", "Corp", o =>
            {
                o.Authority = corp.Authority;
                o.ClientId = "levee-app";
                o.ClientSecret = "the-corps-own";
                o.ResponseType = OpenIdConnectResponseType.Code;
                o.ResponseMode = OpenIdConnectResponseMode.Query;
                o.BackchannelHttpHandler = new ProviderNet(new EndpointGuard(new PublicResolver()), localhost: false, corp);
            });
        });

        using var landed = await CalledBackFromAsync(app, corp, "Corp");

        Assert.DoesNotContain("didn't finish", await TextAsync(landed), StringComparison.Ordinal);
        Assert.Equal(["the-corps-own"], corp.Secrets);
    }

    [Fact]
    public async Task Events_the_app_registers_by_type_still_run_and_Levees_checks_still_hold()
    {
        var db = await DatabaseAsync();
        var (refusing, lying, refusingName, lyingName, keys) = (Provider(), Provider(), SchemeName(), SchemeName(), Keys());
        Supply(refusingName, refusing);
        Supply(lyingName, lying);
        lying.TokenIssuer = "https://elsewhere.test/";
        RefusingEvents.Refuses[refusingName] = true;
        await using var app = await HostAsync(db, Supplied, services: s =>
        {
            Reaching(keys, refusing, lying)(s);
            s.AddScoped<RefusingEvents>();
            s.ConfigureAll<OpenIdConnectOptions>(o => o.EventsType = typeof(RefusingEvents));
        });

        using var refused = await CalledBackFromAsync(app, refusing, refusingName);
        using var lied = await CalledBackFromAsync(app, lying, lyingName);

        Assert.Contains("didn't finish", await TextAsync(refused), StringComparison.Ordinal);
        Assert.Contains("didn't finish", await TextAsync(lied), StringComparison.Ordinal);
        Assert.True(RefusingEvents.Validated.ContainsKey(refusingName));
    }

    /// <summary>Every host a public address: a static scheme's own backchannel, which isn't Levee's.</summary>
    private sealed class PublicResolver : IEndpointResolver
    {
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) => Task.FromResult(new[] { IPAddress.Parse(Public) });
    }
}

/// <summary>The app's own events for every OpenID Connect handler, made per request: one scheme's sign-ins refused.</summary>
internal sealed class RefusingEvents : OpenIdConnectEvents
{
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Refuses = new();

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Validated = new();

    public override Task TokenValidated(TokenValidatedContext context)
    {
        Validated[context.Scheme.Name] = true;
        if (Refuses.ContainsKey(context.Scheme.Name))
        {
            context.Fail("The app refuses this one.");
        }
        return Task.CompletedTask;
    }
}

/// <summary>A tenant's provider's client, as the tenant entered it at its provider.</summary>
[Credential]
public sealed partial record SignOnClient(string Issuer, [property: Secret] string Secret);

public readonly record struct SignOnRowId(Guid Value);

/// <summary>A tenant's provider, its row's key the scheme's name, its client secret sealed on it.</summary>
public sealed class SignOnRow : IAggregateRoot
{
    private SignOnRow(SignOnRowId id, string tenant)
    {
        Id = id;
        Tenant = tenant;
    }

    public SignOnRowId Id { get; private set; }

    public string Tenant { get; private set; }

    public Sealed<SignOnClient>? Client { get; private set; }

    public uint Version { get; private set; }

    public static SignOnRow Add(Guid id, string tenant) => new(new SignOnRowId(id), tenant);

    public void Enter(SignOnClient client) => Client = Sealed.Of(client);
}

internal sealed class SignOnDb(DbContextOptions<SignOnDb> options) : DbContext(options)
{
    public const string Table = "sign_on_providers";

    public static string Sql { get; } = $"""
        create table {Table} (id uuid primary key, tenant text not null, client bytea);
        {LeveeSchema.Isolation(Table, "tenant")}
        """;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        // The Sample's roots, which the catalog's versioned operations name, as SampleDbContext maps them.
        modelBuilder.Entity<Sample.Domain.Note>(e =>
        {
            e.ToTable(Sample.Adapters.SampleDbContext.NotesTable);
            e.HasKey(n => n.Id);
            e.Property(n => n.Id).HasColumnName("id");
            e.Property(n => n.Tenant).HasColumnName("tenant");
            e.Property(n => n.Text).HasColumnName("text").HasConversion(Sample.Adapters.SampleDbContext.TextColumn);
            e.Property(n => n.CreatedAt).HasColumnName("created_at");
        });
        modelBuilder.Entity<Sample.Domain.Team>(e =>
        {
            e.ToTable(Sample.Adapters.SampleDbContext.TeamsTable);
            e.HasKey(t => t.Id);
            e.Property(t => t.Id).HasColumnName("id").HasConversion(id => id.Value, value => new Sample.Domain.TeamId(value));
            e.Property(t => t.Tenant).HasColumnName("tenant");
            e.Property(t => t.Name).HasColumnName("name");
            e.HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired();
        });
        modelBuilder.Entity<Sample.Domain.Member>(e =>
        {
            e.ToTable(Sample.Adapters.SampleDbContext.MembersTable);
            e.HasKey(m => m.Id);
            e.Property(m => m.Id).HasColumnName("id");
            e.Property(m => m.TeamId).HasColumnName("team_id").HasConversion(id => id.Value, value => new Sample.Domain.TeamId(value));
            e.Property(m => m.Tenant).HasColumnName("tenant");
            e.Property(m => m.Email).HasColumnName("email");
            e.Property(m => m.Lead).HasColumnName("lead");
            e.ComplexProperty(m => m.Standing, s => s.Property(x => x.Rank).HasColumnName("rank"));
            e.HasIndex(m => new { m.TeamId, m.Email }).IsUnique();
        });
        modelBuilder.Entity<SignOnRow>(e =>
        {
            e.ToTable(Table);
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).HasColumnName("id").HasConversion(id => id.Value, value => new SignOnRowId(value)).ValueGeneratedNever();
            e.Property(r => r.Tenant).HasColumnName("tenant");
            e.Property(r => r.Client).HasColumnName("client");
        });
    }
}

/// <summary>The providers, as the handler reaches them: an interface, so no other test's host gets this context.</summary>
internal interface ISignOnRows
{
    Task<SignOnRow?> FindAsync(Guid id, CancellationToken ct);

    void Add(SignOnRow row);
}

internal sealed class EfSignOnRows(SignOnDb db) : ISignOnRows
{
    public Task<SignOnRow?> FindAsync(Guid id, CancellationToken ct) => db.Set<SignOnRow>().SingleOrDefaultAsync(r => r.Id == new SignOnRowId(id), ct);

    public void Add(SignOnRow row) => db.Add(row);
}

/// <summary>A tenant enters its provider's client secret, for the issuer it's for: in the scope the provider's scheme is read in, unless told another.</summary>
[Operation("identity.sign_on_client", "sign-in", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record KeepSignOnClient(Guid Id, string Issuer, [property: Secret] string Secret, string? Tenant = null) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant ?? "sso:" + Id.ToString("D");
}

internal sealed class KeepSignOnClientHandler(ISignOnRows rows) : IOperationHandler<KeepSignOnClient, Unit>
{
    public async Task<Result<Unit>> HandleAsync(KeepSignOnClient operation, OperationContext context, CancellationToken ct)
    {
        if (await rows.FindAsync(operation.Id, ct) is not { } row)
        {
            row = SignOnRow.Add(operation.Id, context.Scope.Key!);
            rows.Add(row);
        }
        row.Enter(new SignOnClient(operation.Issuer, operation.Secret));
        return Unit.Value;
    }
}

/// <summary>
/// A provider read whose scope comes out another tenant's when it's taken a second time: once its handler has answered,
/// the next evaluation of its key is someone else's. A tenant's provider row could compute its scope as changeably.
/// </summary>
[Operation("identity.drifting_scheme", "sign-in", Internal = true)]
public sealed record ReadDriftingScheme(string Name) : IOperation<SuppliedProvider?>, IScopedOperation
{
    string IScopedOperation.ScopeKey => DriftingSchemes.Answered.TryRemove(Name, out _) ? "sso:someone-else" : "sso:" + Name;
}

public static class DriftingSchemes
{
    public static readonly ConcurrentDictionary<string, bool> Answered = new();
}

internal sealed class ReadDriftingSchemeHandler : IOperationHandler<ReadDriftingScheme, SuppliedProvider?>
{
    public Task<Result<SuppliedProvider?>> HandleAsync(ReadDriftingScheme operation, OperationContext context, CancellationToken ct)
    {
        DriftingSchemes.Answered[operation.Name] = true;
        return Task.FromResult<Result<SuppliedProvider?>>(SuppliedSchemes.Answers.GetValueOrDefault(operation.Name));
    }
}
