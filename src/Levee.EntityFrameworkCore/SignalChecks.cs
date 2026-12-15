namespace Levee.EntityFrameworkCore;

/// <summary>What raising or watching a change signal refuses, as it's asked: each a bug, thrown with its fix.</summary>
internal static class SignalChecks
{
    private const string Area = "Subscriptions";

    public static readonly RunTimeCheck OutsideOperation = new(Area,
        "{0} was raised outside an operation, and a signal is sent with the operation's transaction. Fix: raise it from the handler of the "
        + "operation that changed what it names.");

    public static readonly RunTimeCheck FromRead = new(Area,
        "{0} was raised by {1}, which declares no write: a signal says a write changed what it names. Fix: raise it from the operation that writes the "
        + "change, which declares Effects.Write.");

    public static readonly RunTimeCheck IntoAnotherScope = new(Area,
        "{0} raised {1} into another scope: only a platform operation names one. Fix: raise it with no scope, RaiseAsync(kind, key, ct), "
        + "into the operation's own.");

    public static readonly RunTimeCheck PlatformWithoutScope = new(Area,
        "{0} is a platform operation raising {1} with no scope, which would reach every unscoped watcher and none of the scope whose rows "
        + "changed. Fix: name it: RaiseAsync(kind, key, scope, ct), once for each scope it changed.");

    public static readonly RunTimeCheck WatchOutsideSubscription = new(Area,
        "{0} is watched from a subscription's handler, which the dispatcher scopes: there's none streaming here. Fix: call WatchAsync from "
        + "the ISubscriptionHandler's SubscribeAsync.");

    public static readonly RunTimeCheck Kind = new(Area,
        "'{0}' isn't a signal kind. Fix: lowercase segments joined by dots, as notes.changed.");

    public static readonly RunTimeCheck KeyTooLong = new(Area,
        "A signal's key is at most 200 characters: it names what changed, not what it is. Fix: key it by the row's id, and read the row again.");
}
