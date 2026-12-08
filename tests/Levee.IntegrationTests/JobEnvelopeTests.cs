using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>
/// Levee's job envelope is a stored format: jobs alpha.3 queued are still in the table when alpha.4 starts, and an alpha.3
/// worker may still be running as alpha.4 enqueues. The trace it gained, and the enqueuer's credential alpha.5 adds, change
/// neither what a job reads as nor its key: the same work enqueued twice is one job, however each caller was established.
/// Its shape is read and written here alone, with no database to start: what the queue does with it is
/// <see cref="JobEnvelopeTests"/>.
/// </summary>
public sealed class JobEnvelopeShapeTests
{
    private const string Trace = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01";

    private static readonly JsonElement Input = JsonSerializer.SerializeToElement(new { tenant = "acme", text = "hi" });

    /// <summary>Each envelope as alpha.4 writes it, with the shape alpha.3 wrote the same kind in.</summary>
    public static TheoryData<string, Type> Envelopes() => new()
    {
        { nameof(OperationJob), typeof(Alpha3OperationJob) },
        { nameof(SealedOperationJob), typeof(Alpha3OperationJob) },
        { nameof(ProcessJob), typeof(Alpha3ProcessJob) },
        { nameof(SealedProcessJob), typeof(Alpha3ProcessJob) },
    };

    private static object Envelope(string name) => name switch
    {
        nameof(OperationJob) => new OperationJob("notes.create", Input, "ada@acme", false, "acme", Trace, CredentialKind.Session),
        nameof(SealedOperationJob) => new SealedOperationJob("notes.create", Input, "ada@acme", false, "acme", Trace, CredentialKind.Session),
        nameof(ProcessJob) => new ProcessJob("Sample.Onboard, Sample", Input, "ada@acme", false, "acme", Unscoped: false, Trace, CredentialKind.Session),
        _ => new SealedProcessJob("Sample.Onboard, Sample", Input, "ada@acme", false, "acme", Unscoped: false, Trace, CredentialKind.Session),
    };

    /// <summary>As Oxbow stores args: its own serializer options, which an app's composition doesn't change.</summary>
    private static readonly JsonSerializerOptions Args = new OxbowOptions().JsonSerializerOptions;

    [Theory]
    [MemberData(nameof(Envelopes))]
    public void Every_member_but_the_trace_the_credential_and_the_kind_is_the_unique_key(string name, Type alpha3)
    {
        _ = alpha3;
        var members = Envelope(name).GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);

