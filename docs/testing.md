# Testing

## Levee decides

An operation is tested the way it runs: sent through the dispatcher of the Host's own composition, on Postgres as
production has it, as the app's least-privilege role. What the pipeline guarantees (authorization, the scope's
row-level security, the audit, the commit) lives in that composition and that database, so a test that fakes either
proves none of it.

## You write

`dotnet levee new` scaffolds the fixture every pipeline test shares, `tests/<Name>.PipelineTests/PipelineFixture.cs`, in the
pipeline project ([three test projects](#three-test-projects)): the Host's
own composition (`WebApplicationFactory<Entry>`) on `LeveePostgres`, migrated as the owner, connected as the app's role.
This is the scaffold's, with the owner's connection kept for assertions and, for a Host on Levee.Identity, sign-in's store
set up (`LeveeIdentitySetup`, from `using Levee.Identity;`):

<!-- snippet: pipeline-fixture -->
```csharp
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

```
<!-- end-snippet -->

The fixture sets what a deployment's environment would, since no committed file holds it: the database's settings
(`_postgres.Settings`), each secret an adapter's settings ask for, and what each external sign-in scheme's handler asks for
(`Google:ClientId` and `Google:ClientSecret` for `.AddGoogle(...)`). The Host runs as Development but not under
`dotnet levee dev`, so no dev provider stands in for the scheme, and its handler checks its options as each request
reaches it: Google's with either left empty answers every request 500, a route that never signs anyone in among them. A
placeholder is enough, since nothing reaches the provider unless a test follows its challenge:
`host.UseSetting("Google:ClientId", "test-client").UseSetting("Google:ClientSecret", "test-secret")`.

A test class takes the fixture by its constructor, makes a principal in a tenant of its own, and sends operations as it. The docs' app holds
its `Member` to one tenant by its token (`new Member("ada", tenant)`), and its policy refuses another tenant's
`access.denied`; the scaffold's member is a person alone (`new Member("ada")`), made a member of a tenant by the fixture
(`await pipeline.MemberAsync(tenant, "ada")`), and refused a tenant it isn't one of `scope.member` before any policy is
asked ([the access policy's own tests](#the-access-policys-own-tests)):

<!-- snippet: pipeline-test -->
```csharp
public sealed class CreateNoteTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    [Fact]
    public async Task A_member_writes_a_note_in_their_own_tenant()
    {
        var ada = NewMember();

        var created = await Dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "Hello"), ada, Ct);

        Assert.True(created.IsSuccess, created.Error?.Message);
        Assert.Equal("Hello", created.Value.Text);
    }

    [Fact]
    public async Task A_member_is_refused_another_tenant()
    {
        var ada = NewMember();

        var created = await Dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), $"globex-{Guid.NewGuid():N}", "Hello"), ada, Ct);

        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (created.Error!.Kind, created.Error.Code));
    }

    [Fact]
    public async Task A_note_too_long_is_refused_and_nothing_is_written()
    {
        var ada = NewMember();

        var created = await Dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, new string('x', 2001)), ada, Ct);

        Outcomes.Failed(created, ErrorKind.Validation, "notes.too_long");
        Assert.Equal(0L, await NotesIn(ada.Tenant));
    }

    // As the owner: what's there, whatever row-level security would show a caller.
    private async Task<long> NotesIn(string tenant)
    {
        await using var owner = new NpgsqlConnection(pipeline.Owner);
        await owner.OpenAsync(Ct);
        await using var count = new NpgsqlCommand("select count(*) from notes where \"Tenant\" = $1", owner) { Parameters = { new() { Value = tenant } } };
        return (long)(await count.ExecuteScalarAsync(Ct))!;
    }
}
```
<!-- end-snippet -->

A test's own operation (a write the app never makes, declared to prove what refuses it) is declared in the pipeline project,
its `[Operation]` and handler as the app's are. The fixture adds it on top of the Host's catalog with the generated
`services.AddLeveeTestOperations()` (`using Levee.Generated;`) in `ConfigureTestServices`, as above: it's generated for a
pipeline project over an app with a Composition project, once it declares operations of its own. The Host's
catalog (`dotnet levee catalog`) is the Host's alone and never lists one:

<!-- snippet: test-operation -->
```csharp
// A write the app never makes, declared by this test project alone so the database's refusal of it is proved through the
// pipeline.
[Operation("test.notes.write_elsewhere", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record WriteNoteElsewhere(string Tenant, string Elsewhere) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class WriteNoteElsewhereHandler(AppDbContext db) : IOperationHandler<WriteNoteElsewhere, int>
{
    public async Task<Result<int>> HandleAsync(WriteNoteElsewhere operation, OperationContext context, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync(
            $"insert into notes (\"Id\", \"Tenant\", \"Text\", \"CreatedAt\") values ({Guid.CreateVersion7()}, {operation.Elsewhere}, 'x', now())", ct);
}

public sealed class WriteElsewhereTests(PipelineFixture pipeline)
{
    [Fact]
    public async Task The_database_refuses_a_row_written_into_another_tenant()
    {
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");

        var written = await pipeline.Host.Services.GetRequiredService<Dispatcher>()
            .SendAsync(new WriteNoteElsewhere(ada.Tenant, $"globex-{Guid.NewGuid():N}"), ada, TestContext.Current.CancellationToken);

        Outcomes.Failed(written, ErrorKind.Forbidden, LeveeErrors.ScopeViolation);
    }
}
```
<!-- end-snippet -->

**Held:** the app's role owns nothing and doesn't bypass row-level security, and a Host given the owner's connection
doesn't start ([the runtime role](postgres.md#the-runtime-role)); `LeveePostgres.StartAsync` refuses options that can't
make the database production has ([run-time checks](reference/run-time-checks.md#testing)); each declared outcome no
test asserts fails the build ([LEVEE127](rules.md#levee127-what-the-catalog-declares-a-test-asserts)), the test
project's, which `dotnet levee dev` leaves out of its build ([developing locally](dev.md#you-write)). **You decide:**
the vendors' wires the fixture fakes, the tenants and principals each test sends as, and what it asserts beyond the
codes.

## Three test projects

A test goes in the project for what it needs, and each project's role holds it there in the build:

| Project | Role | Holds | Runs |
| --- | --- | --- | --- |
| `tests/<Name>.UnitTests` | `UnitTest` | Pure code: the domain's rules, a handler's logic, a contract's shape. No container, database, Host or browser ([LEVEE193](rules.md#levee193-a-unit-test-reaches-no-database-container-host-or-browser)). | Before every commit. |
| `tests/<Name>.PipelineTests` | `PipelineTest` | Operations sent through the `Dispatcher` of the Host's own composition, on Postgres as the app's role, on the `PipelineFixture`; held to what the catalog declares ([LEVEE127](rules.md#levee127-what-the-catalog-declares-a-test-asserts)). No browser ([LEVEE194](rules.md#levee194-a-pipeline-test-drives-no-browser)). | In CI. |
| `tests/<Name>.BrowserTests` | `BrowserTest` | A web's pages: through `WebApplicationFactory` against the platform stubbed on the wire, and in Chromium with Playwright. | In CI, a job of its own. |

`dotnet levee new` scaffolds the unit and pipeline projects, and the browser project with the app's first web
(`--web`, or `dotnet levee generate web` later, which writes each web's tests there):

```sh
dotnet levee new Acme.Billing --web Portal   # tests/Acme.Billing.UnitTests, .PipelineTests and .BrowserTests
```
 A fake several unit tests share
(a clock, a port's in-memory stand-in) goes in a TestSupport project, which a unit test may reference while it carries
none of what LEVEE193 refuses. Faking the database (EF Core's in-memory provider, SQLite) is refused on purpose: neither
runs row-level security, so a test that passes on one proves nothing about isolation; anything touching persistence is
the pipeline project's.

A pre-commit hook runs the unit tests alone, in seconds, `.githooks/pre-commit` (once a clone runs
`git config core.hooksPath .githooks`):

```sh
#!/bin/sh
exec dotnet test tests/<Name>.UnitTests
```

and CI runs the pipeline and browser tests as jobs of their own, the browser's with Chromium installed and required:

```yaml
jobs:
  pipeline:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with:
          dotnet-version: 10.0.x
      - run: dotnet tool restore
      - run: dotnet test tests/<Name>.PipelineTests
  browser:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with:
          dotnet-version: 10.0.x
      - run: dotnet build tests/<Name>.BrowserTests
      - run: pwsh tests/<Name>.BrowserTests/bin/Debug/net10.0/playwright.ps1 install --with-deps chromium
      - run: dotnet test tests/<Name>.BrowserTests --no-build
        env:
          LEVEE_BROWSERS: required
```

A browser test skips where Chromium isn't installed, saying how to install it, and fails instead under
`LEVEE_BROWSERS=required`, so CI never passes one it didn't run.

**Held:** a unit test reaching a database, a container, a Host or a browser fails the build
([LEVEE193](rules.md#levee193-a-unit-test-reaches-no-database-container-host-or-browser)), and so does a pipeline test
driving a browser ([LEVEE194](rules.md#levee194-a-pipeline-test-drives-no-browser)) or a declared code no pipeline test
asserts ([LEVEE127](rules.md#levee127-what-the-catalog-declares-a-test-asserts)); a browser test under
`LEVEE_BROWSERS=required` fails where it would skip. **You decide:** which project a test is in, by what it needs, and
when each runs: the hook and CI's jobs are the scaffold's, and the app's to change.

## One Host, a tenant per test

The fixture is the run's (an assembly fixture, `[assembly: AssemblyFixture(typeof(PipelineFixture))]`): a run starts one
container and one Host, not one per class, and the classes run in parallel. Tests don't clean up after each other; each keeps to a tenant no other test names (`acme-{Guid}`), and row-level security keeps every other
test's rows out of what it reads, as it keeps one customer's out of another's. A test that needs an empty platform (a
platform operation over every tenant) asserts on its own tenants' rows, never on a count of all of them.

`Entry` is a type of the Host's own (`public sealed class Entry;`), not `Program`: every web Host's top-level `Program`
is public and unnamespaced, so a test project that references two Hosts can't name either's.

## Through the dispatcher, as a principal

`Dispatcher.SendAsync(operation, principal, ct)` is the whole pipeline: the access policy, admission, the scope, the
unit of work, the handler, the audit and the commit. The test constructs the principal (`Member` above, public in the
Host for that) and sends as it: how a request becomes a principal is the Host's authentication, not the operation's.
HTTP and MCP are projections of the catalog with no logic of their own, so an operation's test needs neither.

An invitation's acceptance (`Joins = Join.Invited`) is matched against the person's verified addresses, which are the
provider's; a pipeline test of it gives each person theirs, in place of the provider's, with Levee.Testing's book:

<!-- snippet: verified-address-book -->
```csharp
var addresses = services.AddLeveeVerifiedAddressBook(); // in place of the provider's
addresses.Verify(subject, "bo@example.test");          // an AcceptInvitation sent as them is matched against it
addresses.Vouch(subject, "bo@work.example");           // a trusted provider's word, which another may share
```
<!-- end-snippet -->

`Verify` holds an address confirmed on the person's account, as a code confirms one; `Vouch` holds one a provider the app
trusts vouches for, which another person may be vouched for too. An operation reading its caller's addresses
(`ICallerAddresses`) reads them from the book, each saying which.

The book stands in for every `IVerifiedAddresses` the Host composes, the provider's removed, so on a Host on Levee.Identity
it's also what sign-in matches the platform's staff grants and invitations against: a person signed in through the
provider matches only what the book holds for them. A fixture whose tests sign people in through the provider, to prove a
staff grant matches someone as they sign in, leaves the book out, as the fixture above does, and each person is matched by
what the provider confirmed. A suite that needs both composes two fixtures, each `Shared`
([Several fixtures, one server](#several-fixtures-one-server)). The app's own part of staff, its sign-in decision, is
tested as any operation is: sent as sign-in sends it, with `Staff` true and false
([the decision](decisions/a-staff-match-proved-in-a-pipeline-test.md)).

A failure is asserted by its kind and code, the contract a client branches on, never by its message:
`Outcomes.Failed(created, ErrorKind.Validation, "notes.too_long")`, from Levee.Testing, on the send's own result (inline,
or the local the send initializes), returning the error for whatever else the test asserts of it. A subscription's
refusal as it opens is asserted the same way, on what its `SubscribeAsync` answered.

## An account's ending, over HTTP

A person's own write ending their account (`ICallerAccount.EndAsync`) is held to their own token, validated by Levee's
sign-in for that request ([An account ended by its person](security.md#an-account-ended-by-its-person)): sent through the
dispatcher in process, as any principal, it's refused `account.person_only`, and a Host on Levee.Identity honors no
Development token. Levee.Testing makes no such token, on purpose: it would stand in for the provider the rule is about. Its
test signs the person in as a web does, on the pipeline fixture's Host's own pages with the code its faked wire caught, and
redeems the code at `connect/token` as the client the Tool registers:

<!-- snippet: own-account-test-sign-in -->
```csharp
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
```
<!-- end-snippet -->

then sends the write to `POST /ops/<operation>` with that token as the bearer, as the person's web does:

<!-- snippet: own-account-test-send -->
```csharp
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
```
<!-- end-snippet -->

The docs' example (`OwnAccountTests`) has the rest: a write sent with the person's token once the ending committed, refused
(401), and the last owner of another tenant refused.

## What the catalog declares, a test asserts

What must be tested follows from what's declared, so the build holds the pipeline project to it
([LEVEE127](rules.md#levee127-what-the-catalog-declares-a-test-asserts)): each operation the app declares and handles,
internal ones too, sent through the dispatcher; each code an operation declares asserted with `Outcomes.Failed` on its
send; each status a vendor action reads its answer by answered on that vendor's wire (`AddLeveeVendorWire`). Each one no
test asserts fails the build, named with the send or the answer that tests it. It's read from what a test method runs, so a
test deleted is an outcome named, and a helper it left behind counts for nothing.

An operation a webhook's delivery sends runs as the connection it came for, which Levee alone makes; a test sends it as
that caller with Levee.Testing's `InboundCallers.InScope(...)` or `InboundCallers.UnderParent(...)`, so what the access
policy grants the connection is what admits it: `InboundCallers.InScope("<your-source>", "public.<your_table>", connection,
scope)`, its table as the database names it, schema first, and its connection the key a handler reads back from its caller.

A test project deleted whole fires nothing, so what the tests assert is in the catalog too: `dotnet levee catalog` of a
Host builds the app's test projects and writes what they assert under `tested`, and `dotnet levee diff` (and `check`)
fails when an outcome a test asserted, still declared, is asserted by none
([What strands whom](clients.md#what-strands-whom)).

## The access policy's own tests

The access policy is the app's, so no rule knows what a caller may do: its tests do. The scaffold's member is a person
the database holds to their memberships, so its `AccessPolicyTests` holds what's the policy's (a member granted by kind;
an owner's work only in a tenant or at a parent's level, where the database checks their role, never across every
scope; an anonymous caller refused all but no one's scope; a job nothing restores refused naming `IJobPrincipals`), and widening a grant fails a test, not the build; which tenant a
member reaches is a pipeline test's, through a membership the fixture grants (`pipeline.MemberAsync(tenant, subject,
role)`, as the owner). `AccessRequests.For("owner", new Member("ada"), new WorkScope(null, ReadOnly: false) { Unscoped =
true })`, from Levee.Testing, is the request the dispatcher asks; each grant the policy gains gets its tests the same way,
the scope it's for and the scopes it isn't ([the decision](decisions/the-policy-is-the-apps-the-scaffold-tests-its-default.md)).

## Only declared errors

The scaffold's fixture sets `RefuseUndeclaredErrors` on the Host's own `LeveeOptions`: a handler failing with a code
its operation doesn't declare is answered `internal` instead of only logged, so every path a test takes is held to the
catalog. The build already refuses a literal undeclared code (LEVEE110); this catches the ones it can't see, from a
domain method or a helper. Production keeps the code and logs it ([Failures](failures.md#what-holds-it)).

## What threw

A test sees a failure as a client does: a handler that throws is answered `internal`, with a trace to quote, and what
threw is in the Host's logs alone. The fixture adds Levee.Testing's `TestOutputLogs` to the Host it composes, so the
Host's logs of a test's own calls, the exception and its stack among them, are in that test's output, which the run
prints when the test fails. Work no test started (a job the Host's worker runs) writes to no test's output.

## What the database holds

`LeveePostgres.Owner` connects as the owner, past row-level security: the place to assert what was written, or wasn't
(a refused write left no row; the audit names the operation). `LeveePostgres.App` is the app's role, the login the
Host connects as.

What Levee records of a vendor's billed sends is read without SQL on Levee's table: `LeveePostgres.BilledSendsAsync(scope)`
(the scaffold's fixture has it as `pipeline.BilledSendsAsync(tenant)`) is every send recorded in that scope, oldest first, as
the `BilledSend` an `IBilledSends` read in its handler gets. It reads as the app's role, held to the scope by row-level
security as an operation of that tenant is, so it never reads another tenant's sends, or the platform's. It reads as a
call holding no holder, which sees no held call's sends; an agent's (or a source's) are read as that holder's call reads
them, `LeveePostgres.BilledSendsHoldingAsync(scope, "agent:42")` (`pipeline.BilledSendsHoldingAsync(tenant, holder)`): its
own and those no holder's call made, never another holder's.

It connects as production does, over verified TLS: the container serves a certificate a CA of its own signed
(`LeveePostgres.RootCertificate`), and every connection string here is `SSL Mode=VerifyFull` against it. The Host is
given `LeveePostgres.Settings`, the Postgres settings `LeveeDataSource.Create` reads (the server, the root, `SslMode`
VerifyFull, and each login: `owner`, `app`, `jobs`, `drain`), so it starts in any environment, and its data sources verify
the server as a deployment's do ([TLS to Postgres](postgres.md#tls-to-postgres)).

`LeveePostgres` makes the database from the definitions `dotnet levee db schema` and `db grants` print, so a fixture of
the app's own (its own container, roles, migrations and grants) adds nothing but a copy that drifts. `LeveePostgresOptions`
says how it's made, in the order it's made:

- `LeveeSchema` (on) runs Levee's schema first, as `dotnet levee db schema` prints it, in `Schema`. The app's first
  migration adds it all the same, as production needs ([Migrations](postgres.md#migrations)), and either makes only
  what's missing; off, the test proves the migration adds it, as the scaffold's fixture has it, its first migration
  making Levee's schema.
- `Jobs` installs Oxbow's tables (unless `JobsSchema` is off, for migrations that install them, and Levee's guard after
  them), makes the jobs role (`JobsRole`), and grants both roles as `dotnet levee db grants <role> --jobs-role <jobs_role>`
  does: the app's enqueues, the jobs role works the queue. `LeveePostgres.Jobs` is its connection string, and
  `LeveePostgres.Settings` holds its login, `Postgres:Logins:jobs`, for the Host. A Host that works a queue (the
  scaffold's, unless it's made without jobs) doesn't start without them.
- `Migrate` is the app's schema, run with the owner's connection string as the app's Tool runs it: EF's migrations,
  or the app's SQL files.
- `Sql` runs as the owner after `Migrate`: seed rows, or isolation a migration doesn't add.
- `Modules` installs the modules of Levee's own the app composes (`LeveeComposition.Modules`) after `Sql`, as the owner's
  deploy step does.
- `Plan` (`LeveeHostPlan.Of<Entry>((services, configuration, environment) => services.Add<YourApp>(configuration,
  environment))`, the Composition's registration over the settings the test's `WebApplicationFactory<Entry>` Host reads, its
  `ASPNETCORE_` variables among them; or `LeveeOwnerPlan.Of(services)` over settings of the test's own) makes
  each drain's login a role and grants them as the Tool does (`LeveeSchema.Drains`), after Levee's grants; it grants none
  where the app declares no drain, whatever modules it composes. `DrainRole` names a drain's role granted by hand
  (`LeveeSchema.DrainGrants`), for a drain kept on a connection string of its own (`d.ConnectionString =
  postgres.Drain`); `DrainRole = null` says no Host under test runs one. Where Levee.Events is referenced, options that set
  `Modules` set one of them too (LEVEE211). `LeveePostgres.Drain` is the drain's connection string, and
  `LeveePostgres.Settings` holds its login, `Postgres:Logins:drain`, for the Host.
- `Grants` runs after Levee's grants to `Role`: another package's, or the app's own narrowing.
- `Database` names the database as the app's owner SQL does (`grant connect on database billing`).
- `Shared` gives the start a database of its own on a server the run shares (below).

Every setting is in [Options](reference/options.md#leveepostgresoptions).

### Several fixtures, one server

A suite that composes its Host more than one way (a module off, a setting changed) needs a fixture for each, and when
each Host works a queue, a database for each: a tenant apart won't do, since one Host's worker would take another's
jobs. `Shared` keeps that from costing a container a fixture: each start gets a database of its own, named by
Levee.Testing (its `Settings` carry the name), on a container the run's shared starts of the same image take in turn,
and disposing it drops the database. A container takes one setup at a time, so fixtures starting together start on
containers of their own; a container stays up for the run, so fixtures starting one after another start on one.

Roles are the server's, not the database's: what a start does to a role (made, granted a role, its settings, and
Levee's grants taking back what it held on any database but connecting) every database on that server sees. The
database is made from `template1`, so an image that installs what the app needs only into its own database needs a
container of its own. Owner SQL names the database as `current_database()`, never by name; a fixture whose owner SQL
needs the name, its roles to itself, or its image's database leaves `Shared` off.

## A Tool's verb, tested

A verb of the Tool's (`first-member`, `persona`, [Postgres](postgres.md#a-tenant-the-platform-seeds)) is tested by
running the Tool's own code in process, from a pipeline test that references the Tool, on a database the test owns:
nothing that ships references a Tool, and a test may ([LEVEE002](rules.md#levee002-a-role-references-only-what-it-may)). Its owner work
is a method the Tool's `Program.cs` calls (`OwnerWork.RunAsync`, [the Tool, whole](postgres.md#the-tool-whole)), so the
test runs the deploy's every step and then the verb, as a deploy does, and again, as every deploy reruns it:

```xml
<ProjectReference Include="../Examples.Tool/Examples.Tool.csproj" />
```

<!-- snippet: tool-verb-test -->
```csharp
// The Tool's own code, run in process as a deploy runs it (this project references the Tool): the deploy's every
// step, then the verb, twice, as every deploy reruns it.
await OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, ["first-member", "acme", "ada"], Ct);
await OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, ["first-member", "acme", "ada"], Ct);
await using (var connection = await source.OpenConnectionAsync(Ct))
await using (var member = await connection.BeginTransactionAsync(Ct))
{
    await LeveeOwner.GrantMembershipAsync(member, "globex", "bo", ["member"], Ct);
    await member.CommitAsync(Ct);
}
// Already a member there, so the verb makes no owner of them.
await OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, ["first-member", "globex", "bo"], Ct);
// A tenant with a member gets no second owner from the Tool, and a verb short of its subject runs nothing.
await Assert.ThrowsAsync<InvalidOperationException>(() => OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, ["first-member", "acme", "cy"], Ct));
await Assert.ThrowsAsync<ArgumentException>(() => OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, ["first-member", "initech"], Ct));
```
<!-- end-snippet -->

## Testing an adapter

An adapter that calls a vendor is tested as the app composes it, with the vendor's wire the one thing faked:
`services.AddLeveeVendorWire("acme")`, its provider's primary handler alone, answering each send as the test queued and
keeping what it was sent, and everything above it (the typed client, its retries, its reading of the answer, the
adapter's mapping) is production's ([Vendor calls](providers.md#testing-an-adapter)). A pipeline test that reaches an
adapter fakes the same wire, in the Host's composition (`ConfigureTestServices`). A port with several adapters is
pointed at one by its setting, as a deployment would (`UseSetting("Providers:ShippingRates", "fixed")`).

A vendor action that changes the vendor's state (`Acts.ByKey`, `Acts.Idempotently`) is sent only from an External
operation's handler, and a billed one only from an operation's, so a test of the adapter alone runs its call inside
`AdapterOperation.Enter()` (`Levee.Testing`): what follows runs as such a handler would, and the key is held as in
production. A billed send there is recorded by `services.AddLeveeBilledSendRecorder()`, whose `Sends` the test asserts.
A test that a billed send is recorded (kept even when what follows it fails) goes through the vendor's adapter over
`AddLeveeVendorWire`, in a pipeline test reading its tenant's sends (`await pipeline.BilledSendsAsync(tenant)`,
[above](#what-the-database-holds)), or alone over `AddLeveeBilledSendRecorder()`: a development stand-in chosen by the
port's setting never reaches `Levee.Http`, so a test through it records nothing
([Vendor calls](providers.md#testing-an-adapter)).

<!-- snippet: adapter-keyed-test -->
```csharp
[Fact]
public async Task A_charge_is_sent_once_under_its_send_id()
{
    _acme.AnswersJson(HttpStatusCode.OK, """{"id":"ch_1"}""");
    var payments = _services.GetRequiredService<IPayments>();

    // Sent as production sends it: from an External operation's handler, the key held to the send id.
    using (AdapterOperation.Enter())
    {
        var charged = await payments.ChargeAsync(Guid.NewGuid(), 30m, "sub-1:2026-11", Ct);

        Assert.True(charged.IsSuccess, charged.Error?.Message);
    }
    var sent = Assert.Single(_acme.Sent);
    Assert.Equal(("charges", "sub-1:2026-11"), (sent.Path, sent.SendId));
}
```
<!-- end-snippet -->

Nothing that ships runs code this way: only a pipeline or browser test project (`PipelineTest`, `BrowserTest`) or
`TestSupport` may reference `Levee.Testing`
([LEVEE002](rules.md#levee002-a-role-references-only-what-it-may)).

## Jobs and processes

The fixture's Host works its queues as production's does, so a job an operation enqueues commits with it and runs on the
Host's own worker afterward, as a `JobPrincipal` for whoever enqueued it, through the same pipeline. It runs on its own schedule, not inside the send, so
a test waits for what the job did (a row, a vendor's fake having been sent something), with a deadline. A process runs as a job, each step an operation it sends, and is tested the same way: start it, then
wait for the state its operations commit.

A vendor a job or a process calls is faked in the fixture's own Host, the one that works the queue
(`ConfigureTestServices(services => Mail = services.AddLeveeVendorWire("acme_mail"))`): a Host a test makes for itself
works the same queue beside it, so the fixture's would take the job and send it to the real vendor.

That wire is every test's, its answers taken in turn, so the classes that queue on it run one at a time: each joins the
fixture's own collection, `[Collection(PipelineFixture.Shared)]`, as does a class whose work runs over every tenant (a
backfill another class's rows would meet); the rest run in parallel beside them. An answer a test queued and never had
taken (it failed before its send) would answer the next test's send, and one failure would fail every test after it. So a
test that queues on it starts with `pipeline.Mail.Reset()` (in its class's constructor), which drops what's left queued, an
`EveryTime()` included, and what the wire was sent. A test waits for what its jobs send before it ends, so none of its jobs
is left to take the next test's answer.

A process's test that never interrupts it proves only that it runs, not that it resumes. Interrupt it on purpose,
where it matters (a vendor down for one step, answering with the wait it names, so the run stops there and is run again
after it), then assert what resuming promises: the run completes, what the earlier steps did isn't done again, and the
step that failed is sent again under the key it was first sent with:

<!-- snippet: process-resume-test -->
```csharp
[Fact]
public async Task A_digest_interrupted_at_its_mail_resumes_there_and_reads_nothing_again()
{
    var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
    var day = new DateOnly(2026, 11, 29);
    var key = $"digest:{ada.Tenant}:2026-11-29";
    var dispatcher = pipeline.Host.Services.GetRequiredService<Dispatcher>();
    Assert.True((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "before the run"), ada, Ct)).IsSuccess);
    // The vendor is down for the first run's mail and names its wait, so the run stops there and runs again after it:
    // the interruption is the test's own, never assumed.
    pipeline.Mail.Answers(HttpStatusCode.ServiceUnavailable, retryAfter: TimeSpan.FromSeconds(1)).Answers(HttpStatusCode.Accepted);

    Assert.True((await dispatcher.SendAsync(new RerunDigest(ada.Tenant, day), ada, Ct)).IsSuccess);
    await Until(() => Task.FromResult(pipeline.Mail.Sent.Any(s => s.SendId == key)));
    // Written between the runs: a resumed run that read the notes again would mail it.
    Assert.True((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "between the runs"), ada, Ct)).IsSuccess);
    await Until(async () => (await dispatcher.SendAsync(new DigestSent(ada.Tenant, day), ada, Ct)).Value);

    var mails = pipeline.Mail.Sent.Where(s => s.SendId == key).ToList();
    // Two runs, one mail: the second resumed at the step that failed, under its key, with what the first run read.
    Assert.Equal(2, mails.Count);
    Assert.Equal(mails[0].Body, mails[1].Body);
    Assert.Contains("before the run", mails[1].Body, StringComparison.Ordinal);
    Assert.DoesNotContain("between the runs", mails[1].Body, StringComparison.Ordinal);
}

private static async Task Until(Func<Task<bool>> done)
{
    var deadline = DateTime.UtcNow.AddSeconds(30);
    while (!await done() && DateTime.UtcNow < deadline)
    {
        await Task.Delay(100, Ct);
    }
    Assert.True(await done());
}
```
<!-- end-snippet -->

## Polls and a faked wire

A source polled on a schedule ([Polled](inbound.md#polled)) would read its vendor in the background, in a Host every test of
the run shares, and take the next answer on the wire it reads through: one another test queued for its own send. So a
Host with any vendor's wire faked (`AddLeveeVendorWire`) schedules no poll and runs none already queued. A test polls a
connection when it means to, through the wire: it queues the poll's page as the vendor's answer, then
`await pipeline.Acme.PollAsync("<source>", connection, ct)`, which takes the connection's lease, reads the vendor as the
connection and keeps the page with its cursor (`InboundPollEnd.Kept`), or says why not (`Refused`, `Gone`, or `Held`: another
poll holds it, it backs off after a refusal, or, for a child polled by its age, its age's step since its last kept poll hasn't
passed, on the database's clock). What it kept is processed on the Host's worker, its deliveries at once, so the test then
waits for what that commits, as a job's test does. A child polled by its age is polled once in a test, every status the test
means to deliver on that page ([A status by its age](inbound.md#a-status-by-its-age)).

A suite that wants the schedule itself (a poll every second, its page answered `EveryTime()`) tells the wire during
composition, `services.AddLeveeVendorWire("acme").PollsInBackground()`, in a fixture of its own ([Several fixtures, one
server](#several-fixtures-one-server)), so its polls take no other fixture's answers.

A socket a vendor pushes over ([A held socket](inbound.md#a-held-socket)) is faked on loopback, `VendorSocket` (`Levee.Testing`),
started before the Host is built so the adapter's setting names its `Url`, and registered in the Host
(`services.AddLeveeVendorSocket(socket)`): the Host's holders are held then, as its polls are, and a test holds a connection's
term when it means to, plays the vendor on what the adapter opens, then ends the term and waits for what processing commits:

<!-- snippet: held-socket-test -->
```csharp
[Fact]
public async Task A_message_Acme_pushes_is_kept_as_the_tenants_connection_before_its_acknowledged()
{
    var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
    var connection = Guid.CreateVersion7();
    Assert.True((await Dispatcher.SendAsync(new ConnectAcme(connection, ada.Tenant, "acct-1", "key-1"), ada, Ct)).IsSuccess);

    // One holder's term, held by the test: the adapter connects to the fake as it would to Acme, and the test plays Acme.
    using var term = CancellationTokenSource.CreateLinkedTokenSource(Ct);
    var holding = pipeline.Chat.HoldAsync("acme-chat", connection, term.Token);
    var acme = await pipeline.Chat.ConnectedAsync(Ct);
    Assert.Equal("Bearer key-1", acme.Header("Authorization"));
    var note = Guid.CreateVersion7();
    await acme.SendAsync($$$"""{"envelope_id":"env-1","event_id":"evt-1","payload":{"note":"{{{note}}}","text":"Hello"}}""", Ct);

    // Acknowledged only once it's kept: then processed on the Host's worker, as the tenant's connection.
    Assert.Equal("""{"envelope_id":"env-1"}""", await acme.ReceiveAsync(Ct));
    await term.CancelAsync();
    Assert.Equal(InboundHoldEnd.Ended, await holding);
    var deadline = DateTime.UtcNow.AddSeconds(30);
    while (!(await Dispatcher.SendAsync(new GetNote(note, ada.Tenant), ada, Ct)).IsSuccess && DateTime.UtcNow < deadline)
    {
        await Task.Delay(100, Ct);
    }
    Assert.Equal("Hello", (await Dispatcher.SendAsync(new GetNote(note, ada.Tenant), ada, Ct)).Value.Text);
}
```
<!-- end-snippet -->

## What Levee holds, failed or held by a test

A test of a tool's unavailable path needs the store Levee keeps grants in to fail, a fake of a port needs Levee's own
failures, a test of a state mid-flight needs a job held before it runs, and a test of attribution needs the observed product
events. Each is Levee.Testing's, so nothing that ships reaches it ([LEVEE002](rules.md#levee002-a-role-references-only-what-it-may)),
and each is the fixture's, beside its wires: `GrantStore` (`services.AddLeveeGrantStoreFaults()`), `Jobs`
(`services.AddLeveeJobBarrier()`) and `Observed` (`services.AddLeveeObservedEvents()`), registered in its
`ConfigureTestServices`.

**The grant store, failing.** `GrantStore.FailNext(tenant)` fails the next call a send in the tenant makes of the store, and
`GrantStore.Fail(tenant)` every one until it's disposed, as a store that doesn't answer does; each takes a step,
`GrantStoreStep.Decision` (whether a token may be sent) or `Handoff` (a token handed to the wire), or fails either. It fails
the test's own tenant alone (a partition's scope key: a send in no one's scope isn't targeted), so the classes running beside
it send as before, and the store itself, with every check of it
as the Host starts, stays the one the Host composes. The send answers what production's would, `store.unavailable`, the
store's silence and never the vendor's `provider.unavailable`, and nothing reaches the vendor:

<!-- snippet: grant-store-fault-test -->
```csharp
[Fact]
public async Task A_drive_whose_grant_store_doesnt_answer_is_unavailable_and_sends_nothing()
{
    var ada = NewMember();
    var connection = Guid.CreateVersion7();
    pipeline.DriveTokens.AnswersJson(HttpStatusCode.OK, """{"access_token":"a-1","token_type":"bearer","expires_in":3600,"refresh_token":"r-1"}""");
    var begun = await Dispatcher.SendAsync(new ConnectDrive(connection, ada.Tenant), ada, Ct);
    Assert.True((await Dispatcher.SendAsync(new ConsentDrive(new OAuthConsentCallback(begun.Value.Scope, begun.Value.State, "code-ada")), ada, Ct)).IsSuccess);
    var sent = pipeline.Drive.Sent.Count;

    // The store fails for this test's tenant alone, until the fault is disposed: every other test's sends go on.
    using var store = pipeline.GrantStore.Fail(ada.Tenant);

    var files = await Dispatcher.SendAsync(new CountDriveFiles(connection, ada.Tenant), ada, Ct);

    Outcomes.Failed(files, ErrorKind.Unavailable, LeveeErrors.StoreUnavailable);
    Assert.Equal(sent, pipeline.Drive.Sent.Count);
}
```
<!-- end-snippet -->

**The observed events, captured.** `Observed` holds every observed product event the Host built, as Levee built it: an
adapter's `usage` report, a vendor's `provider.attempt`, an operation's, a stream's, whatever the app's drains take, and a
drain receives the same events as without it. `Observed.OfKind("usage")` reads them so far; `Observed.WaitForAsync(kind,
match, ct)` answers the first that matches, captured already or once it is, since an observed event is published as its
call ends. Every test on the pipeline shares the capture, so a test matches its own tenant (`e.Scope == tenant`), never a
count of all of them:

<!-- snippet: observed-events-test -->
```csharp
[Fact]
public async Task A_drives_send_is_observed_as_an_attempt_under_the_member_who_counted()
{
    var ada = NewMember();
    var connection = Guid.CreateVersion7();
    pipeline.DriveTokens.AnswersJson(HttpStatusCode.OK, """{"access_token":"a-1","token_type":"bearer","expires_in":3600,"refresh_token":"r-1"}""");
    pipeline.Drive.AnswersJson(HttpStatusCode.OK, """{"count":3}""");
    var begun = await Dispatcher.SendAsync(new ConnectDrive(connection, ada.Tenant), ada, Ct);
    var consented = await Dispatcher.SendAsync(new ConsentDrive(new OAuthConsentCallback(begun.Value.Scope, begun.Value.State, $"code-{Guid.NewGuid():N}")), ada, Ct);
    Assert.True(consented.IsSuccess, consented.Error?.Message);

    await Dispatcher.SendAsync(new CountDriveFiles(connection, ada.Tenant), ada, Ct);

    // This test's tenant alone: every test on the pipeline shares the capture.
    var attempt = await pipeline.Observed.WaitForAsync("provider.attempt", e => e.Scope == ada.Tenant && e.Operation == "drive.files", Ct);
    Assert.Equal(("ada", "acme_drive", "2xx"), (attempt.Subject, attempt.Provider?.Name, attempt.Provider?.Outcome));
}
```
<!-- end-snippet -->

**Levee's own failures.** `LeveeRefusals.Of(LeveeErrors.ProviderConsentRequired)` is the code as the kind Levee always answers
it as, so a fake never hands back a shape production doesn't; `LeveeRefusals.Internal()` is the dispatcher's answer for a
bug, with a trace, which no app's code can make (`Error.Of` refuses `ErrorKind.Internal`); `LeveeRefusals.Failed(error)` is
it thrown where no result carries it, a stream's end or a drain's delivery. An app's own codes are its own to make,
`Error.Forbidden("access.denied", ...)`.

**A job held before it runs.** `Jobs.Hold<TOperation>(tenant)` holds the next run of a job of that operation in the tenant (its
operation's, or its discard's; a job in no one's scope isn't held) once it's authorized, before its unit of work opens or anything is sent, until the test calls
`Release()` or disposes the hold; `ReachedAsync` says it's there. What the test reads then is the state between the write that
queued it and the job's run, with no timed wait: `using var held = pipeline.Jobs.Hold<SendReply>(tenant);`, the write, `await
held.ReachedAsync(ct);`, what's asserted mid-flight (the reply queued, nothing sent), then `held.Release();` and a wait for
what the run commits. A run the policy refuses never reaches the barrier, since it's held once authorized.

A process's step has no job to hold. A wait inside one needs no barrier where the process waits through the `TimeProvider`
it's given (`await Task.Delay(wait, time, ct)`): a clock the test moves past it ends the wait. A frozen
`FakeTimeProvider` does that only on a pipeline where nothing else waits on the same clock: in a Worker that also drains
product events or works queues, those wait on it too and stall while it's frozen. There, a fixture of its own composes
`Clock = services.AddLeveeRunningClock();` in its test services: a `RunningClock` runs at the system's pace, so the drains
and queues keep running, and `pipeline.Clock.Advance(wait)` (or `AdvanceTo(at)`) moves it ahead, firing every timer and
delay it passes in the order they're due and none before. A skip fires all of them, a job's timeout among them, so a
process that waits longer than Oxbow's minute sets its job's `Timeout` past the wait, as production's must. A skip moves
every test's clock on that Host, so the clock goes on the pipeline the tests that skip share, never the one every test
runs on in parallel. What Postgres's `now()` decides it doesn't move: a `context.Snooze`, the queue's schedule, a periodic job's next run,
and every time a store stamps run on the database's time, behind the clock after a skip
([a clock a test moves ahead](decisions/a-clock-a-test-moves-ahead.md); a barrier at a process's step is
[an open decision](decisions/a-barrier-at-a-process-step.md)).


## What holds it

- **The build:** `Levee.Testing` in any project but a pipeline or browser test or a TestSupport one fails the build
  (LEVEE002), so what ships never starts a container. A unit test that reaches a container, a database, the app's Host or
  a browser, by its own references or a project's it references, fails it too
  ([LEVEE193](rules.md#levee193-a-unit-test-reaches-no-database-container-host-or-browser)), and so does a pipeline test
  that drives a browser ([LEVEE194](rules.md#levee194-a-pipeline-test-drives-no-browser)). Test projects are held to no
  code rule, and nothing that ships references them ([roles](reference/roles.md)).
- **The database:** the app's role is no superuser, doesn't bypass row-level security and owns nothing, so a test's
  queries are held as production's are. A Host's start refuses a role that row-level security doesn't bind, or a table
  it reaches that it doesn't hold ([the runtime role](postgres.md#the-runtime-role)), so the fixture migrates before
  the Host starts, and a Host given the owner's connection string doesn't start.
- **The fixture:** `LeveePostgres.StartAsync` refuses options that can't make the database production has, with what to
  write instead ([Testing](reference/run-time-checks.md#testing)).
- **The build, again:** each declared outcome no test asserts
  ([LEVEE127](rules.md#levee127-what-the-catalog-declares-a-test-asserts)), and a code asserted on a result no send
  answered ([LEVEE128](rules.md#levee128-a-code-is-asserted-on-the-send-that-answered-it)).
- **The catalog:** what the tests assert, every test project's together, recorded beside the Host, and `diff` failing
  when it drops.

## Your choice

`LeveePostgresOptions`: the image (by default the one `dotnet levee dev` runs, below), the role, the database's name,
where the schema comes from, a container of the fixture's own or a server the run shares. What a test fakes is the app's: a vendor's wire, the clock (`TimeProvider`), a port's
adapter by its setting. Levee's unit of work, the dispatcher and Postgres are never faked.

The image is the app's `<LeveeDevPostgresImage>` (an extension's, `pgvector/pgvector:pg17`), named once in its
`Directory.Build.props`: each pipeline and browser project carries it into its run, so a fixture that names no `Image` runs on the
Postgres development does, and `postgres:17-alpine` where the app names none. A property one Host's project names alone
reaches dev, not the tests. A fixture's own `Image` is used over it (production's, where that differs). An image on
Postgres before 16, which Levee's schema doesn't run on, is refused as the container starts, naming where it was named.

A pipeline project beside the app's own (a suite over a fixture app, as Levee's own are) sets
`<LeveeSecondaryTests>true</LeveeSecondaryTests>`: held to no declared outcome, since the app's pipeline tests hold them,
and read for the catalog all the same. A unit or browser project is never held to one.

## Not here

- [A barrier at a process's step](decisions/a-barrier-at-a-process-step.md): open; a wait through the injected
  `TimeProvider` is a `RunningClock`'s to end.
- [A clock a test moves ahead](decisions/a-clock-a-test-moves-ahead.md): built; `AddLeveeRunningClock()` on a pipeline of
  its own.

- [A fixture's database cloned from one migrated once](decisions/a-migrated-template-cloned-per-fixture.md): held; a
  clone holds none of what's granted on the database it was cloned from.
- [LEVEE110 following a handler's helpers](decisions/levee110-follows-no-helpers.md): `RefuseUndeclaredErrors` in
  tests.
- [A `Sealed<TCredential>` for an adapter's test of its own](decisions/a-sealed-credential-in-a-standalone-adapter-test.md):
  held; an adapter whose port takes one is tested through the pipeline, its credential sealed under its row.
- [A `Levee.Testing` helper proving a staff grant matches at sign-in](decisions/a-staff-match-proved-in-a-pipeline-test.md):
  held; the sign-in decision's operation sent with `Staff` true and false, and a fixture without the verified-address book
  for a test that signs in through the provider.
- [Helpers for an organization's member and a client's token over HTTP](decisions/testing-a-parent-member-and-a-client-token.md):
  held; `LeveeOwner.GrantParentMembershipAsync` beside `MemberAsync`, and the Host's own `connect/token`.
