using System.Collections.Concurrent;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;
using Sample.Domain;

namespace Levee.IntegrationTests;

/// <summary>Every log line, with its category and level.</summary>
internal sealed class LevelledLogs : ILoggerProvider
{
    public ConcurrentQueue<(string Category, LogLevel Level, string Message, Exception? Exception)> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(LevelledLogs logs, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            logs.Entries.Enqueue((category, logLevel, formatter(state, exception), exception));
    }
}

/// <summary>A note that won't materialize: a query's real failure, as a bug in a mapping makes one.</summary>
internal sealed class UnreadableNotes : IMaterializationInterceptor
{
    public object InitializedInstance(MaterializationInterceptionData materializationData, object entity) =>
        entity is Note ? throw new InvalidOperationException("this note can't be read") : entity;
}

/// <summary>A stale edit is an ordinary conflict, so EF doesn't log it as a failed query; a query that does fail still is.</summary>
public sealed class StaleLogTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build(LevelledLogs logs, IInterceptor? interceptor = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders().AddProvider(logs).SetMinimumLevel(LogLevel.Trace);
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddDbContext<SampleDbContext>(o =>
        {
            o.UseNpgsql(postgres.App);
            if (interceptor is not null)
            {
                o.AddInterceptors(interceptor);
            }
        });
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    private static bool EfError((string Category, LogLevel Level, string Message, Exception? Exception) e) =>
        e.Category.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) && e.Level >= LogLevel.Error;

    [Fact]
    public async Task A_stale_edit_is_answered_stale_and_no_query_is_logged_as_failing()
    {
        using var logs = new LevelledLogs();
        using var host = Build(logs);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var tenant = $"t{Guid.CreateVersion7():N}";
        var ada = new Member($"ada@{tenant}", tenant);
        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "first"), ada, Ct)).Value;
        Assert.True((await dispatcher.SendAsync(new EditNote(note.Id, tenant, "second", note.Version), ada, Ct)).IsSuccess);

        var stale = await dispatcher.SendAsync(new EditNote(note.Id, tenant, "third", note.Version), ada, Ct);

        Assert.Equal(LeveeErrors.Stale, stale.Error?.Code);
        Assert.DoesNotContain(logs.Entries, EfError);
    }

    [Fact]
    public async Task A_query_that_fails_is_still_logged_by_EF_as_an_error()
    {
        var (tenant, id) = ($"t{Guid.CreateVersion7():N}", Guid.CreateVersion7());
        var ada = new Member($"ada@{tenant}", tenant);
        using (var writing = Build(new LevelledLogs()))
        {
            await writing.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(id, tenant, "first"), ada, Ct);
        }
        using var logs = new LevelledLogs();
        using var host = Build(logs, new UnreadableNotes());

        var edit = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new EditNote(id, tenant, "second", 0), ada, Ct);

        Assert.Equal(LeveeErrors.Internal, edit.Error?.Code);
        Assert.Contains(logs.Entries, e => EfError(e) && e.Exception?.Message == "this note can't be read");
    }
}

/// <summary>Levee's exception detector judges as EF's own does, the stale refusal alone apart.</summary>
public sealed class ExceptionDetectorTests
{
    public static TheoryData<Exception, bool> Exceptions() => new()
    {
        { new InvalidOperationException("a real failure"), false },
        { new InvalidOperationException("a real failure"), true },
        { new OperationCanceledException(), false },
        { new OperationCanceledException(), true },
        { new TaskCanceledException(), true },
    };

    [Theory]
    [MemberData(nameof(Exceptions))]
    public void A_failure_that_isnt_the_stale_refusal_is_judged_as_EFs_own_detector_judges_it(Exception exception, bool cancelled)
    {
        var efs = (Microsoft.EntityFrameworkCore.Storage.IExceptionDetector)Activator.CreateInstance(
            typeof(DbContext).Assembly.GetType("Microsoft.EntityFrameworkCore.Storage.Internal.ExceptionDetector", throwOnError: true)!)!;
        using var source = new CancellationTokenSource();
        if (cancelled)
        {
            source.Cancel();
        }

        Assert.Equal(efs.IsCancellation(exception, source.Token), new LeveeExceptionDetector().IsCancellation(exception, source.Token));
    }

    [Fact]
    public void The_stale_refusal_is_taken_for_a_cancellation() =>
        Assert.True(new LeveeExceptionDetector().IsCancellation(new StaleRootException("Note was at version 2"), CancellationToken.None));
}
