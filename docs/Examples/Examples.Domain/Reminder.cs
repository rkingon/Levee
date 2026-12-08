using Levee;

namespace Examples.Domain;

/// <summary>A note's reminder, queued for the morning: the job that mails it is kept, so the write that calls it off can cancel it.</summary>
public sealed class Reminder : IAggregateRoot
{
    private Reminder(Guid id, string tenant, long job)
    {
        Id = id;
        Tenant = tenant;
        Job = job;
    }

    /// <summary>The note's: a note has one reminder.</summary>
    public Guid Id { get; private set; }
    public string Tenant { get; private set; }
    public long Job { get; private set; }
    public bool CalledOff { get; private set; }

    public static Reminder Schedule(Guid note, string tenant, long job) => new(note, tenant, job);

    public void CallOff() => CalledOff = true;
}
