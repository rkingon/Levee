using Levee;

namespace Examples.Domain;

/// <summary>One of the platform's own operators, by the subject they sign in as: added by an operator, the first by the Tool.</summary>
public sealed class OperatorAccount : IAggregateRoot
{
    private OperatorAccount(Guid id, string subject, DateTimeOffset addedAt)
    {
        Id = id;
        Subject = subject;
        AddedAt = addedAt;
    }

    public Guid Id { get; private set; }
    public string Subject { get; private set; }
    public DateTimeOffset AddedAt { get; private set; }

    public static OperatorAccount Add(Guid id, string subject, DateTimeOffset now) => new(id, subject, now);
}
