using Microsoft.Extensions.Logging;

namespace Levee.Identity;

/// <summary>
/// The names a member's parents go by on the consent page and Connected apps: the app's read (<c>t.ParentNames</c>), sent at each
/// parent's level as a <see cref="ParentNamer"/> held to that parent and that read, for a parent the member belongs to now. A parent
/// it doesn't name is left out: its key is never shown, and the page says <see cref="Unnamed"/> instead.
/// </summary>
internal sealed partial class ParentNames(LeveeIdentityOptions options, Dispatcher dispatcher, ConsentChoices choices, ILogger<ParentNames> log)
{
    /// <summary>What a parent is called where the app names none: never its key.</summary>
    public const string Unnamed = "An organization you belong to";

    public async Task<IReadOnlyDictionary<string, string>> OfAsync(string subject, IReadOnlyCollection<string> parents, CancellationToken ct)
    {
        Dictionary<string, string> names = new(StringComparer.Ordinal);
        if (options.ThirdParty?.ParentNamer is not { } namer || parents.Count == 0)
        {
            return names;
        }
        IReadOnlySet<string> mine;
        try
        {
            mine = await choices.ParentsAsync(subject, parents, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogUnread(log, e);
            return names;
        }
        foreach (var parent in parents.Distinct(StringComparer.Ordinal).Where(mine.Contains))
        {
            var operation = namer.Make(parent);
            // Sent held to the declared read at the parent it names: never another read, or another parent.
            if (operation.GetType() != namer.Operation || ((IParentScopedOperation)operation).ParentKey != parent)
            {
                LogMisplaced(log, namer.Operation.Name);
                continue;
            }
            var named = await dispatcher.SendAsync(operation, new ParentNamer(namer.Operation, parent), ct);
            if (!named.IsSuccess)
            {
                LogFailed(log, namer.Operation.Name, named.Error.Code, named.Error.Message);
            }
            else if (!string.IsNullOrWhiteSpace(named.Value))
            {
                names[parent] = named.Value.Trim();
            }
        }
        // Read again once named: a parent the member left as its name was read is named no longer.
        if (names.Count > 0)
        {
            try
            {
                var still = await choices.ParentsAsync(subject, names.Keys, ct);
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

    [LoggerMessage(LogLevel.Warning, "A member's organizations couldn't be read to name them; the page says \"" + Unnamed + "\".")]
    private static partial void LogUnread(ILogger logger, Exception exception);

    // Neither the parent's key nor the operation's input is logged: a parent's key is what the page never shows.
    [LoggerMessage(LogLevel.Error, "{Operation}, made to name a parent, isn't the declared operation at that parent, so it isn't sent.")]
    private static partial void LogMisplaced(ILogger logger, string operation);

    [LoggerMessage(LogLevel.Warning, "{Operation} naming a parent answered {Code}: {Message}")]
    private static partial void LogFailed(ILogger logger, string operation, string code, string message);
}