        // An operation's deadline and its end (a process's too), and any job's timeout, are what it's held to, not what it is: an equal job still to run
        // keeps its own. Who its enqueuer is recorded as is how it's recorded, as its credential is, and whether they were a member
        // is how they're restored, as the access their credential limited them to is what they're held to, and whether they
        // were a guest is.
        Assert.Equal(name.Contains("Operation", StringComparison.Ordinal) ? ["TraceParent", "Credential", "Deadline", "Ending", "Timeout", "Kind", "Member", "Access", "Guest"]
                : ["TraceParent", "Credential", "Timeout", "Kind", "Member", "Access", "Guest", "Ending"],
            members.Where(p => !p.IsDefined(typeof(UniqueKeyAttribute))).Select(p => p.Name));
    }

    [Theory]
    [MemberData(nameof(Envelopes))]
    public void A_payload_reads_on_either_side_of_the_upgrade(string name, Type alpha3)
    {
        var envelope = Envelope(name);
        var written = JsonSerializer.SerializeToNode(envelope, envelope.GetType(), Args)!.AsObject();

        // An alpha.3 worker reads this payload, the trace and the credential skipped, and writes back exactly what it read.
        var asAlpha3 = JsonSerializer.Deserialize(written.ToJsonString(), alpha3, Args)!;
        var withoutTrace = written.DeepClone().AsObject();
        Assert.True(withoutTrace.Remove("traceParent"));
        Assert.True(withoutTrace.Remove("credential"));
        Assert.True(JsonNode.DeepEquals(withoutTrace, JsonSerializer.SerializeToNode(asAlpha3, alpha3, Args)));

        // An alpha.4 worker reads a job alpha.3 queued: everything as it was, and no trace.
        var queuedBefore = JsonSerializer.Deserialize(withoutTrace.ToJsonString(), envelope.GetType(), Args)!;
        Assert.Null(envelope.GetType().GetProperty("TraceParent")!.GetValue(queuedBefore));
        Assert.Null(envelope.GetType().GetProperty("Credential")!.GetValue(queuedBefore));
        var rewritten = JsonSerializer.SerializeToNode(queuedBefore, envelope.GetType(), Args)!.AsObject();
        rewritten.Remove("traceParent");
        rewritten.Remove("credential");
        Assert.True(JsonNode.DeepEquals(withoutTrace, rewritten));
    }

    [Theory]
    [MemberData(nameof(Envelopes))]
    public void A_timeout_is_skipped_by_a_worker_from_before_it_and_absent_from_a_job_queued_before(string name, Type alpha3)
    {
        _ = alpha3;
        var envelope = Envelope(name);
        // An operation's job with everything alpha.6.7 wrote set, so each is shown to survive the trip.
        var deadline = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        var ending = new JobEnding("notes.discard", 3, "acme", TargetUnscoped: false);
        object timed = envelope switch
        {
            OperationJob job => job with { Timeout = TimeSpan.FromMinutes(10), Deadline = deadline, Ending = ending },
            SealedOperationJob job => job with { Timeout = TimeSpan.FromMinutes(10), Deadline = deadline, Ending = ending },
            ProcessJob job => job with { Timeout = TimeSpan.FromMinutes(10) },
            _ => ((SealedProcessJob)envelope) with { Timeout = TimeSpan.FromMinutes(10) },
        };
        var written = JsonSerializer.SerializeToNode(timed, timed.GetType(), Args)!.AsObject();
        var untimed = name.Contains("Operation", StringComparison.Ordinal) ? typeof(Alpha67OperationJob) : typeof(Alpha67ProcessJob);
        Assert.Equal(untimed == typeof(Alpha67OperationJob), written.ContainsKey("deadline") && written.ContainsKey("ending"));

        // An alpha.6.7 worker skips the member it doesn't know, and reads everything else as written: the job runs, held to the
        // node's timeout.
        var asAlpha67 = JsonSerializer.Deserialize(written.ToJsonString(), untimed, Args)!;
        var withoutTimeout = written.DeepClone().AsObject();
        Assert.True(withoutTimeout.Remove("timeout"));
        Assert.True(JsonNode.DeepEquals(withoutTimeout, JsonSerializer.SerializeToNode(asAlpha67, untimed, Args)));

        // A job alpha.6.7 queued reads with none, and is written back as it was.
        var queuedBefore = JsonSerializer.Deserialize(withoutTimeout.ToJsonString(), envelope.GetType(), Args)!;
        Assert.Null(envelope.GetType().GetProperty("Timeout")!.GetValue(queuedBefore));
        Assert.True(JsonNode.DeepEquals(withoutTimeout, JsonSerializer.SerializeToNode(queuedBefore, envelope.GetType(), Args)));
    }

    [Theory]
    [MemberData(nameof(Envelopes))]
    public void An_enqueuers_kind_is_skipped_by_a_worker_from_before_it_and_absent_from_a_job_queued_before(string name, Type alpha3)
    {
        _ = alpha3;
        var envelope = Envelope(name);
        object kept = envelope switch
        {
            OperationJob job => job with { Kind = SubjectKind.System, Timeout = TimeSpan.FromMinutes(10) },
            SealedOperationJob job => job with { Kind = SubjectKind.System, Timeout = TimeSpan.FromMinutes(10) },
            ProcessJob job => job with { Kind = SubjectKind.System, Timeout = TimeSpan.FromMinutes(10) },
            _ => ((SealedProcessJob)envelope) with { Kind = SubjectKind.System, Timeout = TimeSpan.FromMinutes(10) },
        };
        var written = JsonSerializer.SerializeToNode(kept, kept.GetType(), Args)!.AsObject();
        var before = name.Contains("Operation", StringComparison.Ordinal) ? typeof(Alpha610OperationJob) : typeof(Alpha610ProcessJob);

        // An alpha.6.10 worker skips the member it doesn't know, and runs the job as it would have: recorded as its own principal says.
        var asAlpha610 = JsonSerializer.Deserialize(written.ToJsonString(), before, Args)!;
        var withoutKind = written.DeepClone().AsObject();
        Assert.True(withoutKind.Remove("kind"));
        Assert.True(JsonNode.DeepEquals(withoutKind, JsonSerializer.SerializeToNode(asAlpha610, before, Args)));

        // A job alpha.6.10 queued reads with none, and is written back as it was.
        var queuedBefore = JsonSerializer.Deserialize(withoutKind.ToJsonString(), envelope.GetType(), Args)!;
        Assert.Null(envelope.GetType().GetProperty("Kind")!.GetValue(queuedBefore));
        Assert.True(JsonNode.DeepEquals(withoutKind, JsonSerializer.SerializeToNode(queuedBefore, envelope.GetType(), Args)));
    }

    [Theory]
    [MemberData(nameof(Envelopes))]
    public void A_deliverys_binding_reads_back_as_written_and_a_job_queued_before_it_carries_none(string name, Type alpha3)
    {
        _ = alpha3;
        var envelope = Envelope(name);
        var bound = new DeliveryBound("public.mode_lines/1@scope:acme", null, null, "acme", null);
        object kept = envelope switch
        {
            OperationJob job => job with { Bound = bound },
            SealedOperationJob job => job with { Bound = bound },
            ProcessJob job => job with { Bound = bound },
            _ => ((SealedProcessJob)envelope) with { Bound = bound },
        };
        var written = JsonSerializer.SerializeToNode(kept, kept.GetType(), Args)!.AsObject();
        Assert.Equal(bound, kept.GetType().GetProperty("Bound")!.GetValue(JsonSerializer.Deserialize(written.ToJsonString(), kept.GetType(), Args)));

        // A job queued before it reads with none, and is written back as it was.
        var unbound = JsonSerializer.SerializeToNode(envelope, envelope.GetType(), Args)!.AsObject();
        Assert.False(unbound.ContainsKey("bound"));
        var queuedBefore = JsonSerializer.Deserialize(unbound.ToJsonString(), envelope.GetType(), Args)!;
        Assert.Null(envelope.GetType().GetProperty("Bound")!.GetValue(queuedBefore));
        Assert.True(JsonNode.DeepEquals(unbound, JsonSerializer.SerializeToNode(queuedBefore, envelope.GetType(), Args)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a traceparent")]
    [InlineData("00-00000000000000000000000000000000-0000000000000000-01")]
    public void A_job_with_no_trace_or_one_that_doesnt_parse_links_to_nothing(string? traceParent) =>
        Assert.Equal(default, EnqueuedBy.Read(traceParent));

    [Fact]
    public void A_trace_reads_back_as_the_span_that_enqueued()
    {
        var context = EnqueuedBy.Read(Trace);

        Assert.Equal(("0af7651916cd43dd8448eb211c80319c", "b7ad6b7169203331", true), (context.TraceId.ToHexString(), context.SpanId.ToHexString(), context.IsRemote));
    }

}

/// <summary>A job alpha.3 queued, in the queue alpha.4 works: its key and its run.</summary>
public sealed class JobEnvelopeTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_job_alpha3_queued_still_blocks_its_equal_twin_and_runs_on_an_alpha4_worker()
    {
        var tenant = $"t{Guid.NewGuid():N}";
        var member = new Member($"ada@{tenant}", tenant);
        using var host = Build(work: true);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var once = new CreateNote(Guid.CreateVersion7(), tenant, "once");
        var input = ContractWire.Snapshot(dispatcher.Catalog.Find(typeof(CreateNote))!, once).Value.Wire;

        // As alpha.3's IJobs inserted it: no trace, unique by its args, scheduled so it waits in the queue.
        using (var alpha3 = Alpha3Client())
        {
            var queued = await alpha3.Services.GetRequiredService<IOxbowClient>().InsertAsync(new Alpha3OperationJob("notes.create", input, member.Subject, false),
                new InsertOptions { ScheduledAt = DateTimeOffset.UtcNow.AddHours(1), Unique = new UniqueOptions { ByArgs = true, ByState = LiveStates } }, Ct);
            Assert.False(queued.UniqueSkippedAsDuplicate);
        }

        var twin = await dispatcher.SendAsync(new EnqueueNoteOnce(once.Id, tenant, once.Text), member, Ct);
        Assert.True(twin.Value, "alpha.4 keyed the same work differently from alpha.3, so both would run.");

        // One alpha.3 queued to run now: an alpha.4 worker runs it.
        var now = new CreateNote(Guid.CreateVersion7(), tenant, "now");
        await host.StartAsync(Ct);
        using (var alpha3 = Alpha3Client())
        {
            await alpha3.Services.GetRequiredService<IOxbowClient>().InsertAsync(
                new Alpha3OperationJob("notes.create", ContractWire.Snapshot(dispatcher.Catalog.Find(typeof(CreateNote))!, now).Value.Wire, member.Subject, false),
                cancellationToken: Ct);
        }
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await postgres.CountAsync("select count(*) from notes where id = $1", now.Id) == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "The job alpha.3 queued never ran.");
            await Task.Delay(100, Ct);
        }
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_job_queued_before_the_upgrade_blocks_its_twin_under_the_apps_own_naming()
    {
        // PascalCase on both sides of the upgrade, as an app that set Oxbow's serializer has it.
        var pascal = new JsonSerializerOptions();
        var tenant = $"t{Guid.NewGuid():N}";
        var member = new Member($"ada@{tenant}", tenant);
        using var host = Build(work: false, args: pascal);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var once = new CreateNote(Guid.CreateVersion7(), tenant, "once");
        var input = ContractWire.Snapshot(dispatcher.Catalog.Find(typeof(CreateNote))!, once).Value.Wire;
        using (var before = Alpha3Client(pascal))
        {
            var queued = await before.Services.GetRequiredService<IOxbowClient>().InsertAsync(new Alpha3OperationJob("notes.create", input, member.Subject, false),
                new InsertOptions { ScheduledAt = DateTimeOffset.UtcNow.AddHours(1), Unique = new UniqueOptions { ByArgs = true, ByState = LiveStates } }, Ct);
            Assert.False(queued.UniqueSkippedAsDuplicate);
        }

        var twin = await dispatcher.SendAsync(new EnqueueNoteOnce(once.Id, tenant, once.Text), member, Ct);

        Assert.True(twin.Value, "The envelope's key moved with the upgrade, so both would run.");
    }

    [Fact]
    public async Task A_job_stamped_before_keys_were_partitioned_blocks_its_twin()
    {
        var tenant = $"t{Guid.NewGuid():N}";
        var member = new Member($"ada@{tenant}", tenant);
        using var host = Build(work: false);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var once = new CreateNote(Guid.CreateVersion7(), tenant, "once");
        var input = ContractWire.Snapshot(dispatcher.Catalog.Find(typeof(CreateNote))!, once).Value.Wire;
        // As an install of Levee's first jobs role revision left it: stamped, its key Oxbow's own.
        long id;
        using (var earlier = Alpha3Client())
        {
            id = (await earlier.Services.GetRequiredService<IOxbowClient>().InsertAsync(new OperationJob("notes.create", input, member.Subject, false),
                new InsertOptions { ScheduledAt = DateTimeOffset.UtcNow.AddHours(1), Unique = new UniqueOptions { ByArgs = true, ByState = LiveStates } }, Ct)).Job.Id;
        }
        await postgres.ExecuteAsync($$$"""update oxbow_job set metadata = metadata || '{"levee:by": {"subject": "{{{member.Subject}}}", "system": false, "scope": null, "unscoped": false}}' where id = {{{id}}}""");

        var twin = await dispatcher.SendAsync(new EnqueueNoteOnce(once.Id, tenant, once.Text), member, Ct);

        Assert.True(twin.Value, "A job stamped before keys were partitioned didn't block its twin.");
    }

    [Fact]
    public async Task A_job_queued_before_the_upgrade_blocks_no_other_callers_enqueue()
    {
        var tenant = $"t{Guid.NewGuid():N}";
        var member = new Member($"ada@{tenant}", tenant);
        using var host = Build(work: false);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var once = new CreateNote(Guid.CreateVersion7(), tenant, "once");
        var input = ContractWire.Snapshot(dispatcher.Catalog.Find(typeof(CreateNote))!, once).Value.Wire;
        // Queued before the upgrade by someone else: its envelope names eve, keyed as ada's would be.
        long theirs;
        using (var before = Alpha3Client())
        {
            theirs = (await before.Services.GetRequiredService<IOxbowClient>().InsertAsync(new OperationJob("notes.create", input, member.Subject, false),
                new InsertOptions { ScheduledAt = DateTimeOffset.UtcNow.AddHours(1), Unique = new UniqueOptions { ByArgs = true, ByState = LiveStates } }, Ct)).Job.Id;
        }
        await postgres.ExecuteAsync($"update oxbow_job set args = jsonb_set(args, '{{subject}}', '\"eve@{tenant}\"') where id = {theirs}");

        var mine = await dispatcher.SendAsync(new EnqueueNoteOnce(once.Id, tenant, once.Text), member, Ct);

        Assert.False(mine.Value, "Another caller's job was answered as this one's duplicate.");
        Assert.Equal(2, await postgres.CountAsync("select count(*) from oxbow_job where args->'input'->>'id' = $1", once.Id.ToString()));
    }

    private static readonly IReadOnlyList<JobState> LiveStates = [JobState.Available, JobState.Pending, JobState.Running, JobState.Scheduled, JobState.Retryable];

    private IHost Build(bool work, JsonSerializerOptions? args = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o =>
            {
                if (args is not null)
                {
                    o.JsonSerializerOptions = args;
                }
                if (work)
                {
                    o.Queues["default"] = new QueueOptions { MaxWorkers = 2 };
                }
            })
            .AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    /// <summary>An insert-only Oxbow client outside any operation, for writing a job as an alpha.3 process wrote it.</summary>
    private IHost Alpha3Client(JsonSerializerOptions? args = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.Jobs));
        builder.Services.AddOxbow(o =>
        {
            if (args is not null)
            {
                o.JsonSerializerOptions = args;
            }
        });
        return builder.Build();
    }
}

