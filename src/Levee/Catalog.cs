using System.Collections.Frozen;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// What sent a call from inside another: an operation's handler, a call's check (its access policy, an admission, an
/// authorization asked alone), a process's run, or a task one of them left running after it ended. What an operation does is
/// what it declares, with everything it sends: an effect of what it sends is its own, and a repeat of it (a client's, a
/// job's, a process's next run) sends again what it sent, which committed on its own. A check has no effects, so what it
/// sends is held as a read's is; a process runs at least once, so it sends only what may run again; and what's left running
/// after its handler or check ended acts for no call, so it sends nothing.
/// </summary>
internal sealed record Sender(string Name, Effects Effects, bool MayRunAgain, Sender.Kind By)
{
    internal enum Kind
    {
        Handler,
        Check,
        Process,
        Ended,
    }

    public static Sender Check { get; } = new("a check (an access policy or an admission)", Effects.Read, MayRunAgain: true, Kind.Check);

    public static Sender Process { get; } = new("a process's run", Effects.Read | Effects.Write | Effects.External, MayRunAgain: true, Kind.Process);

    public static Sender Ended { get; } = new("a task left running after the handler or check that started it ended", Effects.None, MayRunAgain: true,
        Kind.Ended);

    public static Sender Of(OperationDescriptor operation) => new(operation.Name, operation.Effects, operation.MayRunAgain, Kind.Handler);

    /// <summary>Why <paramref name="sent"/> would do what its sender doesn't declare; null when it wouldn't.</summary>
    public string? Exceeds(OperationDescriptor sent)
    {
        if (By == Kind.Ended)
        {
            return $"{sent.Name} was sent from {Name}: it acts for no call, so nothing holds what it sends to anyone's contract. Fix: send it "
                + "from the handler, awaited before the handler returns; work that runs after an operation is a job it enqueues (IJobs).";
        }
        var beyond = sent.Effects & ~Effects & ~Effects.Read;
        if (beyond != Effects.None)
        {
            return By == Kind.Check
                ? $"{sent.Name}, which declares {beyond}, was sent from {Name}: a check has no effects, and the call it checks is retried as "
                    + $"what that call declares. Fix: send {sent.Name} from the handler of an operation that declares {beyond}."
                : $"{Name} sends {sent.Name}, which declares {beyond}, and {Name} doesn't: what an operation sends is what it does, and "
                    + $"{Name}'s callers retry it as what it declares. Fix: declare {beyond} on {Name}, or send {sent.Name} from an operation that does.";
        }
        return MayRunAgain && !sent.MayRunAgain
            ? By == Kind.Process
                ? $"{Name} sent {sent.Name}, which declares that repeating it isn't safe ({sent.Idempotency}): a process runs at least once, from "
                    + $"the top after a failure or a snooze, so it would send {sent.Name} again, and what it did committed on its own. Fix: declare "
                    + $"{sent.Name} Idempotent (a repeat leaves the same state) or Conflicts (a repeat is refused), as a job's operation is."
                : $"{Name} may be run again and {sent.Name}, which it sends, may not ({sent.Idempotency}): a repeat of {Name} would send "
                    + $"{sent.Name} again, and what it did committed on its own. Fix: declare {Name} no safer to repeat than {sent.Name}, or make "
                    + $"{sent.Name} as safe to repeat as {Name}."
            : null;
    }
}

/// <summary>One operation's contract: what the pipeline enforces and every projection shows. Built by the generator.</summary>
public abstract class OperationDescriptor
{
    private protected OperationDescriptor(string name, string summary, string access, Effects effects, Idempotency idempotency,
        bool platform, bool @internal, IReadOnlyList<Attribute> metadata, IReadOnlyList<string> errors, Type inputType, Type resultType,
        bool callerScoped = false, bool unscoped = false, bool resultNullable = false)
    {
        ResultNullable = resultNullable || Nullable.GetUnderlyingType(resultType) is not null;
        CallerScoped = callerScoped;
        Unscoped = unscoped;
        Errors = errors;
        Platform = platform;
        Internal = @internal;
        Metadata = metadata;
        Name = name;
        Summary = summary;
        Access = access;
        Effects = effects;
        Idempotency = idempotency;
        InputType = inputType;
        ResultType = resultType;
    }

    public string Name { get; }
    public string Summary { get; }
    public string Access { get; }
    public Effects Effects { get; }
    public Idempotency Idempotency { get; }

