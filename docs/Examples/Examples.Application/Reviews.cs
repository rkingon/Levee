using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Examples.Contracts;
using Examples.Domain;
using Levee;

namespace Examples.Application;

// begin-snippet: job-timeout
internal sealed class ReviewYearHandler(IJobs jobs) : IOperationHandler<ReviewYear, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ReviewYear operation, OperationContext context, CancellationToken ct)
    {
        // A year of notes takes minutes to summarize: the run is held to its own half hour, not the node's minute.
        await jobs.StartAsync(new YearDue(operation.Tenant, operation.Year), new JobOptions(MaxAttempts: 3, Unique: true) { Timeout = TimeSpan.FromMinutes(30) }, ct);
        return Unit.Value;
    }
}
// end-snippet

// begin-snippet: process-discard
// Started from the tenant's own operation, so its end is recorded in the tenant, as the member who asked: once its attempts are
// spent, the tenant is told once that its review didn't go out, or may have.
internal sealed record YearDue(string Tenant, int Year) : IDiscardedAs<RecordReviewFailed>
{
    public RecordReviewFailed Discarded(JobDiscarded discarded) => new(Tenant, Year, discarded.End, discarded.ErrorCode, discarded.MayHaveReached);
}

internal sealed class RecordReviewFailedHandler(INotes notes) : IOperationHandler<RecordReviewFailed, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RecordReviewFailed operation, OperationContext context, CancellationToken ct)
    {
        var told = operation.MayHaveReached ? "may have been mailed" : "wasn't mailed";
        await notes.AddAsync(Note.Create(context.NewId(), operation.Tenant, $"The review of {operation.Year} {told} ({operation.End}, {operation.Code}).", context.Now), ct);
        return Unit.Value;
    }
}
// end-snippet

// begin-snippet: job-heartbeat
internal sealed class ReviewTheYear : IProcess<YearDue>
{
    public async Task RunAsync(YearDue due, ProcessContext context, CancellationToken ct)
    {
        var notes = await context.StepAsync("read the notes", t => context.SendAsync(new ListNotes(due.Tenant), t), ct);
        if (!notes.IsSuccess)
        {
            Fail(notes.Error, context);
        }
        // Minutes of work that sends nothing: it tells the queue it's alive as it goes, so a live run isn't rescued.
        var review = await context.StepAsync("summarize the year", async t =>
        {
            var text = new StringBuilder();
            foreach (var (note, i) in notes.Value.Select((n, i) => (n, i)))
            {
                if (i % 1000 == 0)
                {
                    await context.HeartbeatAsync(t);
                }
                text.AppendLine(note.Text);
            }
            return Result<string>.Success(text.ToString());
        }, ct);
        if (!review.IsSuccess)
        {
            Fail(review.Error, context);
        }
        var year = due.Year.ToString(CultureInfo.InvariantCulture);
        var mailed = await context.StepAsync("mail the review",
            t => context.SendAsync(new MailDigest(due.Tenant, $"Your {year}", review.Value, SendId: $"review:{due.Tenant}:{year}"), t), ct);
        if (!mailed.IsSuccess)
        {
            Fail(mailed.Error, context);
        }
    }

    [DoesNotReturn]
    private static void Fail(Error error, ProcessContext context)
    {
        if (error.Kind == ErrorKind.Unavailable)
        {
            context.Snooze(error.RetryAfter ?? TimeSpan.FromMinutes(5));
        }
        throw new InvalidOperationException($"{error.Code}: {error.Message}");
    }
}
// end-snippet
