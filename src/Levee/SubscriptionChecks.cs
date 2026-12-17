namespace Levee;

/// <summary>What a resumable subscription's handler is refused as it streams.</summary>
internal static class SubscriptionChecks
{
    private const string Area = "Subscriptions";

    public static readonly RunTimeCheck ResetOpeningAnew = new(Area,
        "{0}'s handler yielded Resumable.Reset as the stream opened anew, where there's no position to discard: a reset says a replay "
        + "can't bring the reader's position forward. Fix: yield it from what ResumeAsync answered, as its replay finds a gap; opening "
        + "anew, yield what is, then Resumable.At(<yourPosition>).");
}
