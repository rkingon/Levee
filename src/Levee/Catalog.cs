using System.Collections.Frozen;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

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
    public bool ReadOnly => (Effects & ~Effects.Read) == Effects.None;

    public bool Audited => !ReadOnly;

    /// <summary>
    /// Whether a failed try may be tried again, by what it declares, for every runner that retries (a client, a job, a
    /// process's next run): a read freely; a write only where a repeat of what it wrote in the platform is held
    /// (<paramref name="writesHeld"/>: the client's idempotency key, or <see cref="MayRunAgain"/>'s declaration); and one
    /// that acts outside the platform, which no rollback undoes, only when it declares a repeat harmless.
    /// </summary>
    internal bool MayTryAgain(bool writesHeld) =>
        ReadOnly || writesHeld && ((Effects & Effects.External) == 0 || Idempotency == Idempotency.Idempotent);

    /// <summary>
    /// <see cref="MayTryAgain"/> for work that runs at least once (a job, a process's run), which holds a repeat of its writes
    /// by nothing but what it declares: anything but <see cref="Idempotency.None"/>.
    /// </summary>
    internal bool MayRunAgain => MayTryAgain(writesHeld: Idempotency != Idempotency.None);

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

    private static string MetadataName(Type type) => (type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName ?? type.Name;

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
                if (type.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static).GroupBy(f => f.GetRawConstantValue()).FirstOrDefault(g => g.Count() > 1) is { } alias)
                {
                    return $"{type.Name} names {string.Join(" and ", alias.Select(f => f.Name))} the one value, which the wire writes by one name. "
                        + "Fix: give each member a value of its own (LEVEE104).";
                }
                continue;
            }
            if (ContractLanguage.Scalars.Contains(name) || LeveeJson.IsValueObject(type)
                || type.Assembly == typeof(OperationCatalog).Assembly && !type.IsNested && ContractLanguage.LeveeRecords.Contains(name))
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
            if (type.IsGenericType && ContractLanguage.Collections.Contains(name))
            {
                var arguments = type.GetGenericArguments();
                if (arguments.Length == 2 && !(arguments[0].IsEnum || ContractLanguage.Key(MetadataName(arguments[0]))))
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
                if (type.BaseType != typeof(object) || info.Properties.Count > 0 || info.PolymorphismOptions is not { DerivedTypes.Count: > 0 } choice
                    || choice.DerivedTypes.Any(d => d.TypeDiscriminator is null || d.DerivedType.BaseType != type))
                {
                    return $"{type.Name} isn't a choice of shapes the wire reads: no members, no base, each subtype deriving from it with a discriminator." + Language;
                }
                foreach (var derived in choice.DerivedTypes)
                {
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
            foreach (var member in info.Properties)
            {
                next.Push(member.PropertyType);
            }
        }
        return null;
    }

    private static bool JsonMember(System.Reflection.ICustomAttributeProvider? member) =>
        member?.GetCustomAttributes(inherit: false).OfType<System.Text.Json.Serialization.JsonAttribute>().Any(a => !ContractLanguage.MemberAttributes.Contains(a.GetType().Name)) == true;

    public IReadOnlyList<OperationDescriptor> All { get; }

    /// <summary>What any operation may be refused with before it runs: the access policy's and admissions' declared codes.</summary>
    public IReadOnlyList<string> Refusals { get; }

    public OperationDescriptor? Find(string name) => _byName.GetValueOrDefault(name);

    public OperationDescriptor? Find(Type inputType) => _byType.GetValueOrDefault(inputType);
}
