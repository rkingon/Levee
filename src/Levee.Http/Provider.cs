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
[Brief("A vendor's API over HTTP",
    Shape = "A typed provider client in its adapter: a class marked [Provider(\"name\")] taking ProviderClient<itself>, each action a method marked [ProviderAction] by what it does at the vendor (Acts.Reads, Acts.Idempotently or Acts.ByKey), its records mapped into the app's own types. Never an HttpClient of its own.",
    Index = "a `[Provider(\"name\")]` class taking `ProviderClient<itself>`",
    Doc = "docs/providers.md#The typed client")]
public sealed class ProviderAttribute(string name) : Attribute
{
    public string Name { get; } = name;

    /// <summary>The vendor's naming of members (snake_case, say) where a record's <c>[JsonPropertyName]</c> doesn't say; camelCase when unset.</summary>
    public JsonKnownNamingPolicy Naming { get; set; }
}

/// <summary>
/// On a method of a typed provider client: one of the vendor's actions, and what it does at the vendor. Every action is sent
/// again, by Levee's retries, a job's, a process's next run, or a run after a crash, since each of them runs at least once,
/// so what an action does is something a repeat does nothing twice to: there's no kind to hold to one send. The method that
/// sends is the action it sends as: no call restates it.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
[Brief("A vendor call that's billed per request",
    Shape = "[ProviderAction(..., Billed = true)], and SendIdHeader = \"...\" where the vendor takes a request's id: Levee records each send before it leaves, in a transaction of its own under the operation's scope, and its outcome after, so neither a rollback nor a crash mid-send loses a charge; read them back with IBilledSends. Sent only from an operation's handler; a test of the adapter alone registers services.AddLeveeBilledSendRecorder() (Levee.Testing) and asserts its Sends, and a pipeline test fakes the vendor's wire (services.AddLeveeVendorWire(\"<provider>\")) and reads IBilledSends: a development stand-in adapter never reaches Levee.Http, so a test through it proves no send was recorded. Sent again within the call only after an attempt that failed before it reached the wire; one the vendor may have answered comes back transient, for its caller to decide. A send whose credential the vendor refused keeps Failure provider.credential_refused, and the send Levee makes again after it names it, BilledSend.RetryOf. No record of the app's own.",
    Index = "`[ProviderAction(..., Billed = true)]`: Levee records each send before it leaves, read back with `IBilledSends`",
    Doc = "docs/providers.md#A send the vendor bills for")]
[Brief("A vendor call that acts once per send the app decides on (a charge each billing period, a message each event that calls for one)",
    Shape = "[ProviderAction(\"name\", Acts.ByKey)], keyed by a send id it takes as a parameter: WithIdempotencyKey(sendId). The key names each distinct send the app means: give each intended send its own stable key, made of what durably names it (the subscription and its billing period, the id of the event that calls for a message) and copied into the input of the job that sends by the operation that decides to send, so every rerun of one send repeats it (a job's retry, a run after a crash) and the next send gets its own; the handler that calls the port passes operation.SendId through, never builds a key of the entity's id where it sends; context.NewId() only in an operation that runs once, held by an idempotency key (its caller's, or the one a process's step sends it under); the entity's id alone only for an action meant once per entity, ever.",
    Index = "`[ProviderAction(\"name\", Acts.ByKey)]` keyed `WithIdempotencyKey(sendId)`: each intended send its own stable key in the job's input (the subscription and its billing period, the event's id); the entity's id alone only for an action meant once per entity, ever",
    Doc = "docs/providers.md#What a key names")]
[Brief("A vendor that reads an action's idempotency key from a query parameter or a member of the body, not a header",
    Shape = "[ProviderAction(\"name\", Acts.ByKey, KeyQuery = \"<your_key_parameter>\")], and WithIdempotencyKey(sendId) puts the key there; or KeyMember = \"<your_key_member>\", the body's top-level member as the wire names it, which the body carries equal to the key WithIdempotencyKey(sendId) is handed. One of KeyHeader, KeyQuery, KeyMember, where the vendor's reference documents the key for that endpoint; never the key set by WithQuery, written into the path, or a body that doesn't carry it.",
    Index = "`[ProviderAction(..., Acts.ByKey, KeyQuery = \"...\")]` or `KeyMember = \"...\"`: the key where the vendor reads it",
    Doc = "docs/providers.md#Where the key goes")]
public sealed class ProviderActionAttribute(string name, Acts acts) : Attribute
{
    public string Name { get; } = name;

    public Acts Acts { get; } = acts;

    /// <summary>
    /// The header an <see cref="Acts.ByKey"/> action sends its key in, when the vendor doesn't take the IETF's
    /// <c>Idempotency-Key</c>. Not for any other action, which sends none; one place of the three.
    /// </summary>
    public string? KeyHeader { get; set; }

    /// <summary>
    /// The query parameter an <see cref="Acts.ByKey"/> action sends its key in, where the vendor reads it there:
    /// <see cref="ProviderRequest.WithIdempotencyKey"/> adds it, and nothing else may name it. One place of the three.
    /// </summary>
    public string? KeyQuery { get; set; }

    /// <summary>
    /// The top-level member of its body, as the wire names it, an <see cref="Acts.ByKey"/> action's key is in, where the
    /// vendor reads it there: the body carries it, equal to the key <see cref="ProviderRequest.WithIdempotencyKey"/> is
    /// handed, and every attempt sends that body unchanged. One place of the three.
    /// </summary>
    public string? KeyMember { get; set; }

    /// <summary>
    /// The vendor charges for every send it receives (a lookup billed per call), whatever the action does. Each send is
    /// recorded before it leaves, in a transaction of its own, and its outcome after (<see cref="IBilledSends"/>); Levee's
    /// retries send it again only after an attempt that failed before the wire (a provider's handler), since each one handed
    /// to the wire may have been a charge.
    /// </summary>
    public bool Billed { get; set; }

    /// <summary>
    /// The header a <see cref="Billed"/> action sends its send id in (<c>X-Request-Id</c>, say), when the vendor takes one and
    /// names it on its invoice or its logs: the id its record is kept under, so the two are matched. Not for an action that
    /// isn't billed.
    /// </summary>
    public string? SendIdHeader { get; set; }
}

/// <summary>
/// What a vendor's action does there, so why sending it again does nothing twice. Only <see cref="Reads"/> is sent outside
/// the handler of an operation declaring <see cref="Effects.External"/>: the others change the vendor's state, which is what
/// that declaration says of an operation.
/// </summary>
public enum Acts
{
    /// <summary>Changes nothing at the vendor (a lookup, a quote, a translation): sent again, it reads again.</summary>
    Reads,

    /// <summary>
    /// Changes the vendor's state to the same state however often it's sent (an upsert by the caller's id, a delete by id).
    /// Sent only from an operation declaring <see cref="Effects.External"/>.
    /// </summary>
    Idempotently,

    /// <summary>
    /// Changes the vendor's state, held by the vendor to the idempotency key it carries
    /// (<see cref="ProviderRequest.WithIdempotencyKey"/>), taken from what the operation was asked, so every send of it,
    /// from every run, carries the same key and the vendor acts once. The key names one send the app means: a send id the
    /// operation that decided to send made and kept, since two sends about one thing are two acts. Sent only from an
    /// operation declaring <see cref="Effects.External"/>.
    /// </summary>
    ByKey,
}
