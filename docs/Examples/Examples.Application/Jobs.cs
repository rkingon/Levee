using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Examples.Contracts;
using Examples.Domain;
using Levee;

namespace Examples.Application;

[Port]
public interface INoteViews
{
    Task<IReadOnlyList<NoteView>> ListAsync(string tenant, CancellationToken ct);

    Task<NoteView?> FindAsync(Guid id, CancellationToken ct);
}

// begin-snippet: mail-port
/// <summary>A message: to <paramref name="To"/> when it's a person's (a code, an invitation), else to the tenant's own account.</summary>
public sealed record Mail(string Tenant, string Subject, string Body, string? To = null);

// The vendor's, its sends captured under dotnet levee dev; Providers:Mail names another where a run wants one (an outbox).
[Port(SelectedBy = "Providers:Mail")]
public interface IMailer
{
    /// <param name="key">What the vendor answers once: a repeat with the same key sends nothing again.</param>
    Task<Result<Unit>> SendAsync(Mail mail, [SendId] string key, CancellationToken ct);
}
// end-snippet

// begin-snippet: post-note
internal sealed class PostNoteHandler(INotes notes, IJobs jobs, IChangeSignals signals) : IOperationHandler<PostNote, NoteView>
{
    public async Task<Result<NoteView>> HandleAsync(PostNote operation, OperationContext context, CancellationToken ct)
    {
        var note = Note.Create(operation.Id, operation.Tenant, operation.Text, context.Now);
        await notes.AddAsync(note, ct);
        // begin-snippet: job-enqueue
        // Queued in this transaction: if the note rolls back, so does the job. The send id is made here, where the mail is
        // decided: followers hear of a note once, so the note names it.
        var queued = await jobs.EnqueueAsync(new NotifyFollowers(note.Id, note.Tenant, SendId: $"note-posted:{note.Id}"), new JobOptions(Queue: "mail"), ct);
        if (!queued.IsSuccess)
        {
            return queued.Error;
        }
        // end-snippet
        // Delivered to watchers when this commits, never if it rolls back.
        await signals.RaiseAsync("notes.changed", note.Id.ToString(), ct);
        return new NoteView(note.Id, note.Text, note.CreatedAt);
    }
}
// end-snippet

// begin-snippet: job-handler
internal sealed class NotifyFollowersHandler(INoteViews views, IMailer mailer) : IOperationHandler<NotifyFollowers, Unit>
{
    public async Task<Result<Unit>> HandleAsync(NotifyFollowers operation, OperationContext context, CancellationToken ct)
    {
        if (await views.FindAsync(operation.NoteId, ct) is not { } note)
        {
            return Unit.Value;
        }
        // The send id is the job's input, so every delivery of this job sends the same one.
        return await mailer.SendAsync(new Mail(operation.Tenant, "A new note", note.Text), operation.SendId, ct);
    }
}
// end-snippet

// begin-snippet: process
// Its input is stored with the job and read back on every run: beside the process, in the contract language (LEVEE115).
internal sealed record DigestDue(string Tenant, DateOnly Day);

internal sealed class SendDigest : IProcess<DigestDue>
{
    public async Task RunAsync(DigestDue due, ProcessContext context, CancellationToken ct)
    {
        // The input carries its day, and what was done for it is recorded by tenant and day: a second run for a day already
        // sent (an operator's rerun, a second nightly job) stops here.
        var sent = await context.SendAsync(new DigestSent(due.Tenant, due.Day), ct);
        if (!sent.IsSuccess)
        {
            Fail(sent.Error, context);
        }
        if (sent.Value)
        {
            return;
        }
        // Each step is recorded once it succeeds: a later run (a retry, a snooze, a rescue) gets it back, not done again.
        var notes = await context.StepAsync("read the notes", t => context.SendAsync(new ListNotes(due.Tenant), t), ct);
        if (!notes.IsSuccess)
        {
            Fail(notes.Error, context);
        }
        // The send id names the tenant and day, written the same on every worker whatever its culture: the vendor answers a
        // repeat of this send once.
        var day = due.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var digest = new MailDigest(due.Tenant, $"Notes for {day}", string.Join("\n", notes.Value.Select(n => n.Text)), SendId: $"digest:{due.Tenant}:{day}");
        var mailed = await context.StepAsync("mail the digest", t => context.SendAsync(digest, t), ct);
        if (!mailed.IsSuccess)
        {
            Fail(mailed.Error, context);
        }
        var recorded = await context.StepAsync("record the digest",
            t => context.SendAsync(new RecordDigest(due.Tenant, due.Day, notes.Value.Count), t), ct);
        if (!recorded.IsSuccess)
        {
            Fail(recorded.Error, context);
        }
    }

    // A process that returns has completed, so a failure never falls through: an unavailable store or vendor comes back
    // later (a snooze uses no attempt); anything else fails the run, retried until its attempts run out.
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

// begin-snippet: process-start
internal sealed class StartNightlyDigestsHandler(ITenants tenants, IJobs jobs) : IOperationHandler<StartNightlyDigests, int>
{
    public async Task<Result<int>> HandleAsync(StartNightlyDigests operation, OperationContext context, CancellationToken ct)
    {
        var started = 0;
        foreach (var tenant in await tenants.ListAsync(ct))
        {
            // One process per tenant and day, each retried and resumed on its own. Unique skips one still queued; one already
            // done is stopped by its guard.
            var digest = await jobs.StartAsync(new DigestDue(tenant.Key, operation.Day), new JobOptions(MaxAttempts: 5, Unique: true), ct);
            started += digest.Duplicate ? 0 : 1;
        }
        return started;
    }
}
// end-snippet

internal sealed class RerunDigestHandler(IJobs jobs) : IOperationHandler<RerunDigest, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RerunDigest operation, OperationContext context, CancellationToken ct)
    {
        // The same process the nightly run starts: a day already sent stops at its guard.
        await jobs.StartAsync(new DigestDue(operation.Tenant, operation.Day), new JobOptions(MaxAttempts: 5, Unique: true), ct);
        return Unit.Value;
    }
}

[Port]
public interface IDigests
{
    Task<bool> SentAsync(string tenant, DateOnly day, CancellationToken ct);

    /// <summary>Once per tenant and day: recorded again, it changes nothing.</summary>
    Task RecordAsync(string tenant, DateOnly day, int notes, CancellationToken ct);
}

internal sealed class DigestSentHandler(IDigests digests) : IOperationHandler<DigestSent, bool>
{
    public async Task<Result<bool>> HandleAsync(DigestSent operation, OperationContext context, CancellationToken ct) =>
        await digests.SentAsync(operation.Tenant, operation.Day, ct);
}

internal sealed class MailDigestHandler(IMailer mailer) : IOperationHandler<MailDigest, Unit>
{
    public Task<Result<Unit>> HandleAsync(MailDigest operation, OperationContext context, CancellationToken ct) =>
        mailer.SendAsync(new Mail(operation.Tenant, operation.Subject, operation.Body), operation.SendId, ct);
}

internal sealed class RecordDigestHandler(IDigests digests) : IOperationHandler<RecordDigest, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RecordDigest operation, OperationContext context, CancellationToken ct)
    {
        await digests.RecordAsync(operation.Tenant, operation.Day, operation.Notes, ct);
        return Unit.Value;
    }
}
