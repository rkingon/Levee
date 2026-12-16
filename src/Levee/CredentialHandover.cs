using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee;

/// <summary>
/// Hands a sealed credential to an adapter marked <see cref="AdapterAttribute.TakesCredentials"/>, for what isn't an HTTP send
/// (a CLI's environment, a socket's handshake): opened for the call it's handed to alone, the members it selects judged first,
/// told to <see cref="ICredentialOpenings"/> as that adapter's, and ended as that call returns. The adapter is
/// trusted with what it's handed, as a provider's handlers are with what's on the wire; nothing else of the app's is handed
/// it (LEVEE152, LEVEE153). A credential that doesn't open answers <c>provider.credential_unreadable</c>, one whose key the ring
/// can't reach <c>provider.credential_unavailable</c>, the call never made.
/// </summary>
[Brief("A tenant's credential handed to what isn't an HTTP send (a CLI's environment, a socket's handshake)",
    Shape = "An [Adapter(TakesCredentials = true)] taking ICredentialHandover: in a long step, handover.OpenAsync(this, <yourConnectionId>, (<YourRoot> r) => r.<YourColumn>, [c => c.<YourMember>], (credential, ct) => ..., ct), credential.Of(c => c.<YourMember>) used inside. Never kept, returned or answered.",
    Index = "`ICredentialHandover` in an `[Adapter(TakesCredentials = true)]`",
    Doc = "docs/connections.md#Handed to what isn't HTTP")]
public interface ICredentialHandover
{
    /// <summary>
    /// In an <see cref="Effects.External"/> operation's handler: <paramref name="credential"/>, loaded by that operation and handed
    /// down the port as it is, opened as <c>ProviderCredential</c>'s sealed forms are (never one sealed by the operation, nor
    /// kept past it). The operation's transaction stays open while <paramref name="use"/> runs: work that runs for minutes is a long
    /// step's.
    /// </summary>
    /// <param name="adapter">The adapter it's handed to: <c>this</c>.</param>
    /// <param name="credential">The credential the operation loaded, as the port was handed it.</param>
    /// <param name="members">What <paramref name="use"/> reads, each judged present before it runs.</param>
    /// <param name="use">The adapter's own use of it, handed it opened.</param>
    /// <param name="ct">Handed on to <paramref name="use"/>.</param>
    Task<Result<T>> OpenAsync<TCredential, T>(object adapter, Sealed<TCredential> credential, IReadOnlyList<Expression<Func<TCredential, string?>>> members,
        Func<HandedCredential<TCredential>, CancellationToken, Task<Result<T>>> use, CancellationToken ct)
        where TCredential : class;

    /// <summary>
    /// In a process's long step, from the adapter resolved for it: the credential kept in <paramref name="column"/> of the
    /// <typeparamref name="TRoot"/> keyed <paramref name="key"/>, read as the step's caller in its scope, in a short transaction of
    /// its own held to the run's attempt, which has ended before <paramref name="use"/> runs. Ended with the step. A row the caller
    /// doesn't reach, or none, answers <c>provider.credential_unreadable</c>.
    /// </summary>
    /// <param name="adapter">The adapter it's handed to: <c>this</c>, the step's own.</param>
    /// <param name="key">The row's key, as it's stored (a typed id's <c>Guid</c>).</param>
    /// <param name="column">The property keeping it: <c>(TRoot r) =&gt; r.Account</c>.</param>
    /// <param name="members">What <paramref name="use"/> reads, each judged present before it runs.</param>
    /// <param name="use">The adapter's own use of it, handed it opened and the step's token.</param>
    /// <param name="ct">Linked with the step's own.</param>
    Task<Result<T>> OpenAsync<TRoot, TCredential, T>(object adapter, Guid key, Expression<Func<TRoot, Sealed<TCredential>?>> column,
        IReadOnlyList<Expression<Func<TCredential, string?>>> members, Func<HandedCredential<TCredential>, CancellationToken, Task<Result<T>>> use,
        CancellationToken ct)
        where TRoot : class
        where TCredential : class;
}

