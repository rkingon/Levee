using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;

namespace Levee.Oxbow;

/// <summary>
/// Staff's reach into the queue, from Levee's admin operations' handlers alone, in the operation's own transaction: what a
/// person may see of each job, and a retry or a cancel of the very execution they saw. Never a job's arguments, nor what an
/// error said: its end, its exception's type and Levee's own code and trace.
/// </summary>
internal sealed partial class JobsAdmin(CurrentOperation current, IServiceProvider services, JobTable table)
{
    private const string Area = "the queue";

    private string Function(string name) => $"public.levee_{Prefix}admin_{name}";

    private string Prefix => table.Cancel["public.levee_".Length..^"cancel_job".Length];

    public async Task<IReadOnlyList<AdminJobRow>> ListAsync(IReadOnlyCollection<AdminJobState>? states, string? queue, string? target, long? before, int take,
        string operation, CancellationToken ct)
    {
        var rows = await CallAsync(operation, write: false, $"select r::text from {Function("jobs")}(@states, @queue, @target, @before, @take) r", c =>
        {
            c.Parameters.Add(new NpgsqlParameter("states", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = states is null ? DBNull.Value : states.Select(StateName).ToArray() });
            c.Parameters.Add(new NpgsqlParameter("queue", NpgsqlDbType.Text) { Value = (object?)queue ?? DBNull.Value });
            c.Parameters.Add(new NpgsqlParameter("target", NpgsqlDbType.Text) { Value = (object?)target ?? DBNull.Value });
            c.Parameters.Add(new NpgsqlParameter("before", NpgsqlDbType.Bigint) { Value = (object?)before ?? DBNull.Value });
            c.Parameters.Add(new NpgsqlParameter<int>("take", Math.Clamp(take, 1, StaffAdmin.MostPage)));
        }, ct);
        return [.. rows.Select(r => Row(r, errors: false))];
    }

    public async Task<AdminJobRow?> InspectAsync(long job, string operation, CancellationToken ct)
    {
        var rows = await CallAsync(operation, write: false, $"select {Function("job")}(@job)::text", c => c.Parameters.Add(new NpgsqlParameter<long>("job", job)), ct);
        return rows is [{ } row] ? Row(row, errors: true) : null;
    }

    public async Task<JobRetried> RetryAsync(long job, DateTimeOffset? attemptedAt, string operation, CancellationToken ct)
    {
        var answer = await ChangeAsync("retry", job, attemptedAt, operation, ct);
        return answer switch
        {
            "retried" => JobRetried.Retried,
            "moved" => JobRetried.Moved,
            "running" => JobRetried.Running,
            "waiting" => JobRetried.Waiting,
            "completed" => JobRetried.Completed,
            "ended" => JobRetried.Ended,
            "spent" => JobRetried.Spent,
            "duplicate" => JobRetried.Duplicate,
            _ => JobRetried.NotFound,
        };
    }

    public async Task<JobAdminCancelled> CancelAsync(long job, DateTimeOffset? attemptedAt, string operation, CancellationToken ct)
    {
        var answer = await ChangeAsync("cancel", job, attemptedAt, operation, ct);
        return answer switch
        {
            "waiting" => JobAdminCancelled.Waiting,
            "running" => JobAdminCancelled.Running,
            "moved" => JobAdminCancelled.Moved,
            "finished" => JobAdminCancelled.Finished,
            _ => JobAdminCancelled.NotFound,
        };
    }

    private async Task<string?> ChangeAsync(string change, long job, DateTimeOffset? attemptedAt, string operation, CancellationToken ct)
    {
        var rows = await CallAsync(operation, write: true, $"select {Function(change)}(@job, @attempted)", c =>
        {
            c.Parameters.Add(new NpgsqlParameter<long>("job", job));
            c.Parameters.Add(new NpgsqlParameter("attempted", NpgsqlDbType.TimestampTz) { Value = attemptedAt is { } at ? at.ToUniversalTime() : DBNull.Value });
        }, ct);
        return rows is [var answer] ? answer : null;
    }

