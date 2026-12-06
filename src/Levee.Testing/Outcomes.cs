namespace Levee.Testing;

/// <summary>
/// What a test asserts an operation answered, as the build reads it: a code asserted here on the result of the dispatcher's
/// send counts for that operation's declared code (LEVEE127), where one compared by hand counts for nothing.
/// </summary>
public static class Outcomes
{
    /// <summary>
    /// Asserts <paramref name="result"/> failed with <paramref name="kind"/> and <paramref name="code"/>, the contract a client
    /// branches on, and returns its error for what else the test asserts. Throws, naming what it answered, when it didn't.
    /// </summary>
    /// <param name="result">The dispatcher's answer to the send: inline, or the local its send initialized (LEVEE128).</param>
    /// <param name="kind">The kind the code is failed with.</param>
    /// <param name="code">The code, as a constant the build reads.</param>
    public static Error Failed<T>(Result<T> result, ErrorKind kind, string code)
    {
        if (result.Error is not { } error)
        {
            throw new OutcomeException($"Expected {kind} {code}; it succeeded.");
        }
        if (error.Kind != kind || error.Code != code)
        {
            throw new OutcomeException($"Expected {kind} {code}; it failed {error.Kind} {error.Code}: {error.Message}"
                + (error.Trace is null ? "" : $" (trace {error.Trace})"));
        }
        return error;
    }

    private sealed class OutcomeException(string message) : Exception(message);
}
