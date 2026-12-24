namespace Levee;

/// <summary>
/// An operation that failed where no result can carry it: a subscription whose handler threw mid-stream, or a drain refusing
/// one event (an error that isn't transient rejects that event; a transient one retries the batch).
/// </summary>
public sealed class OperationFailedException : Exception
{
    public OperationFailedException(Error error, Exception inner)
        : base($"{error.Code}: {error.Message}", inner) =>
        Error = error;

    /// <summary>
    /// A failure with no exception behind it: a failed result rethrown where only an exception is heard (a drain's delivery,
    /// <c>throw new OperationFailedException(sent.Error)</c>), or one told from elsewhere (a stream's last event, over the wire).
    /// </summary>
    public OperationFailedException(Error error)
        : base($"{error.Code}: {error.Message}") =>
        Error = error;

    public Error Error { get; }
}