    private async Task<List<string?>> CallAsync(string operation, bool write, string sql, Action<NpgsqlCommand> parameters, CancellationToken ct)
    {
        StaffAdmin.Running(current, Area, operation, write);
        if (services.GetService(typeof(IAmbientTransaction)) is not IAmbientTransaction { Current: ({ } connection, { } transaction) })
        {
            throw new InvalidOperationException(StaffAdmin.OutsideHandler.Format(Area, operation));
        }
        try
        {
            return await StaffAdmin.MarkedAsync(connection, transaction, async () =>
            {
                await using var command = new NpgsqlCommand(sql, (NpgsqlConnection)connection, (NpgsqlTransaction)transaction);
                parameters(command);
                var rows = new List<string?>();
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    rows.Add(reader.IsDBNull(0) ? null : reader.GetString(0));
                }
                return rows;
            }, ct);
        }
        catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.UndefinedFunction)
        {
            throw new InvalidOperationException(JobChecks.AdminUngranted.Format(operation), e);
        }
    }

    private static string StateName(AdminJobState state) => state switch
    {
        AdminJobState.Available => "available",
        AdminJobState.Scheduled => "scheduled",
        AdminJobState.Pending => "pending",
        AdminJobState.Running => "running",
        AdminJobState.Retryable => "retryable",
        AdminJobState.Completed => "completed",
        AdminJobState.Cancelled => "cancelled",
        AdminJobState.Discarded => "discarded",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    private static AdminJobState StateOf(string? state) => state switch
    {
        "available" => AdminJobState.Available,
        "scheduled" => AdminJobState.Scheduled,
        "pending" => AdminJobState.Pending,
        "running" => AdminJobState.Running,
        "retryable" => AdminJobState.Retryable,
        "completed" => AdminJobState.Completed,
        "cancelled" => AdminJobState.Cancelled,
        "discarded" => AdminJobState.Discarded,
        _ => AdminJobState.Unknown,
    };

    private static AdminJobEnd? EndOf(string? ended) => ended switch
    {
        null => null,
        "succeeded" => AdminJobEnd.Succeeded,
        "pending_discard" => AdminJobEnd.DiscardPending,
        "discarded" => AdminJobEnd.Discarded,
        "discard_refused" => AdminJobEnd.DiscardRefused,
        _ => AdminJobEnd.Unknown,
    };

    private static AdminJobRow Row(string? json, bool errors)
    {
        using var document = JsonDocument.Parse(json!);
        var row = document.RootElement;
        string? Text(string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        DateTimeOffset? At(string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetDateTimeOffset() : null;
        var kind = Text("kind") ?? "";
        var targeted = row.GetProperty("targeted").GetBoolean();
        var target = row.TryGetProperty("target", out var t) ? t : default;
        var by = Text("by_subject");
        var failures = row.GetProperty("errors") switch
        {
            { ValueKind: JsonValueKind.Array } all => all.EnumerateArray().Select(Failure).OfType<AdminJobError>().ToList(),
            { ValueKind: JsonValueKind.Object } last => Failure(last) is { } one ? [one] : [],
            _ => [],
        };
        return new AdminJobRow(row.GetProperty("id").GetInt64(), Kinds.Contains(kind) ? kind : null, Name(kind, Text("name")), Text("queue") ?? "",
            StateOf(Text("state")), row.GetProperty("attempt").GetInt32(), row.GetProperty("max_attempts").GetInt32(), At("created_at")!.Value,
            At("scheduled_at")!.Value, At("attempted_at"), At("finalized_at"),
            !targeted ? AdminJobTarget.Unrecorded : target.ValueKind == JsonValueKind.String ? (target.GetString() == "" ? AdminJobTarget.NoOne : AdminJobTarget.Scope) : AdminJobTarget.Platform,
            targeted && target.ValueKind == JsonValueKind.String && target.GetString() is { Length: > 0 } key ? key : null,
            by, row.TryGetProperty("by_system", out var system) && system.ValueKind == JsonValueKind.True,
            row.GetProperty("cancel_requested").GetBoolean(), EndOf(Text("ended")), errors ? failures : [], errors ? null : failures.FirstOrDefault());
    }

    /// <summary>An attempt's error as Oxbow kept it, read down to what Levee wrote there: never the text a handler or a library threw.</summary>
    private static AdminJobError? Failure(JsonElement error)
    {
        if (error.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        var told = JobFailures.Read(error.TryGetProperty("error", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null);
        return new AdminJobError(error.TryGetProperty("attempt", out var attempt) && attempt.ValueKind == JsonValueKind.Number ? attempt.GetInt32() : 0,
            error.TryGetProperty("at", out var at) && at.ValueKind == JsonValueKind.String && at.TryGetDateTimeOffset(out var when) ? when : null,
            told.End switch
            {
                JobFailures.Ended.Rescued => AdminJobEnded.Rescued,
                JobFailures.Ended.TimedOut => AdminJobEnded.TimedOut,
                JobFailures.Ended.Cancelled => AdminJobEnded.Cancelled,
                _ => AdminJobEnded.Threw,
            },
            told.Exception, told.Code, told.Trace);
    }

    private static readonly string[] Kinds = ["levee_operation", "levee_operation_sealed", "levee_process", "levee_process_sealed"];

    /// <summary>What a job runs, held to the shape Levee writes there; a periodic job of Levee's own is named by its kind.</summary>
    private static string? Name(string kind, string? name)
    {
        if (name is null)
        {
            return LeveeKind().IsMatch(kind) && !Kinds.Contains(kind) ? kind : null;
        }
        var shown = kind.StartsWith("levee_process", StringComparison.Ordinal) && name.IndexOf(", ", StringComparison.Ordinal) is var at and > 0 ? name[..at] : name;
        return (kind.StartsWith("levee_process", StringComparison.Ordinal) ? ProcessName() : OperationName()).IsMatch(shown) ? shown : null;
    }

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.]{0,199}$", RegexOptions.CultureInvariant)]
    private static partial Regex OperationName();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.+`]{0,299}$", RegexOptions.CultureInvariant)]
    private static partial Regex ProcessName();

    [GeneratedRegex(@"^levee[a-z0-9_\-:]{0,120}$", RegexOptions.CultureInvariant)]
    private static partial Regex LeveeKind();
}

internal sealed record AdminJobRow(long Id, string? Kind, string? Name, string Queue, AdminJobState State, int Attempt, int MaxAttempts, DateTimeOffset CreatedAt,
    DateTimeOffset ScheduledAt, DateTimeOffset? AttemptedAt, DateTimeOffset? FinalizedAt, AdminJobTarget Target, string? Scope, string? EnqueuedBy,
    bool EnqueuedBySystem, bool CancelRequested, AdminJobEnd? Ended, IReadOnlyList<AdminJobError> Errors, AdminJobError? LastError);

internal sealed record AdminJobError(int Attempt, DateTimeOffset? At, AdminJobEnded Ended, string? Exception, string? Code, string? Trace);

internal enum AdminJobState
{
    Unknown,
    Available,
    Scheduled,
    Pending,
    Running,
    Retryable,
    Completed,
    Cancelled,
    Discarded,
}

internal enum AdminJobTarget
{
    Unrecorded,
    Platform,
    NoOne,
    Scope,
}

internal enum AdminJobEnd
{
    Unknown,
    Succeeded,
    DiscardPending,
    Discarded,
    DiscardRefused,
}

internal enum AdminJobEnded
{
    Threw,
    Rescued,
    TimedOut,
    Cancelled,
}

internal enum JobRetried
{
    NotFound,
    Retried,
    Moved,
    Running,
    Waiting,
    Completed,
    Ended,
    Spent,
    Duplicate,
}

internal enum JobAdminCancelled
{
    NotFound,
    Waiting,
    Running,
    Moved,
    Finished,
}