/// <summary>
/// A sealed credential opened for the call it's handed to (<see cref="ICredentialHandover"/>): the members selected, read by
/// name. It prints as its connection alone, isn't written as JSON, and reads nothing once its call has ended.
/// </summary>
[JsonConverter(typeof(HandedRefused))]
public sealed class HandedCredential<TCredential>
    where TCredential : class
{
    private readonly IReadOnlyDictionary<string, string> _members;
    private readonly Func<bool> _live;

    internal HandedCredential(string connection, IReadOnlyDictionary<string, string> members, Func<bool> live)
    {
        Connection = connection;
        _members = members;
        _live = live;
    }

    /// <summary>The connection it's kept under, <c>schema.table/key</c>: what a send made with it names (<c>ProviderCredential.Bearer(handed.Connection, ...)</c>).</summary>
    public string Connection { get; }

    /// <summary>A member it was handed for (<c>c =&gt; c.Key</c>): one the handover selected, present and more than whitespace.</summary>
    public string Of(Expression<Func<TCredential, string?>> member)
    {
        var name = SealedPayload.Member(member);
        if (!_live())
        {
            throw new InvalidOperationException(SealedChecks.HandedAfterItsCall.Format(typeof(TCredential).Name, Connection));
        }
        return _members.TryGetValue(name, out var value)
            ? value
            : throw new ArgumentException(SealedChecks.HandedMemberUnselected.Format(Connection, name, typeof(TCredential).Name), nameof(member));
    }

    public override string ToString() => $"[handed {typeof(TCredential).Name} of {Connection}]";
}

/// <summary>A handed credential is never written: not as a step's result, an answer, or a log's structured value.</summary>
internal sealed class HandedRefused : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(HandedCredential<>);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(Refusing<>).MakeGenericType(typeToConvert))!;

    private sealed class Refusing<T> : JsonConverter<T>
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new JsonException("A handed credential is never read from JSON.");

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            throw new JsonException("A handed credential is never written: use it inside the call it's handed to.");
    }
}

/// <summary>
/// A sealed column as a long step's handover read it: where it's kept, its ciphertext (null where there's no row, or none in
/// it, or it isn't the owner's it was asked for) and its row's endpoint; whether its table is isolated by the reader's
/// scope (or its partition), rather than shared or a parent's; and its row's holder, where its table is held by holder,
/// which it's sealed under.
/// </summary>
internal sealed record SealedRead(Type Root, SealedSlot Slot, byte[]? Ciphertext, string? Origin, bool ByScope, string? Holder = null);

/// <summary>
/// The app's store, reading one sealed column of one row for a long step's handover (Postgres's): in Levee's own unit, as the
/// step's caller, the table held and its isolation proven in that transaction.
/// </summary>
internal interface ISealedRows
{
    /// <summary>
    /// The row keyed by <paramref name="key"/>; with <paramref name="owner"/>, only where its table is isolated by scope and its
    /// owner column, as text, is byte for byte that: a policy comparing under the column's own type or collation (an integer's
    /// <c>01</c> and <c>1</c>, a collation ignoring punctuation) shows a row another key names. A table held by holder is read only
    /// with <paramref name="held"/>, by a reader that opens under its row's holder and checks it (a long step's handover); any other
    /// refuses one.
    /// </summary>
    Task<SealedRead> ReadAsync(Type root, string column, Guid key, CancellationToken ct, string? owner = null, bool held = false);

    /// <summary>The context that doesn't map <paramref name="root"/>'s <paramref name="column"/> as a sealed column <see cref="ReadAsync"/> reads, or null where it does.</summary>
    string? Unmapped(Type root, string column);
}

/// <summary>The key ring a sealed credential is opened with, outside Levee's core: Data Protection's.</summary>
internal interface ISealedKeyRing
{
    /// <summary>Whether a ring is registered at all.</summary>
    bool Present { get; }

