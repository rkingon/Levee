using Examples.Contracts;
using Examples.Domain;
using Levee;

namespace Examples.Application;

public interface IReminders : IRepository<Reminder>
{
    void Add(Reminder reminder);

    Task<Reminder?> FindAsync(Guid note, CancellationToken ct);
}

// begin-snippet: job-deadline
internal sealed class ScheduleReminderHandler(IReminders reminders, IJobs jobs) : IOperationHandler<ScheduleReminder, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ScheduleReminder operation, OperationContext context, CancellationToken ct)
    {
        if (await reminders.FindAsync(operation.NoteId, ct) is not null)
        {
            return Unit.Value;
        }
        // A reminder that lands after the morning is no reminder: past the deadline, nothing more of it reaches the vendor.
        var morning = new DateTimeOffset(context.Now.UtcDateTime.Date, TimeSpan.Zero).AddDays(1).AddHours(8);
        var queued = await jobs.EnqueueAsync(new RemindFollowers(operation.NoteId, operation.Tenant, SendId: $"note-reminder:{operation.NoteId}"),
            new JobOptions(RunAt: morning, Queue: "mail", MaxAttempts: 5) { Deadline = morning.AddHours(2) }, ct);
        if (!queued.IsSuccess)
        {
            return queued.Error;
        }
        reminders.Add(Reminder.Schedule(operation.NoteId, operation.Tenant, queued.Value.JobId));
        return Unit.Value;
    }
}
// end-snippet

// begin-snippet: job-cancel
internal sealed class CallOffReminderHandler(IReminders reminders, IJobs jobs) : IOperationHandler<CallOffReminder, Unit>
{
    public async Task<Result<Unit>> HandleAsync(CallOffReminder operation, OperationContext context, CancellationToken ct)
    {
        if (await reminders.FindAsync(operation.NoteId, ct) is not { CalledOff: false } reminder)
        {
            return Unit.Value;
        }
        // The job the reminder kept, cancelled with this write: if the write rolls back, the reminder still goes out.
        await jobs.CancelAsync(reminder.Job, ct);
        reminder.CallOff();
        return Unit.Value;
    }
}
// end-snippet

internal sealed class RemindFollowersHandler(INoteViews views, IMailer mailer) : IOperationHandler<RemindFollowers, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RemindFollowers operation, OperationContext context, CancellationToken ct) =>
        await views.FindAsync(operation.NoteId, ct) is { } note
            ? await mailer.SendAsync(new Mail(operation.Tenant, "A reminder", note.Text), operation.SendId, ct)
            : Unit.Value;
}

// begin-snippet: job-discard-handler
// Sent once for the end Levee recorded, in the job's scope as its caller: it writes, and sends nothing to a vendor.
internal sealed class RecordReminderFailedHandler(INotes notes) : IOperationHandler<RecordReminderFailed, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RecordReminderFailed operation, OperationContext context, CancellationToken ct)
    {
        var told = operation.MayHaveReached ? "may have been mailed" : "wasn't mailed";
        await notes.AddAsync(Note.Create(context.NewId(), operation.Tenant, $"The reminder {told} ({operation.End}, {operation.Code}).", context.Now), ct);
        return Unit.Value;
    }
}
// end-snippet
