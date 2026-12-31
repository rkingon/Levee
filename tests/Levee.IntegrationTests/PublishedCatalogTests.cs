extern alias cli;

using System.Net;
using System.Text;
using cli::Levee.Cli;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Http;
using Levee.IntegrationTests.NotesPlatform;
using Levee.Oxbow;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// <c>GET /ops/catalog</c>, which another platform connects by: the catalog a caller is served is the one the tool reads of
/// the build, and a client written from it calls the platform that served it.
/// </summary>
public sealed class PublishedCatalogTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Taken = ["notes.create", "notes.edit", "notes.history", "notes.list", "probe.watch_notes", "teams.get"];

    private async Task<WebApplication> HostAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddDbContext<Sample.Adapters.SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<Sample.Adapters.SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, ListsByCaller>();
        var host = builder.Build();
        host.MapLeveeOperations(http => http.Request.Headers.Authorization.ToString() is { Length: > 7 } bearer ? new Member(bearer[7..], bearer[7..]) : null);
        await host.StartAsync(Ct);
        return host;
    }

    /// <summary>Whoever is their own tenant acts in it; a reader is listed the operations a member may call that only read.</summary>
    [Refuses("access.tenant")]
    private sealed class ListsByCaller : IAccessPolicy
    {
        public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
            ValueTask.FromResult(request.Principal is Member m && request.Scope.Key == m.Tenant ? null : Error.Forbidden("access.tenant", "Not your tenant."));

        public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) =>
            ValueTask.FromResult(principal.Subject != "reader" || operation is { Access: "member", Effects: Effects.Read });
    }

    private static async Task<(HttpStatusCode Status, string Body)> CatalogAsync(WebApplication host, string? caller)
    {
        using var http = new HttpClient(host.GetTestServer().CreateHandler()) { BaseAddress = new Uri("https://localhost/") };
        if (caller is not null)
        {
            http.DefaultRequestHeaders.Authorization = new("Bearer", caller);
        }
        using var answered = await http.GetAsync("ops/catalog", Ct);
        return (answered.StatusCode, await answered.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task What_a_caller_is_served_is_the_catalog_the_tool_reads_of_the_same_build()
    {
        await using var host = await HostAsync();

        var (status, body) = await CatalogAsync(host, "everyone");

        Assert.True(status == HttpStatusCode.OK, body);
        var served = CatalogFile.Parse(body, "served").Operations;
        // Levee's own modules' operations are in the build's reach, and this host composes none of them.
        var built = CatalogCommand.Read(typeof(PublishedCatalogTests).Assembly.Location).Operations.Where(o => !o.Internal && o.Module is null).ToList();
        Assert.Equal(built.Select(o => o.Name), served.Select(o => o.Name));
        // Whether anything handles one is this host's to say, and it handles what it serves.
        Assert.Equal(CatalogFile.Serialize(new([.. built.Select(o => o with { Handled = true })])), CatalogFile.Serialize(new(served)));
        Assert.Contains(served, o => o.Streams);
        Assert.Contains(served, o => o.Destructive);
        Assert.Contains(served, o => o.Versioned);
        Assert.Contains(served, o => !o.Replayable);
    }

    [Fact]
    public async Task It_lists_what_its_caller_is_listed_and_no_one_unknown()
    {
        await using var host = await HostAsync();

        var (status, body) = await CatalogAsync(host, "reader");
        var unknown = await CatalogAsync(host, null);

        Assert.Equal(HttpStatusCode.OK, status);
        var listed = CatalogFile.Parse(body, "served").Operations;
        Assert.Contains(listed, o => o.Name == "notes.list");
        Assert.All(listed, o => Assert.Equal(("member", Effects.Read), (o.Access, o.Effects)));
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.Status);
    }

    [Fact]
    public async Task The_client_the_next_test_calls_with_is_the_one_the_tool_writes_from_it()
    {
        await using var host = await HostAsync();
        var (_, body) = await CatalogAsync(host, "everyone");
        var operations = CatalogFile.Parse(body, "served").Operations.Where(o => Taken.Contains(o.Name)).ToList();
        var written = new ConnectedClient("Notes", "Levee.IntegrationTests.NotesPlatform", ConnectedNames.Shared(operations.Select(o => o.Type)), "dotnet levee connect Notes", operations).Write();

        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Levee.slnx")))
        {
            at = at.Parent;
        }
        var path = Path.Combine(at.FullName, "tests", "Levee.IntegrationTests", "NotesPlatform", "Notes.g.cs");
        if (Environment.GetEnvironmentVariable("LEVEE_DOCS_WRITE") == "1")
        {
            await File.WriteAllTextAsync(path, written, Ct);
        }

        Assert.True(File.Exists(path) && await File.ReadAllTextAsync(path, Ct) == written,
            $"{path} isn't what the tool writes. Fix: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.IntegrationTests, then build again.");
    }

    /// <summary>The first answer of each operation named, lost once the platform had acted.</summary>
    private sealed class Lossy(HttpMessageHandler inner, string operation) : DelegatingHandler(inner)
    {
        private int _lost;

        public List<string> Acted { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var answered = await base.SendAsync(request, cancellationToken);
            var name = request.RequestUri!.AbsolutePath.Split('/')[2];
            Acted.Add($"{name} {(int)answered.StatusCode}");
            if (name != operation || Interlocked.Exchange(ref _lost, 1) == 1)
            {
                return answered;
            }
            answered.Dispose();
            throw new HttpRequestException(HttpRequestError.ResponseEnded);
        }
    }

    [Fact]
    public async Task Its_client_calls_the_platform_that_served_it()
    {
        await using var host = await HostAsync();
        var tenant = $"t{Guid.CreateVersion7():N}";
        using var wire = new Lossy(host.GetTestServer().CreateHandler(), "notes.create");
        var services = new ServiceCollection().AddLogging().AddSingleton<IVendorKeyring>(FixedVendorKeyring.Testing);
        services.AddLeveeProvider<NotesApi>(http =>
        {
            http.BaseAddress = new Uri("https://localhost");
            http.DefaultRequestHeaders.Authorization = new("Bearer", tenant);
        }, o => o.RetryDelay = TimeSpan.Zero).ConfigurePrimaryHttpMessageHandler(() => wire);
        await using var provider = services.BuildServiceProvider();
        var notes = provider.GetRequiredService<NotesApi>();
        var id = Guid.CreateVersion7();

        // Its writes leave from an operation that declares it acts outside the platform, as any provider's do.
        using var acting = AmbientOperation.Enter(new OperationContext(new Member("ada", "acme"), LeveeComposition.Catalog.Find("probe.vendor_busy")!,
            new WorkScope("acme", ReadOnly: false), DateTimeOffset.UnixEpoch));
        // Notes conflict on an id written twice, so only the first answer replayed under the send's key succeeds.
        var created = await notes.NotesCreateAsync(new CreateNote(id, tenant, "first"), "create-1", Ct);
        Assert.True(created.IsSuccess, created.Error?.ToString());
        Assert.Equal(["notes.create 200", "notes.create 200"], wire.Acted);
        Assert.Equal((id, "first"), (created.Value.Id, created.Value.Text));

        var edited = await notes.NotesEditAsync(new EditNote(id, tenant, "second", created.Value.Version), "edit-1", Ct);
        Assert.True(edited.IsSuccess, edited.Error?.ToString());
        Assert.Equal(["second"], (await notes.NotesListAsync(new ListNotes(tenant), Ct)).Value.Select(n => n.Text));

        var empty = await notes.NotesCreateAsync(new CreateNote(Guid.CreateVersion7(), tenant, ""), "create-2", Ct);
        Assert.Equal((NotesErrors.NoteEmpty, ErrorKind.Validation), (empty.Error!.Code, empty.Error.Kind));
        Assert.Equal(NotesErrors.TeamMissing, (await notes.TeamsGetAsync(new GetTeam(id, tenant), Ct)).Error!.Code);
        Assert.Equal(NotesErrors.AccessTenant, (await notes.NotesListAsync(new ListNotes("another"), Ct)).Error!.Code);

        await using var watched = (await notes.ProbeWatchNotesAsync(new LeveeIntegrationTestsWatchNotes(tenant), Ct)).Value;
        var items = new List<int>();
        await foreach (var item in watched.WithCancellation(Ct))
        {
            items.Add(item);
        }
        Assert.NotEmpty(items);
    }
}
