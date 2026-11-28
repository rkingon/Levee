using System.Text.Json.Serialization;

namespace Levee.Http;

/// <summary>
/// On a typed provider client: the vendor it speaks for, by the name its calls are logged and traced under, and how the
/// vendor names members on the wire. The class is the vendor's API as the vendor writes it (its records and actions): it
/// takes <see cref="ProviderClient{TClient}"/> of itself, is registered with
/// <see cref="LeveeProviderServiceCollectionExtensions.AddLeveeProvider{TClient}"/>, and the adapter that takes it maps its
/// records into the app's own types, so none of the vendor's leaves the adapter.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ProviderAttribute(string name) : Attribute
{
    public string Name { get; } = name;

    /// <summary>The vendor's naming of members (snake_case, say) where a record's <c>[JsonPropertyName]</c> doesn't say; camelCase when unset.</summary>
    public JsonKnownNamingPolicy Naming { get; set; }
}

/// <summary>
/// On a method of a typed provider client: one of the vendor's actions, and why sending it again does nothing twice.
/// Every action is sent again, by Levee's retries, a job's, a process's next run, or a run after a crash, since each of
/// them runs at least once; so an action is either harmless to repeat by nature or keyed, and there's no third kind to
/// hold to one send. The method that sends is the action it sends as: no call restates it.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ProviderActionAttribute(string name, Repeats repeats) : Attribute
{
    public string Name { get; } = name;

    public Repeats Repeats { get; } = repeats;

    /// <summary>
    /// The header a <see cref="Repeats.ByKey"/> action sends its key in, when the vendor doesn't take the IETF's
    /// <c>Idempotency-Key</c>. Not for an action that repeats safely, which sends none.
    /// </summary>
    public string? KeyHeader { get; set; }
}

/// <summary>Why sending a vendor's action again does nothing twice.</summary>
public enum Repeats
{
    /// <summary>By what it is: a read, or a write that lands the same state however often it's sent (an upsert by the caller's id).</summary>
    Safely,

    /// <summary>
    /// By the vendor's idempotency key it carries (<see cref="ProviderRequest.WithIdempotencyKey"/>), taken from what the
    /// operation was asked (an order's id), so every send of it, from every run, carries the same key and the vendor acts once.
    /// Sent only from an operation declaring <see cref="Effects.External"/>.
    /// </summary>
    ByKey,
}
