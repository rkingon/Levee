using System.Security.Cryptography;
using Examples.Adapters;
using Examples.Composition;
using Examples.Host;
using Levee;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Identity;
using Levee.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;

[assembly: AssemblyFixture(typeof(Examples.Tests.PipelineFixture))]

namespace Examples.Tests;

// begin-snippet: pipeline-fixture
public sealed class PipelineFixture : IAsyncLifetime
{
    /// <summary>
    /// The classes whose work reaches past their own tenant, run one at a time: one that queues answers on a wire this
    /// fixture shares (its jobs' sends take them in turn), or that runs over every tenant. The rest run in parallel.
    /// </summary>
    public const string Shared = "Shared";

    private readonly WebApplicationFactory<Entry> _app = new();

    // Where the warehouse drain writes: the fixture composes the drains' role with the events module, so the Host drains.
    private readonly DirectoryInfo _events = Directory.CreateTempSubdirectory("examples-events");
    private LeveePostgres? _postgres;

    public WebApplicationFactory<Entry> Host { get; private set; } = null!;

    /// <summary>The secret of the web's client the Tool registered, as the deployment's secrets would hold it.</summary>
    public string PortalSecret { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    /// <summary>The owner's connection: what the database holds, past row-level security.</summary>
    public string Owner => _postgres!.Owner;

    /// <summary>The app's role, as the Host connects: held to the scope each transaction sets.</summary>
    public string App => _postgres!.App;

    /// <summary>The billed vendor sends recorded in <paramref name="scope"/>, read as the app's role, held to that scope.</summary>
    public Task<IReadOnlyList<BilledSend>> BilledSendsAsync(string scope) => _postgres!.BilledSendsAsync(scope, TestContext.Current.CancellationToken);

    /// <summary>
    /// The mail vendor's wire, faked in this Host: the one that works the queue, so a job's or a process's mail reaches it,
    /// where a Host of a test's own would leave the queue to this one and its real vendor.
    /// </summary>
    public VendorWire Mail { get; private set; } = null!;

    /// <summary>Acme Texts' wire, faked: the sign-in codes texted to a phone, read by the funnel's test.</summary>
    public VendorWire Texts { get; private set; } = null!;

    /// <summary>Acme Verify's wire, faked: the codes it makes and checks.</summary>
    public VendorWire Verify { get; private set; } = null!;

    /// <summary>Tenants' endpoints' wire, faked, and what their hosts resolve to, as each send's connection would vet it.</summary>
    public VendorWire Webhooks { get; private set; } = null!;

    public EndpointResolver Endpoints { get; private set; } = null!;

    /// <summary>The endpoints Levee's webhooks send a tenant's events to, faked: its job runs on this Host's queue.</summary>
    public VendorWire Outbound { get; private set; } = null!;

    /// <summary>Acme Drive's API and its token endpoint, faked apart: a member's consent is exchanged at one, sent with at the other.</summary>
    public VendorWire Drive { get; private set; } = null!;

    public VendorWire DriveTokens { get; private set; } = null!;

    /// <summary>The agents' Acme Drive and its token endpoint, faked apart: an owner's consent for an agent is exchanged at one, read at the other.</summary>
    public VendorWire AgentDrive { get; private set; } = null!;

    public VendorWire AgentDriveTokens { get; private set; } = null!;

    /// <summary>The billing platform's operations and its token endpoint, faked apart.</summary>
    public VendorWire Billing { get; private set; } = null!;

    public VendorWire BillingTokens { get; private set; } = null!;

    /// <summary>Acme Pay's wire: a deleted account's saved cards removed there.</summary>
    public VendorWire Payments { get; private set; } = null!;

    /// <summary>Acme's chat gateway, faked on loopback: the socket adapter connects to it as its setting names it, and a test plays Acme there.</summary>
    public VendorSocket Chat { get; private set; } = null!;

    /// <summary>The grant store, failed on demand for the sends of a test's own tenant.</summary>
    public GrantStoreFaults GrantStore { get; private set; } = null!;

    /// <summary>A job's run held as it's about to run, for one operation in a test's own tenant, until the test releases it.</summary>
    public JobBarrier Jobs { get; private set; } = null!;

    /// <summary>Every observed product event the Host built (an adapter's usage, a vendor's attempt), whatever the app's drain takes.</summary>
    public ObservedEventCapture Observed { get; private set; } = null!;

    /// <summary>The database as the app's deploy makes it: its migrations, run as the owner.</summary>
    internal static LeveePostgresOptions Migrated { get; } = new()
    {
        // This app's first migration adds Levee's schema (migrationBuilder.AddLeveeSchema()).
        LeveeSchema = false,
        Migrate = async (owner, ct) =>
        {
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(owner).Options);
            await db.Database.MigrateAsync(ct);
        },
        // The modules of Levee's own it composes, installed after the migrations as its Tool installs them.
        Modules = LeveeComposition.Modules,
        // The drains the app declares, read from its registration as its Tool reads them, its drain's login named as a
        // deployment's settings name it: each made a role and granted, its login in the settings the Host is given.
        Plan = Declared(new() { ["Postgres:Logins:drain:Username"] = "drain" }),
    };