    (SealedOutcome Outcome, IReadOnlyDictionary<string, string?>? Payload, Exception? Failure) Open(string[] purposes, byte[] ciphertext);
}

/// <summary>
/// <see cref="ICredentialHandover"/>: stateless, so an adapter of any lifetime takes it; the store's reader is resolved from the
/// short unit's own services, and the key ring where a handover needs it.
/// </summary>
internal sealed partial class CredentialHandover(Dispatcher dispatcher, CredentialOpeningsTold told, ILogger<CredentialHandover> log,
    ISealedKeyRing? ring = null) : ICredentialHandover
{
    public async Task<Result<T>> OpenAsync<TCredential, T>(object adapter, Sealed<TCredential> credential, IReadOnlyList<Expression<Func<TCredential, string?>>> members,
        Func<HandedCredential<TCredential>, CancellationToken, Task<Result<T>>> use, CancellationToken ct)
        where TCredential : class
    {
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(use);
        var to = Marked(adapter, typeof(TCredential));
        var selected = Selected(to, members);
        ISealed source = credential;
        if (source.Pending is not null)
        {
            throw new InvalidOperationException(SealedChecks.HandedBeforeSaved.Format(to.Name, typeof(TCredential).Name));
        }
        if (source.Slot is not { } slot)
        {
            throw new InvalidOperationException(SealedChecks.HandedFromNoRow.Format(to.Name, typeof(TCredential).Name));
        }
        var running = AmbientOperation.Current as OperationContext;
        if (running?.Unit is not { } unit || !ReferenceEquals(source.LoadedBy, unit))
        {
            throw new InvalidOperationException(SealedChecks.HandedOutsideItsOperation.Format(to.Name, slot.Connection));
        }
        if (!running.Descriptor.Effects.HasFlag(Effects.External))
        {
            throw new InvalidOperationException(SealedChecks.HandedOutsideExternal.Format(to.Name, slot.Connection, running.Descriptor.Name));
        }
        if (SealedHere.In(unit, slot))
        {
            throw new InvalidOperationException(SealedChecks.HandedWhereItWasSealed.Format(to.Name, slot.Connection));
        }
        if (source.HeldTo is not null)
        {
            throw new InvalidOperationException(SealedChecks.HandedHeldToAnEndpoint.Format(to.Name, slot.Connection));
        }
        if (HeldOpen.Refusal(running.Scope, source.Holder) is { } elsewhere)
        {
            throw new InvalidOperationException(SealedChecks.OpenedByAnotherHolder.Format(to.Name, slot.Connection, elsewhere));
        }
        var keys = ring is { Present: true } ? ring : throw new InvalidOperationException(SealedChecks.HandedWithNoKeyRing.Format(to.Name, slot.Connection));
        var opened = Judge(to, slot, selected, keys.Open(source.Purposes, source.Ciphertext!));
        Tell(source.Root!, slot, opened, to, running.Principal, running.Scope, running.Descriptor, step: null);
        if (!opened.IsSuccess)
        {
            return opened.Error;
        }
        var ended = false;
        try
        {
            return await use(new HandedCredential<TCredential>(slot.Connection, opened.Value, () => !Volatile.Read(ref ended)), ct).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref ended, true);
        }
    }

    public async Task<Result<T>> OpenAsync<TRoot, TCredential, T>(object adapter, Guid key, Expression<Func<TRoot, Sealed<TCredential>?>> column,
        IReadOnlyList<Expression<Func<TCredential, string?>>> members, Func<HandedCredential<TCredential>, CancellationToken, Task<Result<T>>> use,
        CancellationToken ct)
        where TRoot : class
        where TCredential : class
    {
        ArgumentNullException.ThrowIfNull(use);
        var to = Marked(adapter, typeof(TCredential));
        var property = Column(column);
        var selected = Selected(to, members);
        var step = LongStep.Current ?? throw new InvalidOperationException(SealedChecks.HandedOutsideALongStep.Format(to.Name, typeof(TRoot).Name));
        if (!ReferenceEquals(step.Adapter, adapter))
        {
            throw new InvalidOperationException(SealedChecks.HandedToAnotherStep.Format(to.Name, typeof(TRoot).Name, step.Step, step.Adapter.GetType().Name));
        }
        // A held socket's step reads its own connection's alone: a claim on one never opens another's.
        if (step.Holds is { } held && (held.Root != typeof(TRoot) || held.Key != key))
        {
            throw new InvalidOperationException(SealedChecks.HandedAnotherConnection.Format(to.Name, typeof(TRoot).Name, key, held.Root.Name, held.Key));
        }
        var keys = ring is { Present: true } ? ring : throw new InvalidOperationException(SealedChecks.HandedWithNoKeyRing.Format(to.Name, typeof(TRoot).Name));
        var scope = Dispatcher.HandoverScope($"{to.Name}'s credential", step.Caller, step.Scope);
        if (!scope.IsSuccess)
        {
            return scope.Error;
        }
        // Ended with the step, however it ends: a handover still waiting on the attempt's lock then never reaches the ring.
        using var live = CancellationTokenSource.CreateLinkedTokenSource(ct, step.Live);
        var read = await dispatcher.InUnitOrRefusedAsync(scope.Value, step.Caller, "a long step's credential", async (services, token) =>
        {
            // First, as a process's write does: a run a rescuer has since taken over is refused here, its transaction rolled back.
            await step.Run.Enlist(services, token).ConfigureAwait(false);
            var row = await services.GetRequiredService<ISealedRows>().ReadAsync(typeof(TRoot), property, key, token, held: true).ConfigureAwait(false);
            if (row.Origin is not null)
            {
                throw new InvalidOperationException(SealedChecks.HandedHeldToAnEndpoint.Format(to.Name, row.Slot.Connection));
            }
            if (HeldOpen.Refusal(scope.Value, row.Holder) is { } elsewhere)
            {
                throw new InvalidOperationException(SealedChecks.OpenedByAnotherHolder.Format(to.Name, row.Slot.Connection, elsewhere));
            }
            // Opened while the attempt's lock is held, and only by a step still running: the lock authorizes this acquisition.
            token.ThrowIfCancellationRequested();
            return (Row: row, Opened: row.Ciphertext is { } ciphertext ? keys.Open(row.Slot.PurposesHeldTo(null, row.Holder), ciphertext) : default);
        }, live.Token).ConfigureAwait(false);
        if (!read.IsSuccess)
        {
            return read.Error;
        }
        var (found, open) = read.Value;
        var opened = found.Ciphertext is null
            ? Unreadable(to, found.Slot, $"no row of it with one is there for {step.Caller.Subject}")
            : Judge(to, found.Slot, selected, open);
        Tell(found.Root, found.Slot, opened, to, step.Caller, step.Scope, operation: null, step.Step);
        if (!opened.IsSuccess)
        {
            return opened.Error;
        }
        // Committed: the step must still be the one running before anything of it is handed.
        live.Token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(LongStep.Current, step))
        {
            throw new InvalidOperationException(SealedChecks.HandedOutsideALongStep.Format(to.Name, typeof(TRoot).Name));
        }
        step.Hand(selected.Where(m => m.Secret).Select(m => (m.Name, opened.Value[m.Name])));
        var ended = false;
        try
        {
            return await use(new HandedCredential<TCredential>(found.Slot.Connection, opened.Value, () => !Volatile.Read(ref ended) && step.Running), live.Token)
                .ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref ended, true);
        }
    }

    private static Type Marked(object adapter, Type credential)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        var type = adapter.GetType();
        return type.GetCustomAttribute<AdapterAttribute>(inherit: false) is { TakesCredentials: true }
            ? type
            : throw new InvalidOperationException(SealedChecks.HandedToAnUnmarkedAdapter.Format(type.Name, credential.Name));
    }

    private static IReadOnlyList<(string Name, bool Secret)> Selected<TCredential>(Type to, IReadOnlyList<Expression<Func<TCredential, string?>>> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        if (members.Count == 0)
        {
            throw new ArgumentException(SealedChecks.HandedNothingSelected.Format(to.Name, typeof(TCredential).Name), nameof(members));
        }
        return [.. members.Select(SealedPayload.Member).Distinct(StringComparer.Ordinal)
            .Select(name => (name, typeof(TCredential).GetProperty(name)!.IsDefined(typeof(SecretAttribute), inherit: false)))];
    }

    private static string Column<TRoot, TCredential>(Expression<Func<TRoot, Sealed<TCredential>?>> column)
        where TCredential : class
    {
        ArgumentNullException.ThrowIfNull(column);
        var body = column.Body is UnaryExpression { NodeType: ExpressionType.Convert, Operand: var operand } ? operand : column.Body;
        return body is MemberExpression { Member: PropertyInfo property, Expression: ParameterExpression on } && on == column.Parameters[0]
            && property.PropertyType == typeof(Sealed<TCredential>)
            ? property.Name
            : throw new ArgumentException(SealedChecks.HandedColumnNotSealed.Format(typeof(TRoot).Name, column, typeof(TCredential).Name), nameof(column));
    }

    /// <summary>What it opened to, each selected member present and more than whitespace, or why it can't be handed.</summary>
    private Result<IReadOnlyDictionary<string, string>> Judge(Type to, SealedSlot slot, IReadOnlyList<(string Name, bool Secret)> selected,
        (SealedOutcome Outcome, IReadOnlyDictionary<string, string?>? Payload, Exception? Failure) open)
    {
        switch (open.Outcome)
        {
            case SealedOutcome.Opened:
                var members = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (name, _) in selected)
                {
                    if (open.Payload!.GetValueOrDefault(name) is not { } value || string.IsNullOrWhiteSpace(value))
                    {
                        return Unreadable(to, slot, $"it has no {name}, which {to.Name} is handed");
                    }
                    members[name] = value;
                }
                return members;
            case SealedOutcome.Unreachable:
                LogUnopened(log, open.Failure, to.Name, slot.Connection, LeveeErrors.ProviderCredentialUnavailable);
                return Error.Unavailable(LeveeErrors.ProviderCredentialUnavailable,
                    $"{to.Name} wasn't handed {slot.Connection}'s credential: the key ring couldn't reach the key it's sealed under (its store, or what protects it, didn't answer). It may be tried again.");
            default:
                return Unreadable(to, slot, "it doesn't open (its key gone from the ring, its ciphertext changed or copied from another row, or its database restored or renamed)", open.Failure);
        }
    }

    private Error Unreadable(Type to, SealedSlot slot, string why, Exception? failure = null)
    {
        LogUnopened(log, failure, to.Name, slot.Connection, LeveeErrors.ProviderCredentialUnreadable);
        return Error.Forbidden(LeveeErrors.ProviderCredentialUnreadable,
            $"{to.Name} wasn't handed {slot.Connection}'s credential, since {why}. It's taken in again (the tenant enters it once more), never copied.");
    }

    private void Tell<TValue>(Type root, SealedSlot slot, Result<TValue> opened, Type to, Principal caller, WorkScope? scope, OperationDescriptor? operation, string? step) =>
        told.Tell(new CredentialOpening(root, slot.Schema, slot.Table, slot.Key, slot.Column,
            opened.IsSuccess ? CredentialOpened.Opened
            : opened.Error.Code == LeveeErrors.ProviderCredentialUnavailable ? CredentialOpened.Unavailable : CredentialOpened.Unreadable,
            told.Time.GetUtcNow())
        {
            Operation = operation, Scope = scope, Caller = caller, Adapter = to, Step = step,
        });

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Adapter} wasn't handed {Connection}'s credential: {Code}")]
    private static partial void LogUnopened(ILogger logger, Exception? exception, string adapter, string connection, string code);
}
