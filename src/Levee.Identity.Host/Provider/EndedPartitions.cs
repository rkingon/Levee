namespace Levee.Identity;

/// <summary>
/// Whether a partition has ended: what a token bound to one is held to as it's used, its consent kept as a record. Throws where
/// it can't be read, so a caller refuses rather than pass what it couldn't check.
/// </summary>
internal interface IEndedPartitions
{
    Task<bool> EndedAsync(string partition, CancellationToken ct);
}

/// <summary>
/// The partition's tombstone (<c>levee_partition_ended</c>), read as any read unit in it reads it: at its key, whose opening
/// fence refuses an ended partition (<see cref="LeveeErrors.PartitionEnded"/>) in the unit's own snapshot, so an ending still
/// under way is seen from its commit on. An installation from before partitions could end fences nothing, and none has ended there.
/// </summary>
internal sealed class TombstoneEndedPartitions(Dispatcher dispatcher) : IEndedPartitions
{
    public async Task<bool> EndedAsync(string partition, CancellationToken ct)
    {
        var opened = await dispatcher.InUnitOrRefusedAsync(new WorkScope(partition, ReadOnly: true), SignInCaller.Principal, "a partition's ending",
            (_, _) => Task.FromResult(true), ct);
        return opened.IsSuccess ? false
            : opened.Error.Code == LeveeErrors.PartitionEnded ? true
            : throw new InvalidOperationException($"Whether the partition {partition} has ended couldn't be read: {opened.Error.Code}.");
    }
}
