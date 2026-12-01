using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// Verified TLS to the database outside Development: every data source Levee is handed, refused at a Host's start in one
/// message; LeveeDataSource.Create, the one shape that makes one from settings; the owner's connection; and the connection
/// beside an operation's, which carries the data source's TLS callbacks.
/// </summary>
public sealed class DatabaseTlsTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string With(string connectionString, SslMode mode, string? root = null) =>
        new NpgsqlConnectionStringBuilder(connectionString) { SslMode = mode, RootCertificate = root }.ConnectionString;

    private IHost Composed(string environment, string app, string? jobs = null, string? drain = null, Logs? logs = null,
        Func<IServiceProvider, NpgsqlDataSource>? appSource = null)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment });
        // Development validates every registration as it builds, which this assembly's test handlers don't all hold to.
        builder.ConfigureContainer(new Microsoft.Extensions.DependencyInjection.DefaultServiceProviderFactory(new ServiceProviderOptions()));
        builder.Configuration["Sample:BannedWords"] = "none";
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }
        builder.Services.AddSingleton(appSource ?? (_ => NpgsqlDataSource.Create(app)));
        builder.Services.AddDbContext<SampleDbContext>((provider, options) => options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        // The fixture's database has Oxbow's tables, which a Host that doesn't register Oxbow refuses.
        var oxbow = builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(jobs ?? postgres.Jobs)).AddLeveeJobs();
        if (drain is not null)
        {
            oxbow.AddLeveeEvents("warehouse", EventsFrom.Now, _ => new RecordingDrain(), o => o.ConnectionString = drain);
        }
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    /// <summary>The settings LeveeDataSource.Create reads, for the fixture's server, its CA, and the app's login.</summary>
    private IConfiguration Settings(params (string Key, string? Value)[] more)
    {
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner);
        var settings = new Dictionary<string, string?>
        {
            ["Postgres:Host"] = owner.Host,
            ["Postgres:Port"] = owner.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Postgres:Database"] = owner.Database,
            ["Postgres:RootCertificate"] = postgres.RootCertificate,
            ["Postgres:Logins:app:Username"] = "app",
            ["Postgres:Logins:app:Password"] = "app",
        };
        foreach (var (key, value) in more)
        {
            settings[key] = value;
        }
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    private static Microsoft.Extensions.Hosting.Internal.HostingEnvironment Environment(string name) => new() { EnvironmentName = name };

    [Fact]
    public async Task A_Host_outside_Development_refuses_every_unverified_data_source_in_one_message_before_anything_connects()
    {
        using var host = Composed(Environments.Production, With(postgres.App, SslMode.Prefer), With(postgres.Jobs, SslMode.Require), With(postgres.Drain, SslMode.Disable));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.StartsWith("Outside Development every connection to the database is verified TLS, and these aren't", refused.Message, StringComparison.Ordinal);
        Assert.Contains("\n  SampleDbContext, the app's role: SSL Mode=Prefer, which encrypts, if the server offers it, but never verifies who answered", refused.Message, StringComparison.Ordinal);
        Assert.Contains("\n  Oxbow's data source, the jobs role's: SSL Mode=Require", refused.Message, StringComparison.Ordinal);
        Assert.Contains("\n  the drain warehouse's data source: SSL Mode=Disable, which sends everything in the clear", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Each is refused before anything connects. Fix: build each with LeveeDataSource.Create(configuration, environment, \"<YourLogin>\")", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>VerifyCA checks the CA, never that the certificate is this server's: RDS's bundle signs every instance in the region.</summary>
    [Fact]
    public async Task VerifyCA_is_refused_with_why()
    {
        using var host = Composed(Environments.Staging, With(postgres.App, SslMode.VerifyCA, postgres.RootCertificate));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("SampleDbContext, the app's role: SSL Mode=VerifyCA, which takes any certificate its CA signed", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Development_alone_connects_unverified()
    {
        using var host = Composed(Environments.Development, With(postgres.App, SslMode.Prefer), With(postgres.Jobs, SslMode.Prefer));

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_Host_on_verified_TLS_starts_and_runs_its_operations()
    {
        using var host = Composed(Environments.Production, postgres.App, postgres.Jobs, postgres.Drain);

        await host.StartAsync(Ct);
        var created = await host.Services.GetRequiredService<Dispatcher>().SendAsync(
            new Sample.Contracts.CreateNote(Guid.CreateVersion7(), "tls", "verified"), new Member("ada@tls", "tls"), Ct);
        await host.StopAsync(Ct);

        Assert.True(created.IsSuccess, created.Error?.Message);
    }

    [Fact]
    public async Task A_root_certificate_that_cant_be_read_is_refused_by_its_path()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"levee-{Guid.CreateVersion7():N}", "global-bundle.pem");
        using var host = Composed(Environments.Production, With(postgres.App, SslMode.VerifyFull, missing));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains($"SampleDbContext, the app's role: its Root Certificate {missing} can't be read", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// No Root Certificate named, the OS's trust store is what the server's certificate is verified against: RDS's CA isn't in
    /// it, nor is this container's, so the handshake fails as the Host starts, saying which root to name.
    /// </summary>
    [Fact]
    public async Task A_server_certificate_its_root_doesnt_sign_is_refused_at_start_naming_what_it_was_checked_against()
    {
        using var other = PostgresTls.Make();
        foreach (var (root, against) in new[] { ((string?)null, "the OS's trust store (no Root Certificate is named)"), (other.RootCertificate, $"the Root Certificate {other.RootCertificate}") })
        {
            using var host = Composed(Environments.Production, With(postgres.App, SslMode.VerifyFull, root));

            var refused = await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync(Ct));

            Assert.StartsWith($"SampleDbContext couldn't verify the database server's certificate against {against}, so the Host doesn't start", refused.Message, StringComparison.Ordinal);
            Assert.Contains("Fix: set Postgres:RootCertificate (Postgres__RootCertificate) to the path of the CA", refused.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task LeveeDataSource_makes_a_verified_data_source_from_the_settings_and_a_Host_on_it_starts()
    {
        await using var source = LeveeDataSource.Create(Settings(), Environment(Environments.Production), "app");
        var made = new NpgsqlConnectionStringBuilder(source.ConnectionString);
        using var host = Composed(Environments.Production, "", appSource: _ => LeveeDataSource.Create(Settings(), Environment(Environments.Production), "app"));

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);

        Assert.Equal((SslMode.VerifyFull, postgres.RootCertificate, GssEncryptionMode.Disable, "app"), (made.SslMode, made.RootCertificate, made.GssEncryptionMode, made.Username));
        await using var connection = await source.OpenConnectionAsync(Ct);
        Assert.Equal("on", (await new NpgsqlCommand("select case when ssl then 'on' else 'off' end from pg_stat_ssl where pid = pg_backend_pid()", connection).ExecuteScalarAsync(Ct))?.ToString());
    }

    [Fact]
    public void LeveeDataSource_names_every_setting_it_lacks_at_once_and_never_a_password()
    {
        var empty = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Postgres:Port"] = "postgres", ["Postgres:Logins:jobs:Password"] = "hunter2" }).Build();

        var refused = Assert.Throws<InvalidOperationException>(() => LeveeDataSource.Create(empty, Environment(Environments.Production), "jobs"));

        Assert.StartsWith("The database's settings for the login jobs aren't what LeveeDataSource.Create needs:\n"
            + "  Postgres:Host (Postgres__Host): unset\n"
            + "  Postgres:Database (Postgres__Database): unset\n"
            + "  Postgres:Logins:jobs:Username (Postgres__Logins__jobs__Username): unset\n"
            + "  Postgres:Port (Postgres__Port): 'postgres' isn't a port", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A Host whose settings are missing doesn't start, naming each, as the data source is first made.</summary>
    [Fact]
    public async Task A_Host_whose_database_settings_are_missing_refuses_to_start_naming_each()
    {
        var empty = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Postgres:Logins:app:Username"] = "app" }).Build();
        using var host = Composed(Environments.Production, "", appSource: _ => LeveeDataSource.Create(empty, Environment(Environments.Production), "app"));

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync(Ct));

        Assert.Contains("The database's settings for the login app aren't what LeveeDataSource.Create needs:\n  Postgres:Host (Postgres__Host): unset\n"
            + "  Postgres:Database (Postgres__Database): unset", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Development_defaults_to_Prefer_and_takes_a_weaker_mode_it_names()
    {
        using var preferred = LeveeDataSource.Create(Settings(), Environment(Environments.Development), "app");
        using var disabled = LeveeDataSource.Create(Settings(("Postgres:SslMode", "disable")), Environment(Environments.Development), "app");

        Assert.Equal(SslMode.Prefer, new NpgsqlConnectionStringBuilder(preferred.ConnectionString).SslMode);
        Assert.Equal(SslMode.Disable, new NpgsqlConnectionStringBuilder(disabled.ConnectionString).SslMode);
    }

    [Fact]
    public async Task A_weaker_mode_the_settings_name_outside_Development_is_refused_at_the_Hosts_start()
    {
        using var host = Composed(Environments.Production, "",
            appSource: _ => LeveeDataSource.Create(Settings(("Postgres:SslMode", "Require")), Environment(Environments.Production), "app"));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("SampleDbContext, the app's role: SSL Mode=Require", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A proxy beside the process verifies the server: the data source says so, and the Host says it every start.</summary>
    [Fact]
    public async Task A_data_source_verified_elsewhere_starts_unverified_and_says_why_every_start()
    {
        var logs = new Logs();
        using var host = Composed(Environments.Production, "", logs: logs, appSource: _ => LeveeDataSource.Create(Settings(("Postgres:SslMode", "Disable")),
            Environment(Environments.Production), "app", o => o.VerifiedElsewhere = "the Cloud SQL Auth Proxy beside the process verifies the server"));

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);

        Assert.Contains(logs.Entries, e => e.Message == "SampleDbContext, the app's role connects to the database without verified TLS (SSL Mode=Disable, which sends "
            + "everything in the clear): it's verified elsewhere, its data source says: the Cloud SQL Auth Proxy beside the process verifies the server");
    }

    [Fact]
    public void Verified_elsewhere_says_what_verifies_it()
    {
        var refused = Assert.Throws<ArgumentException>(() => LeveeDataSource.Create(Settings(), Environment(Environments.Production), "app", o => o.VerifiedElsewhere = " "));

        Assert.StartsWith("The app login's data source is VerifiedElsewhere, but says nothing of what verifies it.", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The settings' SSL Mode is the floor: a builder callback that weakens it is held as the settings would be.</summary>
    [Fact]
    public async Task A_builder_callback_that_weakens_the_mode_is_refused_too()
    {
        using var host = Composed(Environments.Production, "", appSource: _ => LeveeDataSource.Create(Settings(), Environment(Environments.Production), "app",
            o => o.Builder = b => b.ConnectionStringBuilder.SslMode = SslMode.Prefer));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("SampleDbContext, the app's role: SSL Mode=Prefer", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The owner's is the most privileged connection there is: one no LeveeDataSource made is held to verified TLS here.</summary>
    [Fact]
    public async Task The_owners_transaction_across_scopes_is_refused_unverified_unless_LeveeDataSource_made_it()
    {
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner);
        await using (var unverified = new NpgsqlConnection(With(postgres.Owner, SslMode.Prefer)))
        {
            await unverified.OpenAsync(Ct);
            await using var tx = await unverified.BeginTransactionAsync(Ct);

            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => LeveeOwner.AcrossScopesAsync(tx, Ct));

            Assert.StartsWith("LeveeOwner.AcrossScopesAsync was handed a transaction whose connection isn't verified TLS (SSL Mode=Prefer", refused.Message, StringComparison.Ordinal);
        }
        // Development's, which the Tool's host judged as it made it: held to who owns the schema, as before.
        await using var made = LeveeDataSource.Create(Settings(("Postgres:Logins:owner:Username", owner.Username), ("Postgres:Logins:owner:Password", owner.Password)),
            Environment(Environments.Development), "owner");
        await using var connection = await made.OpenConnectionAsync(Ct);
        await using var seed = await connection.BeginTransactionAsync(Ct);
        await LeveeOwner.AcrossScopesAsync(seed, Ct);
    }

    /// <summary>
    /// A data source verifying the server with a root certificate callback, its settings naming no root: the connection beside
    /// an operation's (a billed send's record) is a pool of its own, built the same way, so it verifies the server the same way.
    /// A clone of the connection, what it was, keeps no root certificate callback, and its handshake failed.
    /// </summary>
    [Fact]
    public async Task The_connection_beside_an_operations_verifies_the_server_with_the_data_sources_root_certificate_callback()
    {
        var root = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(postgres.RootCertificate);
        await using var source = LeveeDataSource.Create(Settings(("Postgres:RootCertificate", null)), Environment(Environments.Production), "app",
            o => o.Builder = b => b.UseRootCertificateCallback(() => root));
        await using var db = new SampleDbContext(new DbContextOptionsBuilder<SampleDbContext>().UseNpgsql(source).Options);

        await using var beside = await PostgresUnitOfWork.BesideConnectionAsync((NpgsqlConnection)db.Database.GetDbConnection(), Ct);
        await beside.OpenAsync(Ct);

        await using var ssl = new NpgsqlCommand("select ssl from pg_stat_ssl where pid = pg_backend_pid()", beside);
        Assert.Equal(true, await ssl.ExecuteScalarAsync(Ct));
        Assert.Equal((false, "levee:beside"), (new NpgsqlConnectionStringBuilder(beside.ConnectionString).Enlist, new NpgsqlConnectionStringBuilder(beside.ConnectionString).ApplicationName));
    }
}