/// <summary>alpha.3's envelopes, member for member: what it queued, and what its workers read.</summary>
[JobKind("levee_operation")]
internal sealed record Alpha3OperationJob(string Operation, JsonElement Input, string Subject, bool System, string? Scope = null) : IJobArgs;

[JobKind("levee_process")]
internal sealed record Alpha3ProcessJob(string Process, JsonElement Input, string Subject, bool System, string? Scope = null, bool Unscoped = false) : IJobArgs;

/// <summary>An operation's job as alpha.6.7 wrote it: a deadline and an end, no timeout.</summary>
[JobKind("levee_operation")]
internal sealed record Alpha67OperationJob(string Operation, JsonElement Input, string Subject, bool System, string? Scope = null, string? TraceParent = null,
    CredentialKind? Credential = null, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DateTimeOffset? Deadline = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    JobEnding? Ending = null) : IJobArgs;

/// <summary>A process as alpha.6.7 wrote it.</summary>
[JobKind("levee_process")]
internal sealed record Alpha67ProcessJob(string Process, JsonElement Input, string Subject, bool System, string? Scope = null, bool Unscoped = false,
    string? TraceParent = null, CredentialKind? Credential = null) : IJobArgs;

/// <summary>An operation's job as alpha.6.10 wrote it: a timeout, no enqueuer's kind.</summary>
[JobKind("levee_operation")]
internal sealed record Alpha610OperationJob(string Operation, JsonElement Input, string Subject, bool System, string? Scope = null, string? TraceParent = null,
    CredentialKind? Credential = null, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DateTimeOffset? Deadline = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    JobEnding? Ending = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    TimeSpan? Timeout = null) : IJobArgs;

/// <summary>A process as alpha.6.10 wrote it.</summary>
[JobKind("levee_process")]
internal sealed record Alpha610ProcessJob(string Process, JsonElement Input, string Subject, bool System, string? Scope = null, bool Unscoped = false,
    string? TraceParent = null, CredentialKind? Credential = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    TimeSpan? Timeout = null) : IJobArgs;
