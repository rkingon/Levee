// fires: LEVEE130
// role: Application
using Examples.Contracts;
using Levee;

namespace Examples.Wrong.Levee130;

[Port]
public interface IFollowerMail
{
    Task<Result<Unit>> SendAsync(Guid note, string tenant, [SendId] string sendId, CancellationToken ct);
}

internal sealed class NotifyFollowersHandler(IFollowerMail mail) : IOperationHandler<NotifyFollowers, Unit>
{
    // begin-snippet: key-made-where-sent
    // Wrong: the send id made where it's sent, of the note alone. Whether followers hear once per note or once per edit is
    // the decision of the operation that queued this, which this handler can't see: an edit's mail would be the first's.
    public Task<Result<Unit>> HandleAsync(NotifyFollowers operation, OperationContext context, CancellationToken ct) =>
        mail.SendAsync(operation.NoteId, operation.Tenant, $"note-posted:{operation.NoteId}", ct);
    // end-snippet
}