    /// <summary>Acts across every scope, as its contract declares.</summary>
    public bool Platform { get; }

    /// <summary>Runs in its caller's scope, the principal's, not its input's.</summary>
    public bool CallerScoped { get; }

    /// <summary>Runs in no one's scope: no tenant's rows, only what every scope shares.</summary>
    public bool Unscoped { get; }

    /// <summary>The platform's own: never projected to a client.</summary>
    public bool Internal { get; }

    /// <summary>A subscription: it answers with a stream (<see cref="ISubscription{TItem}"/>), not once.</summary>
    public bool Streams { get; private protected init; }

    /// <summary>The app's <see cref="OperationMetadataAttribute"/> attributes on the operation.</summary>
    public IReadOnlyList<Attribute> Metadata { get; }

    /// <summary>The codes its handler fails with, as declared; Levee's own (<see cref="LeveeErrors"/>) come on top.</summary>
    public IReadOnlyList<string> Errors { get; }

    public bool Declares(string code) => LeveeErrors.All.Contains(code) || Errors.Contains(code, StringComparer.Ordinal);

    public TMetadata? Get<TMetadata>()
        where TMetadata : Attribute =>
        Metadata.OfType<TMetadata>().FirstOrDefault();

    public Type InputType { get; }
    public Type ResultType { get; }

    /// <summary>Whether its result (a subscription's item) may be null, as its contract declares it: a type alone loses that for a reference.</summary>
    public bool ResultNullable { get; }

    /// <summary>Runs in a read-only transaction: a write fails at the database.</summary>
    public bool ReadOnly => Declared.ReadOnly(Effects);

    public bool Audited => !ReadOnly;

    /// <summary>
    /// Whether a failed try may be tried again, by what it declares, for every runner that retries (a client, a job, a
    /// process's next run): a read freely; a write only where a repeat of what it wrote in the platform is held
    /// (<paramref name="writesHeld"/>: the client's idempotency key, or <see cref="MayRunAgain"/>'s declaration). What an
    /// operation does outside the platform is held by its declaration too: it's <see cref="Idempotency.Idempotent"/>
    /// (LEVEE105).
    /// </summary>
    internal bool MayTryAgain(bool writesHeld) => ReadOnly || writesHeld;

    /// <summary><see cref="MayTryAgain"/> for work that runs at least once (a job, a process's run), held by what it declares alone.</summary>
    internal bool MayRunAgain => Declared.MayRunAgain(Effects, Idempotency);

    public static OperationDescriptor Create<TOperation, TResult>(string name, string summary, string access, Effects effects,
        Idempotency idempotency, bool platform, bool @internal = false, IReadOnlyList<Attribute>? metadata = null, IReadOnlyList<string>? errors = null,
        bool callerScoped = false, bool unscoped = false, bool resultNullable = false)
        where TOperation : class, IOperation<TResult> =>
        new OperationDescriptor<TOperation, TResult>(name, summary, access, effects, idempotency, platform, @internal, metadata ?? [], errors ?? [], callerScoped,
            unscoped, resultNullable);

    /// <summary>A subscription's descriptor. Its result type is the type of each item.</summary>
    public static OperationDescriptor CreateSubscription<TSubscription, TItem>(string name, string summary, string access, bool platform,
        bool @internal = false, IReadOnlyList<Attribute>? metadata = null, bool callerScoped = false, bool unscoped = false, bool resultNullable = false)
        where TSubscription : class, ISubscription<TItem> =>
        new SubscriptionDescriptor<TSubscription, TItem>(name, summary, access, platform, @internal, metadata ?? [], callerScoped, unscoped, resultNullable);

    /// <summary>The handler, resolved with its dependencies from the call's scope: resolving can fail before any of it runs.</summary>
    internal virtual HandleOperation HandlerOf(IServiceProvider services) => throw new InvalidOperationException($"{Name} streams: subscribe to it.");

    internal virtual IAsyncEnumerable<object?> SubscribeAsync(IServiceProvider services, IOperation operation, SubscriptionContext context,
        CancellationToken ct) =>
        throw new InvalidOperationException($"{Name} answers once: send it.");
}

