using System.Text.Json;

namespace Levee;

/// <summary>
/// The contract on the wire, read and written the one way every side does it (the dispatcher, the projections, the client):
/// an operation's input, its result or a stream's item, and a failure. What one side refuses, the other refuses the same way.
/// Each read and write is synchronous, so no caller's cancellation reaches one: whatever a converter throws is refused here.
/// </summary>
internal static class ContractWire
{
    /// <summary>
    /// The input as its operation's type reads it, refused as <see cref="LeveeErrors.InvalidInput"/> when it won't: a field it
    /// broke on, or, for an exception of the type's own that isn't a validation's, only that it was refused (its message may
    /// hold anything, so <paramref name="refused"/> is told it, for the log).
    /// </summary>
    public static Result<IOperation> ReadInput(OperationDescriptor descriptor, JsonElement input, Action<Exception>? refused = null)
    {
        try
        {
            var operation = input.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                ? JsonSerializer.Deserialize("{}", descriptor.InputType, LeveeJson.Options)
                : input.Deserialize(descriptor.InputType, LeveeJson.Options);
            if (operation is not IOperation op)
            {
                return Error.Validation(LeveeErrors.InvalidInput, $"{descriptor.Name}: no input.");
            }
            return input.ValueKind == JsonValueKind.Object && HeldNull(input, descriptor.InputType, Root) is { } held
                ? Error.InvalidInput(held, descriptor.Name)
                : Result<IOperation>.Success(op);
        }
        catch (Exception e)
        {
            return Refused(descriptor, e, refused);
        }
    }

    /// <summary>
    /// An input sent typed, taken once: written to the wire, and read back as the operation everything after reads (its
    /// audit, its idempotency key, its handler), so what a value yields once (a sequence) or writes anew each time (a
    /// converter) is the same to all of them, and the same as it would be sent as JSON.
    /// </summary>
    public static Result<(JsonElement Wire, IOperation Read)> Snapshot(OperationDescriptor descriptor, IOperation operation)
    {
        JsonElement written;
        try
        {
            written = JsonSerializer.SerializeToElement(operation, descriptor.InputType, LeveeJson.Options);
        }
        // The sender's bug, not input a caller could correct: the dispatcher answers it internal.
        catch (Exception e) when (e is not UnsetValueObjectException)
        {
            return Refused(descriptor, e, refused: null);
        }
        var read = ReadInput(descriptor, written);
        return read.IsSuccess ? (written, read.Value) : read.Error;
    }

    /// <summary>A result, or a stream's item, as the wire carries it: one holding a null its contract doesn't take is a bug of the handler that answered it.</summary>
    public static JsonElement WriteResult(OperationDescriptor descriptor, object? value)
    {
        Check(descriptor, value);
        var written = JsonSerializer.SerializeToElement(value, descriptor.ResultType, LeveeJson.Options);
        return ContractNulls.Find(written, descriptor.ResultType, descriptor.ResultNulls) is { } at
            ? throw new InvalidOperationException($"{descriptor.Name} answered null at {at}, which its contract's {descriptor.ResultType.Name} doesn't take there.")
            : written;
    }

    /// <summary>The place an input, a body or a declared event is: a record, never null itself.</summary>
    internal static readonly ContractNulls Root = new(TakesNull: false, []);

    /// <summary>A null <paramref name="json"/> holds where <paramref name="type"/> takes none, as the refusal a caller reads; null when there's none.</summary>
    internal static JsonException? HeldNull(JsonElement json, Type type, ContractNulls nulls) =>
        ContractNulls.Find(json, type, nulls) is { } at ? new JsonException($"{at} is null, which the contract doesn't take there.", at, null, null) : null;

    /// <summary>One its contract says isn't null and is, is a bug of the handler that answered it.</summary>
    public static void Check(OperationDescriptor descriptor, object? value)
    {
        if (value is null && !descriptor.ResultNullable)
        {
            throw new InvalidOperationException($"{descriptor.Name} answered null, which its contract's {descriptor.ResultType.Name} isn't.");
        }
    }

