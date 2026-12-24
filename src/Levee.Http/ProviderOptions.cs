namespace Levee.Http;

/// <summary>A provider's timeouts and retries: how a deployment tunes its calls. What the vendor's contract says is its typed client's.</summary>
public sealed class ProviderOptions
{
    /// <summary>A call's whole time, every attempt and the waits between them included, to its answer's last byte.</summary>
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>One attempt's time, to its answer's last byte.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How many times an action is sent again within its call after a transient failure that names no wait: every action, since
    /// each is harmless to repeat by what it does (<see cref="Acts"/>), a keyed one with its one key; a billed one
    /// (<see cref="ProviderActionAttribute.Billed"/>) only after an attempt that failed before the wire.
    /// </summary>
    public int Retries { get; set; } = 3;

    /// <summary>The wait before the first retry, doubled for each one after it, with jitter.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The most of an answer's body Levee reads, from 1 KiB to 256 MiB: past it, the send is
    /// <see cref="LeveeErrors.ProviderUnexpectedResponse"/>, never read whole, never tried again.
    /// </summary>
    public long MaxAnswerBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>
    /// The longest a streamed answer goes, once its first bytes are read, with nothing reaching its reader: a vendor gone
    /// quiet, or a reader that let go. Past it, the stream is <see cref="LeveeErrors.ProviderUnavailable"/>.
    /// </summary>
    public TimeSpan StreamIdleTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The most of a streamed answer read, from 1 KiB to 1 GiB, in place of <see cref="MaxAnswerBytes"/>: past it, the stream
    /// is <see cref="LeveeErrors.ProviderUnexpectedResponse"/>.
    /// </summary>
    public long MaxStreamBytes { get; set; } = 16 * 1024 * 1024;

    /// <summary>
    /// The most of a document's body (<see cref="ProviderContent"/>) Levee sends, as written (a multipart's parts, headers
    /// and framing included), from 1 KiB to 256 MiB: it's kept whole, so every attempt sends the same bytes, never streamed.
    /// Past it, the send is <see cref="LeveeErrors.ProviderRequestTooLarge"/>, nothing recorded or sent.
    /// </summary>
    public long MaxRequestBytes { get; set; } = 32 * 1024 * 1024;

    /// <summary>
    /// Whether a keyed action's key goes to the vendor as the send id itself, as before 0.11.0, rather than made of it and its
    /// scope. For the deploy that upgrades alone: a send made before it and sent again after would otherwise carry a new key,
    /// a new act at the vendor. Set off once nothing sent under the send id can be sent again (docs/providers.md).
    /// </summary>
    public bool UnscopedKeys { get; set; }

    internal ProviderOptions Checked(string provider)
    {
        // The bounds Polly's own strategies hold them to, said here, at registration, with the provider's name.
        static bool Timeout(TimeSpan t) => t >= TimeSpan.FromMilliseconds(10) && t <= TimeSpan.FromDays(1);
        if (!Timeout(TotalTimeout) || !Timeout(AttemptTimeout) || AttemptTimeout > TotalTimeout)
        {
            throw new InvalidOperationException(
                $"{provider}'s timeouts are 10 ms to a day, and an attempt's no longer than the call's: {AttemptTimeout} of {TotalTimeout}.");
        }
        if (!Timeout(StreamIdleTimeout))
        {
            throw new InvalidOperationException($"{provider}'s streamed answers go idle after 10 ms to a day: {StreamIdleTimeout}.");
        }
        if (MaxStreamBytes is < 1024 or > 1024L * 1024 * 1024)
        {
            throw new InvalidOperationException($"{provider}'s streamed answers are read up to 1 KiB to 1 GiB: {MaxStreamBytes} bytes.");
        }
        if (Retries < 0 || RetryDelay < TimeSpan.Zero || RetryDelay > TimeSpan.FromDays(1))
        {
            throw new InvalidOperationException($"{provider}'s retries are none or more, the first after a wait of up to a day: {Retries} after {RetryDelay}.");
        }
        if (MaxRequestBytes is < 1024 or > 256L * 1024 * 1024)
        {
            throw new InvalidOperationException($"{provider}'s documents are sent up to 1 KiB to 256 MiB: {MaxRequestBytes} bytes.");
        }
        if (MaxAnswerBytes is < 1024 or > 256L * 1024 * 1024)
        {
            throw new InvalidOperationException($"{provider}'s answers are read up to 1 KiB to 256 MiB: {MaxAnswerBytes} bytes.");
        }
        return this;
    }
}