    private static LeveeOwnerPlan Declared(Dictionary<string, string?> settings)
    {
        var registered = new ServiceCollection();
        registered.AddExamples(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), new HostingEnvironment { EnvironmentName = "Development" });
        return LeveeOwnerPlan.Of(registered);
    }

    public async ValueTask InitializeAsync()
    {
        // The Host works Oxbow's queue, so it doesn't start without Oxbow's tables. LEVEE_POSTGRES_IMAGE is Levee's CI
        // naming each Postgres it supports; an app's fixture leaves the image to <LeveeDevPostgresImage>.
        _postgres = await LeveePostgres.StartAsync(Migrated with
        {
            Jobs = true,
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? Migrated.Image,
        }, TestContext.Current.CancellationToken);
        // Sign-in's store, as the Tool sets it up every deploy: its role, its tables, its grants.
        await using (var owner = NpgsqlDataSource.Create(_postgres.Owner))
        {
            await using (var role = owner.CreateCommand($"{LeveeSchema.Roles("identity")}\nalter role identity password 'identity';"))
            {
                await role.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }
            await LeveeIdentitySetup.MigrateAsync(owner, TestContext.Current.CancellationToken);
            await using (var grants = owner.CreateCommand(LeveeIdentitySetup.Grants("identity")))
            {
                await grants.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }
            // The Tool's whole deploy, its web's client registered, before the Host starts: run once a test is writing, its
            // locks would be taken under that test's writes.
            await Examples.Tool.OwnerWork.RunAsync(owner, "app", "jobs", "identity", ["drain"],
                new Examples.Tool.WebClient("portal", PortalSecret, new Uri("https://web.test/signin-oidc"), new Uri("https://web.test/signout-callback-oidc")),
                null, [], TestContext.Current.CancellationToken);
        }
        // Listening before the Host is built, so the adapter's setting names where it is.
        Chat = await VendorSocket.StartAsync(TestContext.Current.CancellationToken);
        Host = _app.WithWebHostBuilder(host =>
        {
            host.UseSetting("AcmeChat:Gateway", Chat.Url.ToString());
            // The vendor's mail, whose wire the tests read, whatever a developer's environment chooses.
            host.UseSetting("Providers:Mail", "acme");
            host.UseSetting("Postgres:Logins:identity:Username", "identity").UseSetting("Postgres:Logins:identity:Password", "identity");
            // The database's settings, as a deployment's environment sets them: verified TLS, against the container's own CA.
            foreach (var (key, value) in _postgres.Settings)
            {
                host.UseSetting(key, value);
            }
            host.UseSetting("Events:Directory", _events.FullName);
            // A secret no committed file holds: the test sets it as a deployment's environment does.
            host.UseSetting("AcmePay:Key", "test-key").UseSetting("AcmeMail:Key", "test-mail-key").UseSetting("AcmeTexts:Key", "test-texts-key").UseSetting("AcmeVerify:Key", "test-verify-key").UseSetting("AcmeLedger:ClientSecret", "test-secret").UseSetting("AcmeDrive:ClientSecret", "test-secret").UseSetting("AcmeAgentDrive:ClientSecret", "test-secret").UseSetting("Billing:ClientSecret", "test-secret");
            // A test sees a failure as a client does, internal and a trace to quote: what threw is in the Host's logs,
            // written here to the output of the test whose call logged it.
            host.ConfigureLogging(logs => logs.AddProvider(new TestOutputLogs(line => TestContext.Current.TestOutputHelper?.WriteLine(line))));
            host.ConfigureTestServices(services =>
            {
                // This project's own operations, on top of the Host's catalog: what a test proves and the app never sends.
                services.AddLeveeTestOperations();
                Mail = services.AddLeveeVendorWire("acme_mail");
                Texts = services.AddLeveeVendorWire("acme_texts");
                Verify = services.AddLeveeVendorWire("acme_verify");
                Webhooks = services.AddLeveeVendorWire("tenant_webhooks");
                Outbound = services.AddLeveeVendorWire("levee_webhooks");
                Drive = services.AddLeveeVendorWire("acme_drive");
                DriveTokens = services.AddLeveeVendorWire("acme_drive_authorization_code");
                AgentDrive = services.AddLeveeVendorWire("acme_agent_drive");
                AgentDriveTokens = services.AddLeveeVendorWire("acme_agent_drive_authorization_code");
                Billing = services.AddLeveeVendorWire("billing");
                BillingTokens = services.AddLeveeVendorWire("billing_client_credentials");
                Payments = services.AddLeveeVendorWire("acme_pay");
                services.AddLeveeVendorSocket(Chat);
                Endpoints = services.AddLeveeEndpointResolver();
                GrantStore = services.AddLeveeGrantStoreFaults();
                Jobs = services.AddLeveeJobBarrier();
                Observed = services.AddLeveeObservedEvents();
                // The worker's queues besides the Host's own, so an estimate's recompute a test starts runs here too.
                services.Configure<OxbowOptions>(o => o.WorkEstimates());
            });
        });
        // A handler failing with a code its operation doesn't declare fails its test, where production only logs it.
        // Set on the options Composition registered, since its AddLeveeOperations takes none a test can reach.
        Host.Services.GetRequiredService<LeveeOptions>().RefuseUndeclaredErrors = true;
    }

    public async ValueTask DisposeAsync()
    {
        // Host with it: a factory disposes the ones it made.
        await _app.DisposeAsync();
        if (_postgres is not null)
        {
            await _postgres.DisposeAsync();
        }
        _events.Delete(recursive: true);
    }
}

// end-snippet
