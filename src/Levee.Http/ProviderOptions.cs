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
    /// (<see cref="ProviderActionAttribute.Billed"/>) only after an attempt that never reached the vendor.
    /// </summary>
    public int Retries { get; set; } = 3;

    /// <summary>The wait before the first retry, doubled for each one after it, with jitter.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    internal ProviderOptions Checked(string provider)
    {
        // The bounds Polly's own strategies hold them to, said here, at registration, with the provider's name.
        static bool Timeout(TimeSpan t) => t >= TimeSpan.FromMilliseconds(10) && t <= TimeSpan.FromDays(1);
        if (!Timeout(TotalTimeout) || !Timeout(AttemptTimeout) || AttemptTimeout > TotalTimeout)
        {
            throw new InvalidOperationException(
                $"{provider}'s timeouts are 10 ms to a day, and an attempt's no longer than the call's: {AttemptTimeout} of {TotalTimeout}.");
        }
        if (Retries < 0 || RetryDelay < TimeSpan.Zero || RetryDelay > TimeSpan.FromDays(1))
        {
            throw new InvalidOperationException($"{provider}'s retries are none or more, the first after a wait of up to a day: {Retries} after {RetryDelay}.");
        }
        return this;
    }
}