internal sealed class SubscriptionDescriptor<TSubscription, TItem> : OperationDescriptor
    where TSubscription : class, ISubscription<TItem>
{
    public SubscriptionDescriptor(string name, string summary, string access, bool platform, bool @internal, IReadOnlyList<Attribute> metadata,
        bool callerScoped, bool unscoped, bool resultNullable)
        : base(name, summary, access, Effects.Read, Idempotency.Safe, platform, @internal, metadata, [], typeof(TSubscription), typeof(TItem), callerScoped,
            unscoped, resultNullable) =>
        Streams = true;

    internal override async IAsyncEnumerable<object?> SubscribeAsync(IServiceProvider services, IOperation operation, SubscriptionContext context,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var item in services.GetRequiredService<ISubscriptionHandler<TSubscription, TItem>>().SubscribeAsync((TSubscription)operation, context, ct)
            .WithCancellation(ct))
        {
            yield return item;
        }
    }
}

internal sealed class OperationDescriptor<TOperation, TResult>(string name, string summary, string access, Effects effects, Idempotency idempotency,
    bool platform, bool @internal, IReadOnlyList<Attribute> metadata, IReadOnlyList<string> errors, bool callerScoped, bool unscoped, bool resultNullable)
    : OperationDescriptor(name, summary, access, effects, idempotency, platform, @internal, metadata, errors, typeof(TOperation), typeof(TResult), callerScoped,
        unscoped, resultNullable)
    where TOperation : class, IOperation<TResult>
{
    internal override HandleOperation HandlerOf(IServiceProvider services)
    {
        var handler = services.GetRequiredService<IOperationHandler<TOperation, TResult>>();
        return async (operation, context, ct) =>
        {
            var result = await handler.HandleAsync((TOperation)operation, context, ct);
            return result.IsSuccess ? Result<object?>.Success(result.Value) : result.Error;
        };
    }
}

/// <summary>A resolved handler, run for the operation it was resolved for.</summary>
internal delegate Task<Result<object?>> HandleOperation(IOperation operation, OperationContext context, CancellationToken ct);

/// <summary>Operations a composition contributes to the catalog: the app's, then a test's own on top.</summary>
public sealed class OperationCatalogPart(IReadOnlyList<OperationDescriptor> operations, IReadOnlyList<string>? refusals = null)
{
    public IReadOnlyList<OperationDescriptor> Operations { get; } = operations;

    public IReadOnlyList<string> Refusals { get; } = refusals ?? [];
}

/// <summary>Every operation the app offers. The dispatcher, the projections and the jobs all read this one list.</summary>
public sealed class OperationCatalog
{
    private readonly FrozenDictionary<string, OperationDescriptor> _byName;
    private readonly FrozenDictionary<Type, OperationDescriptor> _byType;

    /// <param name="operations">Every operation.</param>
    /// <param name="refusals">The codes the access policy and admissions refuse with, before any operation runs (<see cref="RefusesAttribute"/>).</param>
    public OperationCatalog(IEnumerable<OperationDescriptor> operations, IEnumerable<string>? refusals = null)
    {
        Refusals = [.. (refusals ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        var list = operations.OrderBy(o => o.Name, StringComparer.Ordinal).ToList();
        if (list.GroupBy(o => o.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } duplicate)
        {
            throw new InvalidOperationException($"Two operations are named {duplicate.Key}.");
        }
        // Every contract proven against the wire where the catalog is made (a host's start, the generated catalog test), not
        // when a caller first meets it: one the wire refuses would otherwise fail its calls, and every listing of the catalog.
        Prove(list.Select(o => (o.Name, o.InputType, true, o.InputType.Assembly))
            .Concat(list.Select(o => (o.Name, o.ResultType, false, o.InputType.Assembly))));
        RefuseReadSecrets(list);
        RefuseUnheldExternal(list);
        _byName = list.ToFrozenDictionary(o => o.Name, StringComparer.Ordinal);
        _byType = list.ToFrozenDictionary(o => o.InputType);
        All = list;
    }

    /// <param name="contracts">Each contract type, by the operation it belongs to.</param>
    /// <param name="inputs">Read from callers, so also proven to keep every value read; a result is only proven readable.</param>
    internal static void Prove(IEnumerable<(string Operation, Type Contract)> contracts, bool inputs = true) =>
        Prove(contracts.Select(c => (c.Operation, c.Contract, inputs, c.Contract.Assembly)));

    /// <param name="contracts">Each contract type by its operation, whether it's read from callers, and the assembly whose own records it may carry: the operation's.</param>
    private static void Prove(IEnumerable<(string Operation, Type Contract, bool Input, System.Reflection.Assembly Owner)> contracts)
    {
        var refused = contracts.Select(c => (c.Operation, c.Contract, Problem: Unwired(c.Contract, c.Input, c.Owner))).Where(c => c.Problem is not null).ToList();
        if (refused.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine,
                refused.Select(c => $"{c.Operation}'s {c.Contract.Name} isn't one the contract wire carries: {c.Problem}")));
        }
    }

