using System.Text.Json;
using Levee;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Levee.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using Sample.Contracts;

namespace Sample.Tests;

/// <summary>Postgres as production has it, with Oxbow's tables, which the drains run on, and the drains' own role.</summary>
public sealed class EventsDatabase : IAsyncLifetime
{
    public LeveePostgres Postgres { get; private set; } = null!;

    public async ValueTask InitializeAsync() =>
        Postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Shared = true,
            Sql = SampleSchema.Sql,
            // The modules of Levee's own the Sample composes, as its owner's deploy step installs them, the events module's
            // among them; its drain reads on a connection string of its own, so its role is named and granted by hand.
            Modules = LeveeComposition.Modules,
            DrainRole = "drain",
            Jobs = true,
        });

    public async ValueTask DisposeAsync() => await Postgres.DisposeAsync();
}

/// <summary>
/// The Sample's product events, drained as an app drains them: a host whose Oxbow runs the drain's job, into the file drain,
/// a file per batch.
/// </summary>
public sealed class ProductEventTests(EventsDatabase database) : IClassFixture<EventsDatabase>, IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"sample-events-{Guid.NewGuid():N}");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private IHost Build()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(database.Postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((s, o) => o.UseNpgsql(s.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Events(e => e.Drain("warehouse", EventsFrom.Beginning, _ => new JsonLinesEventDrain(_directory), d =>
        {
            d.ConnectionString = database.Postgres.Drain;
            d.Interval = TimeSpan.FromSeconds(1);
            d.ObservedFlush = TimeSpan.FromMilliseconds(100);
        })));
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(database.Postgres.Jobs!), o => o.Queues["default"] = new QueueOptions { MaxWorkers = 2 })
            .AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    /// <summary>Every event the drain has written, once each, however often a batch was retried.</summary>
    private List<JsonElement> Delivered() =>
        [.. (Directory.Exists(_directory) ? Directory.GetFiles(_directory, "*.jsonl") : [])
            .SelectMany(File.ReadAllLines)
            .Select(line => JsonDocument.Parse(line).RootElement)
            .DistinctBy(e => e.GetProperty("event_id").GetString())];

    [Fact]
    public async Task A_write_its_event_a_refusal_and_a_read_reach_the_drain_and_a_rolled_back_write_sends_nothing()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var ada = new Member("ada@acme", "acme");
        var id = Guid.CreateVersion7();

        Assert.True((await dispatcher.SendAsync(new CreateNote(id, "acme", "first words"), ada, Ct)).IsSuccess);
        Assert.False((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), "globex", "elsewhere"), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new ListNotes("acme"), ada, Ct)).IsSuccess);
        // The same id again: tracked, then refused by the store as it's written, so neither it nor its event is sent.
        Assert.False((await dispatcher.SendAsync(new CreateNote(id, "acme", "again"), ada, Ct)).IsSuccess);

        List<JsonElement> delivered = [];
        for (var waited = 0; waited < 300 && !delivered.Any(e => e.GetProperty("kind").GetString() == "custom"); waited++)
        {
            await Task.Delay(100, Ct);
            delivered = Delivered();
        }
        await host.StopAsync(Ct);
        delivered = Delivered();

        string? Text(JsonElement e, string member) => e.TryGetProperty(member, out var value) ? value.GetString() : null;
        var written = Assert.Single(delivered, e => Text(e, "source") == "committed" && Text(e, "kind") == "operation");
        Assert.Equal(("notes.create", "first words", "ada@acme"), (Text(written, "event"), written.GetProperty("input").GetProperty("text").GetString(), Text(written, "subject")));
        var note = Assert.Single(delivered, e => Text(e, "kind") == "custom");
        Assert.Equal(("Note Written", "[personal]"), (Text(note, "event"), note.GetProperty("properties").GetProperty("text").GetString()));
        var refused = Assert.Single(delivered, e => Text(e, "operation") == "notes.create" && Text(e, "scope") == "globex");
        Assert.Equal(("observed", "refused", "access.tenant"), (Text(refused, "source"), Text(refused, "outcome"), Text(refused, "error_code")));
        var read = Assert.Single(delivered, e => Text(e, "operation") == "notes.list");
        Assert.Equal("first words", read.GetProperty("result")[0].GetProperty("text").GetString());
        // The rolled back write: observed as refused, but never committed, and what it tracked is never sent.
        Assert.DoesNotContain(delivered, e => e.TryGetProperty("input", out var input) && input.ValueKind == JsonValueKind.Object
            && input.TryGetProperty("text", out var text) && text.GetString() == "again" && Text(e, "source") == "committed");
        Assert.Single(delivered, e => Text(e, "kind") == "custom");
    }
}
