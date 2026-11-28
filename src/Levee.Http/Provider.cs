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
/// On a method of a typed provider client: one of the vendor's actions, and whether it's safe to repeat. Only an action
/// declared safe is sent again after a transient failure, and only its failures that may have reached the vendor are
/// transient (a job tries them again). Whether a repeat does it twice is the vendor's contract, so it's declared once, here,
/// and the method that sends is the action it sends as: no call restates it.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ProviderActionAttribute(string name) : Attribute
{
    public string Name { get; } = name;

    /// <summary>Sending it again does nothing twice: a read, an upsert by key, a write the vendor holds to an idempotency key it's sent.</summary>
    public bool SafeToRepeat { get; set; }
}