    /// <summary>LEVEE116 again, for an assembly the build didn't judge.</summary>
    private static void RefuseReadSecrets(IEnumerable<OperationDescriptor> operations)
    {
        var refused = operations.Where(o => o.ReadOnly).Select(o => (o.Name, o.Streams, Secret: LeveeJson.FindSecret(o.ResultType, LeveeJson.Options)))
            .Where(o => o.Secret is not null).ToList();
        if (refused.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, refused.Select(o =>
                $"{o.Name} only reads, but its {(o.Streams ? "item" : "result")}'s {o.Secret} is a [Secret], which is shown once: a read answers it every time. "
                + "Fix: personal data is [property: Personal], kept out of the audit and outcomes but answered; a secret is answered only by the write "
                + "that makes it, in a result no read answers (LEVEE116).")));
        }
    }

    /// <summary>LEVEE105 again, for an assembly the build didn't judge.</summary>
    private static void RefuseUnheldExternal(IEnumerable<OperationDescriptor> operations)
    {
        var refused = operations.Where(o => o.Effects.HasFlag(Effects.External) && o.Idempotency != Idempotency.Idempotent).ToList();
        if (refused.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, refused.Select(o => ExternalUnheld(o.Name, o.Idempotency.ToString()))));
        }
    }

    /// <summary>LEVEE105's message for an operation acting outside the platform that doesn't declare a repeat harmless.</summary>
    private static string ExternalUnheld(string operation, string idempotency) =>
        $"{operation} acts outside the platform (Effects.External) and declares Idempotency.{idempotency}, but what it did there no rollback undoes, "
        + "and a request is retried, a job and a process run at least once. Fix: declare Idempotency.Idempotent: through Levee.Http each act at a "
        + "vendor is harmless to repeat by construction: an action that only reads, one idempotent by what it is, or one held by the vendor's "
        + "idempotency key taken from this operation's input (LEVEE105).";

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, string?> Readable = new();

    /// <summary>
    /// Why <paramref name="type"/> isn't one the contract wire reads back as it wrote it, or null: the contract language, its
    /// records from any assembly. What a value kept to be read again later (a process step's result) is held to.
    /// </summary>
    internal static string? Unreadable(Type type) => Readable.GetOrAdd(type, t => Unwired(t, input: true, owner: null));

    private static string? Unwired(Type type, bool input, System.Reflection.Assembly? owner)
    {
        try
        {
            LeveeJson.Schema(type);
            return Outside(type, input, owner);
        }
        catch (InvalidOperationException e)
        {
            return e.Message;
        }
    }

    /// <summary>
    /// A type's full metadata name, as <see cref="ContractLanguage"/> names the framework's, or null for a type of the app's (a
    /// roled assembly's): the generator reads the same from the symbol, so the two can't name a type apart.
    /// </summary>
    private static string? MetadataName(Type type) =>
        type.Assembly.IsDefined(typeof(LeveeRoleAttribute), inherit: false) ? null : (type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName;

    /// <summary>
    /// The first type a contract carries outside the contract language, with why, or null: LEVEE104's rule again, from the wire's
    /// own metadata, for whatever the build didn't see. Values, lists and dictionaries of them, plain positional records (every
    /// member a parameter, no other constructor, no JSON attribute, no base but the choice naming them), and a choice of them.
    /// </summary>
    private static string? Outside(Type root, bool input, System.Reflection.Assembly? owner)
    {
        const string Language = " Fix: values, lists and dictionaries of them, plain positional records whose members are their parameters, and an "
            + "abstract record with no members whose [JsonDerivedType] subtypes are such records (LEVEE104).";
        const System.Reflection.BindingFlags Instance = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
            | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
        static bool Json(Attribute attribute) => attribute is System.Text.Json.Serialization.JsonAttribute;
        var seen = new HashSet<Type>();
        var next = new Stack<Type>([root]);
        while (next.TryPop(out var type))
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            var name = MetadataName(type);
            if (!seen.Add(type))
            {
                continue;
            }
            if (type.IsEnum)
            {
                var fields = type.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                // JsonStringEnumMemberName isn't a JsonAttribute: one of System.Text.Json's is one by where it, or what it derives from, is declared.
                static bool Serializers(object attribute)
                {
                    for (var t = attribute.GetType(); t is not null; t = t.BaseType)
                    {
                        if (t.Namespace == "System.Text.Json.Serialization")
                        {
                            return true;
                        }
                    }
                    return false;
                }
                var json = type.GetCustomAttributes(inherit: false).Concat(fields.SelectMany(f => f.GetCustomAttributes(inherit: false))).FirstOrDefault(Serializers);
                if (ContractLanguage.EnumProblem(type.IsDefined(typeof(FlagsAttribute), inherit: false), json?.GetType().Name,
                        [.. fields.Select(f => (f.Name, f.GetRawConstantValue(), JsonNamingPolicy.CamelCase.ConvertName(f.Name)))]) is { } problem)
                {
                    return $"{type.Name} {problem} (LEVEE104).";
                }
                continue;
            }
            if (name is not null && (ContractLanguage.Scalars.Contains(name)
                    || type.Assembly == typeof(OperationCatalog).Assembly && !type.IsNested && ContractLanguage.LeveeRecords.Contains(name))
                || LeveeJson.IsValueObject(type))
            {
                continue;
            }
            if (type.IsArray)
            {
                if (type.GetArrayRank() != 1)
                {
                    return $"{type.Name} is a many-dimensional array. Fix: an array of arrays (LEVEE104).";
                }
                next.Push(type.GetElementType()!);
                continue;
            }
            if (type.IsGenericType && name is not null && ContractLanguage.Collections.Contains(name))
            {
                var arguments = type.GetGenericArguments();
                if (arguments.Length == 2 && !(arguments[0].IsEnum || MetadataName(arguments[0]) is { } key && ContractLanguage.Key(key)))
                {
                    return $"{type.Name} is keyed by {arguments[0].Name}. Fix: key it by a string, number, Guid, date or enum (LEVEE104).";
                }
                foreach (var argument in arguments)
                {
                    next.Push(argument);
                }
                continue;
            }
            // A record: the compiler gives each one <Clone>$.
            if (!type.IsClass || type.GetMethod("<Clone>$") is null || type.Namespace?.StartsWith("System", StringComparison.Ordinal) == true)
            {
                return $"{type.Name} isn't in the contract language." + Language;
            }
            if (owner is not null && type.Assembly != owner)
            {
                return $"{type.Name} is {type.Assembly.GetName().Name}'s, not the contract's own." + Language;
            }
            var info = LeveeJson.Options.GetTypeInfo(type);
            if (type.GetCustomAttributes(inherit: false).OfType<Attribute>().FirstOrDefault(a => Json(a) && !(type.IsAbstract && a is System.Text.Json.Serialization.JsonDerivedTypeAttribute)) is { } attribute)
            {
                return $"{type.Name} carries [{attribute.GetType().Name.Replace("Attribute", "", StringComparison.Ordinal)}]." + Language;
            }
            if (type.IsAbstract)
            {
                if (type.IsDefined(typeof(RetiredAttribute), inherit: false))
                {
                    return $"{type.Name} retires a name, but a choice has no members to retire. Fix: retire a member's name on the record that had it (LEVEE104).";
                }
                if (type.BaseType != typeof(object) || info.Properties.Count > 0 || info.PolymorphismOptions is not { DerivedTypes.Count: > 0 } choice
                    || choice.DerivedTypes.Any(d => d.TypeDiscriminator is null || d.DerivedType.BaseType != type))
                {
                    return $"{type.Name} isn't a choice of shapes the wire reads: no members, no base, each subtype deriving from it with a discriminator." + Language;
                }
                foreach (var derived in choice.DerivedTypes)
                {
                    var shape = derived.DerivedType.IsEnum ? ContractLanguage.Shape.Enum
                        : LeveeJson.IsValueObject(derived.DerivedType) ? ContractLanguage.Shape.Value
                        : derived.DerivedType.IsAbstract ? ContractLanguage.Shape.Choice
                        : ContractLanguage.Shape.Record;
                    if (ContractLanguage.CaseProblem(derived.DerivedType.Name, shape) is { } uncased)
                    {
                        return $"{type.Name} {uncased} (LEVEE104).";
                    }
                    next.Push(derived.DerivedType);
                }
                continue;
            }
            if (type.BaseType != typeof(object) && !(type.BaseType is { IsAbstract: true } choiceOf
                && choiceOf.GetCustomAttributes(inherit: false).OfType<System.Text.Json.Serialization.JsonDerivedTypeAttribute>().Any(d => d.DerivedType == type)))
            {
                return $"{type.Name} derives from {type.BaseType!.Name}: a record's only base is the choice of shapes that names it." + Language;
            }
            // Every member is a parameter of its one constructor (the compiler's copy constructor aside), a public one the wire
            // can call, and nothing else.
            var constructors = type.GetConstructors(Instance).Where(c => !(c.GetParameters() is [var only] && only.ParameterType == type)).ToList();
            // A public field the serializer doesn't write is a value the wire loses; a parameter no member writes, one it can't read back.
            if (constructors is not [{ IsPublic: true } constructor] || constructor.GetParameters().Length != info.Properties.Count
                || info.Properties.Any(p => p.AssociatedParameter is null || JsonMember(p.AttributeProvider))
                || type.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public).Length > 0)
            {
                return $"{type.Name} has a member or constructor besides its parameters, or a JSON attribute on one." + Language;
            }
            var retired = type.GetCustomAttributes(typeof(RetiredAttribute), inherit: false).Cast<RetiredAttribute>().Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (info.Properties.FirstOrDefault(p => retired.Contains(p.Name)) is { } reused)
            {
                return $"{type.Name}.{reused.AssociatedParameter!.Name} is written under {reused.Name}, a name {type.Name} retired, so what was written with the member "
                    + "it retired is read as this one. Fix: give it a name of its own; a retired name stays retired (LEVEE104).";
            }
            foreach (var member in info.Properties)
            {
                if (Unwritable(member) is { } problem)
                {
                    return $"{type.Name}.{member.AssociatedParameter!.Name} {problem} (LEVEE104).";
                }
                next.Push(member.PropertyType);
            }
        }
        return null;
    }

    /// <summary>
    /// Why a member's default isn't one the wire writes and reads back as itself, or null: what a caller who leaves the member
    /// out is read as must be a value the catalog can show and the wire can answer again.
    /// </summary>
    private static string? Unwritable(System.Text.Json.Serialization.Metadata.JsonPropertyInfo member)
    {
        if (member.AssociatedParameter is not { HasDefaultValue: true } parameter)
        {
            return null;
        }
        var value = parameter.DefaultValue;
        var type = Nullable.GetUnderlyingType(member.PropertyType) ?? member.PropertyType;
        if (value is not null && type.IsEnum && !type.IsInstanceOfType(value))
        {
            value = Enum.ToObject(type, value);
        }
        if (value is null)
        {
            return parameter.IsNullable ? null : "defaults to null, which the member doesn't take, so what a caller that leaves it out is read as can't be written back. Fix: make it nullable, or default to a value";
        }
        try
        {
            var written = JsonSerializer.SerializeToElement(value, member.PropertyType, LeveeJson.Options);
            return Equals(written.Deserialize(member.PropertyType, LeveeJson.Options), value)
                ? null
                : $"defaults to {value}, which the wire writes as {written.GetRawText()} and reads back as something else. Fix: a default the wire writes as itself, or none";
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return $"defaults to a value the wire can't write and read back ({e.Message}). Fix: a default the wire writes as itself, or none";
        }
    }

    private static bool JsonMember(System.Reflection.ICustomAttributeProvider? member) =>
        member?.GetCustomAttributes(inherit: false).OfType<System.Text.Json.Serialization.JsonAttribute>().Any(a => !ContractLanguage.MemberAttributes.Contains(a.GetType().Name)) == true;

    public IReadOnlyList<OperationDescriptor> All { get; }

    /// <summary>What any operation may be refused with before it runs: the access policy's and admissions' declared codes.</summary>
    public IReadOnlyList<string> Refusals { get; }

    public OperationDescriptor? Find(string name) => _byName.GetValueOrDefault(name);

    public OperationDescriptor? Find(Type inputType) => _byType.GetValueOrDefault(inputType);
}
