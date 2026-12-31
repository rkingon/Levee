using Microsoft.Extensions.Logging;

namespace Levee.Identity;

/// <summary>
/// The names a member's partitions go by on the consent page and Connected apps: the app's read, sent in each partition the
/// member reaches now (theirs, or under a parent of theirs), never one they've left; the key wherever it isn't answered. A sub-scope's key is its partition's
/// name and the sub-scope, <c>Acme (live)</c>, where its partition is named.
/// </summary>
internal sealed partial class PartitionNames(LeveeIdentityOptions options, Dispatcher dispatcher, ConsentChoices choices, ILogger<PartitionNames> log)
{
    public async Task<IReadOnlyDictionary<string, string>> OfAsync(string subject, IEnumerable<string> partitions, CancellationToken ct)
    {
        var names = partitions.Distinct(StringComparer.Ordinal).ToDictionary(p => p, p => p, StringComparer.Ordinal);
        if (options.ThirdParty?.Names is not { } namer || names.Count == 0)
        {
            return names;
        }
        var named = await NamedAsync(namer, subject, names.Keys.Select(k => new WorkScope(k, ReadOnly: true).Partition!).ToHashSet(StringComparer.Ordinal), ct);
        foreach (var key in names.Keys.ToList())
        {
            var scope = new WorkScope(key, ReadOnly: true);
            if (named.TryGetValue(scope.Partition!, out var name))
            {
                names[key] = scope.Subscope is { } subscope ? $"{name} ({subscope})" : name;
            }
        }
        return names;
    }

    private async Task<Dictionary<string, string>> NamedAsync(LeveeThirdPartyClients.PartitionNamer namer, string subject, HashSet<string> partitions, CancellationToken ct)
    {
        Dictionary<string, string> names = new(StringComparer.Ordinal);
        IReadOnlySet<string> mine;
        try
        {
            mine = await choices.ReachedAsync(subject, partitions, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogUnread(log, e);
            return names;
        }
        foreach (var partition in partitions.Where(mine.Contains))
        {
            var operation = namer.Make(partition);
            // Sent as the system: only ever the declared read, in the partition it names.
            if (operation.GetType() != namer.Operation || ((IScopedOperation)operation).ScopeKey != partition)
            {
                LogMisplaced(log, namer.Operation.Name, partition);
                continue;
            }
            var named = await dispatcher.SendAsync(operation, SignInCaller.Principal, ct);
            if (!named.IsSuccess)
            {
                LogFailed(log, namer.Operation.Name, partition, named.Error.Code, named.Error.Message);
            }
            else if (!string.IsNullOrWhiteSpace(named.Value))
            {
                names[partition] = named.Value.Trim();
            }
        }
        // Read again once named: a partition moved out of their reach as its name was read keeps its key.
        if (names.Count > 0)
        {
            try
            {
                var still = await choices.ReachedAsync(subject, names.Keys, ct);
                foreach (var gone in names.Keys.Where(k => !still.Contains(k)).ToList())
                {
                    names.Remove(gone);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogUnread(log, e);
                names.Clear();
            }
        }
        return names;
    }

    [LoggerMessage(LogLevel.Warning, "A member's partitions couldn't be read to name them; their keys stand in.")]
    private static partial void LogUnread(ILogger logger, Exception exception);

    [LoggerMessage(LogLevel.Error, "{Operation}, made to name partition {Partition}, isn't the declared operation in that partition, so it isn't sent.")]
    private static partial void LogMisplaced(ILogger logger, string operation, string partition);

    [LoggerMessage(LogLevel.Warning, "{Operation} for partition {Partition} answered {Code}: {Message}")]
    private static partial void LogFailed(ILogger logger, string operation, string partition, string code, string message);
}
