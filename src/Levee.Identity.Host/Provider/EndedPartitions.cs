namespace Levee.Identity;

/// <summary>Whether a partition has ended: what a token bound to one is held to as it's used, its consent kept as a record.</summary>
internal interface IEndedPartitions
{
    Task<bool> EndedAsync(string partition, CancellationToken ct);
}

// TODO(W1): read levee_partition_ended once the partition's ending merges into release/account-deletion.
internal sealed class NoEndedPartitions : IEndedPartitions
{
    public Task<bool> EndedAsync(string partition, CancellationToken ct) => Task.FromResult(false);
}
