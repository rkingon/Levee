using System.Text;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using Levee;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;
using Testcontainers.PostgreSql;

if (args is ["search", ..])
{
    // LEVEE_BENCH_CASES=cap measures only filters keeping few or none of what's matched (LEVEE_BENCH_ONLY: one case by its label;
    // LEVEE_BENCH_RUNS: runs after the first); LEVEE_BENCH_VACUUM=off skips analyzing a database already filled; LEVEE_BENCH_BEFORE,
    // another database's connection string on the same server, the same rows under an earlier build, measures the two in turn.
    await Levee.Benchmarks.SearchBenchmark.RunAsync(args.Length > 1 ? args[1] : "postgres:17-alpine", args.Length > 2 ? args[2] : null,
        new Levee.Benchmarks.SearchBenchOptions(Environment.GetEnvironmentVariable("LEVEE_BENCH_CASES") == "cap", Environment.GetEnvironmentVariable("LEVEE_BENCH_ONLY"),
            int.Parse(Environment.GetEnvironmentVariable("LEVEE_BENCH_RUNS") ?? "7", System.Globalization.CultureInfo.InvariantCulture),
            Environment.GetEnvironmentVariable("LEVEE_BENCH_VACUUM") != "off", Environment.GetEnvironmentVariable("LEVEE_BENCH_BEFORE")));
    return;
}
BenchmarkRunner.Run<Levee.Benchmarks.PipelineBenchmarks>(args: args);

namespace Levee.Benchmarks
{
    /// <summary>
    /// What the pipeline costs over the same work done by hand: each pair runs one transaction, as the app's least-privilege role,
    /// with row-level security scoped to one tenant. The dispatched side adds authorization, the read-only declaration, the
    /// scope settings, admissions, the outcome and, for a write, the audit.
    /// </summary>
    [MemoryDiagnoser]
    [SimpleJob(warmupCount: 10, iterationCount: 40)]
    public class PipelineBenchmarks
    {
        private const string Tenant = "bench";
            // fsync off: the disk's flush time would swamp what's measured, and differs by machine more than anything else.
        private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").WithCommand("-c", "fsync=off").Build();
        private IHost _host = null!;
        private Dispatcher _dispatcher = null!;
        private readonly BenchMember _caller = new("ada@bench", Tenant);

        [GlobalSetup]
        public async Task SetUp()
        {
            await _postgres.StartAsync();
            var owner = new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString());
            var sql = new StringBuilder()
                .AppendLine("create role app login password 'app' nosuperuser nobypassrls nocreaterole nocreatedb;")
                .AppendLine("revoke create on schema public from public;")
                .AppendLine(LeveeSchema.Sql)
                .AppendLine(SampleDbContext.Sql)
                .AppendLine(LeveeSchema.Grants("app"));

            // Development: the container speaks no TLS, and what's measured is the pipeline, not the handshake.
            var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Postgres:Host"] = owner.Host,
                ["Postgres:Port"] = owner.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Postgres:Database"] = owner.Database,
                ["Postgres:SslMode"] = "Disable",
                ["Postgres:Logins:owner:Username"] = owner.Username,
                ["Postgres:Logins:owner:Password"] = owner.Password,
                ["Postgres:Logins:app:Username"] = "app",
                ["Postgres:Logins:app:Password"] = "app",
            });
            await using (var owning = LeveeDataSource.Create(builder.Configuration, builder.Environment, "owner"))
            await using (var connection = await owning.OpenConnectionAsync())
            {
                await using var command = new NpgsqlCommand(sql.ToString(), connection);
                await command.ExecuteNonQueryAsync();
            }
            // EF logs every command at Information: writing those to the console would be measured too.
            builder.Logging.ClearProviders();
            builder.Configuration["Sample:BannedWords"] = "none";
            builder.Services.AddSingleton(_ => LeveeDataSource.Create(builder.Configuration, builder.Environment, "app"));
            builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Services.AddLeveePostgres<SampleDbContext>();
            builder.Services.AddSingleton<IAccessPolicy, BenchAccess>();
            _host = builder.Build();
            _dispatcher = _host.Services.GetRequiredService<Dispatcher>();
            for (var i = 0; i < 20; i++)
            {
                await _dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(TimeProvider.System.GetUtcNow()), Tenant, $"note {i}"), _caller, CancellationToken.None);
            }
        }

        [GlobalCleanup]
        public async Task TearDown()
        {
            _host.Dispose();
            await _postgres.DisposeAsync();
        }

        [Benchmark(Baseline = true, Description = "read: EF in a transaction, by hand")]
        public async Task<int> ReadByHand()
        {
            using var owner = LeveeOwner.Run();
            await using var scope = _host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SampleDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync("set transaction read only");
            await db.Database.ExecuteSqlAsync($"select set_config('levee.scope', {Tenant}, true)");
            var notes = await db.Database.SqlQueryRaw<BenchNote>("select id, tenant, text from notes where tenant = {0} order by created_at", Tenant).ToListAsync();
            await tx.CommitAsync();
            return notes.Count;
        }

        [Benchmark(Description = "read: notes.list, dispatched")]
        public async Task<int> ReadDispatched() =>
            (await _dispatcher.SendAsync(new ListNotes(Tenant), _caller, CancellationToken.None)).Value.Count;

        [Benchmark(Description = "write: EF in a transaction, by hand")]
        public async Task WriteByHand()
        {
            using var owner = LeveeOwner.Run();
            await using var scope = _host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SampleDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlAsync($"select set_config('levee.scope', {Tenant}, true)");
            await db.Database.ExecuteSqlAsync($"insert into notes (id, tenant, text, created_at) values ({Guid.CreateVersion7(TimeProvider.System.GetUtcNow())}, {Tenant}, {"by hand"}, now())");
            await tx.CommitAsync();
        }

        [Benchmark(Description = "write: the same statements and audit, by hand")]
        public async Task WriteAsDispatchedByHand()
        {
            using var owner = LeveeOwner.Run();
            await using var scope = _host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SampleDbContext>();
            var now = TimeProvider.System.GetUtcNow();
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlAsync($"select set_config('levee.scope', {Tenant}, true), set_config('levee.platform', {"off"}, true)");
            await db.Database.ExecuteSqlAsync($"select levee_audit_write({Guid.CreateVersion7(now)}, {Tenant}, {_caller.Subject}, {"notes.create"}, {"{}"}::jsonb)");
            await db.Database.ExecuteSqlAsync($"insert into notes (id, tenant, text, created_at) values ({Guid.CreateVersion7(now)}, {Tenant}, {"by hand"}, {now})");
            await tx.CommitAsync();
        }

        [Benchmark(Description = "write: notes.create, dispatched and audited")]
        public async Task WriteDispatched() =>
            await _dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(TimeProvider.System.GetUtcNow()), Tenant, "dispatched"), _caller, CancellationToken.None);
    }

    public sealed record BenchMember(string Subject, string Tenant) : Principal(Subject);

    public sealed record BenchNote(Guid Id, string Tenant, string Text);

    [Refuses("bench.tenant")]
    internal sealed class BenchAccess : IAccessPolicy
    {
        public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult(
            request.Principal is BenchMember m && request.Scope.Key == m.Tenant ? null : Error.Forbidden("bench.tenant", "Not this tenant."));
    }
}