    /// <summary>
    /// A result, or a stream's item, read as its contract's type, as a caller reads it (<see cref="LeveeJson.Answers"/>: a
    /// member it doesn't know is skipped): anything it won't read (what isn't its JSON, a member it requires missing, a value
    /// its own type refuses, null where it promises a value) is <paramref name="unread"/>'s answer, never an exception.
    /// </summary>
    public static Result<object?> ReadResult(OperationDescriptor descriptor, JsonElement wire, Func<string, Error> unread)
    {
        ArgumentNullException.ThrowIfNull(unread);
        object? value;
        try
        {
            value = wire.Deserialize(descriptor.ResultType, LeveeJson.Answers);
        }
        catch (Exception e)
        {
            return unread($"{descriptor.Name}'s answer isn't its contract's {descriptor.ResultType.Name}: {e.Message}");
        }
        if (ContractNulls.Find(wire, descriptor.ResultType, descriptor.ResultNulls) is { } at)
        {
            return unread($"{descriptor.Name} was answered with null at {at}, which its contract's {descriptor.ResultType.Name} doesn't take there.");
        }
        return value is null && !descriptor.ResultNullable
            ? unread($"{descriptor.Name} was answered with null, which its contract's {descriptor.ResultType.Name} isn't.")
            : Result<object?>.Success(value);
    }

    /// <summary>
    /// The failure a problem says, as long as it agrees with itself and with the status it came with: a status, kind and
    /// transience that disagree aren't the platform's own problem, and are <paramref name="unread"/>'s answer. A code answered
    /// with a status of its own (quota.exceeded's 429) reads at its kind's too, as a platform from before answered it.
    /// </summary>
    public static Error ReadProblem(ProblemView problem, int status, TimeSpan? retryAfter, Func<string, Error> unread)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(unread);
        var agrees = Enum.IsDefined(problem.Kind) && problem.Status == status && (problem.Status == ProblemView.StatusOf(problem.Code, problem.Kind) || problem.Status == ProblemView.StatusOf(problem.Kind))
            && (problem.Kind is ErrorKind.Internal || problem.Transient == (problem.Kind is ErrorKind.Unavailable));
        return agrees
            ? Error.FromProblem(problem, retryAfter)
            : unread($"A problem said {problem.Kind} ({problem.Status}, {(problem.Transient ? "transient" : "not transient")}) but came as {status}.");
    }

    private static Error Refused(OperationDescriptor descriptor, Exception e, Action<Exception>? refused) => Refused(descriptor.Name, e, refused);

    /// <summary>
    /// What reading <paramref name="what"/> threw, as the caller's refusal: what it can correct with its detail, anything else
    /// without (told to <paramref name="refused"/>), since an exception's message may say what the caller mustn't see.
    /// </summary>
    public static Error Refused(string what, Exception e, Action<Exception>? refused) => e switch
    {
        JsonException json => Error.InvalidInput(json, what),
        // A record that validates in its constructor, or a value object's converter, refusing the value.
        ArgumentException or FormatException or OverflowException => Error.InvalidInput(new JsonException(e.Message, "$", null, null, e), what),
        _ => RefusedWithoutDetail(what, e, refused),
    };

    private static Error RefusedWithoutDetail(string what, Exception e, Action<Exception>? refused)
    {
        refused?.Invoke(e);
        return Error.Validation(LeveeErrors.InvalidInput, $"{what}: its input was refused.");
    }
}

/// <summary>
/// A value object's default written to the wire as something its schema doesn't allow: a bug of whatever made the value,
/// answered <c>internal</c>, never a caller's input to correct.
/// </summary>
internal sealed class UnsetValueObjectException(string message, Exception? inner) : InvalidOperationException(message, inner);
