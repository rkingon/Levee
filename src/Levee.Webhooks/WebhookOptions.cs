namespace Levee;

/// <summary>
/// How Levee's webhooks are sent, configured where the app composes its operations
/// (<c>AddLeveeOperations(configuration, o =&gt; o.Webhooks(w =&gt; w.Deliver(...)))</c>).
/// </summary>
public sealed class WebhookOptions : LeveeModuleOptions
{
    public WebhookOptions()
        : base(Webhooks.WebhooksModule.ModuleName)
    {
    }

    internal WebhookDeliverer? Delivery { get; private set; }

    /// <summary>How often Levee's job looks for deliveries due: the most a recorded event waits once its write has committed.</summary>
    public TimeSpan Every { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How many attempts a delivery gets, since its write or its replay, before it has failed.</summary>
    public int Attempts { get; set; } = 8;

    /// <summary>The wait after a delivery's first failed attempt, doubled after each one since, to six hours at most.</summary>
    public TimeSpan RetryAfter { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How many failed attempts in a row, its endpoint's answer or its silence, turn an endpoint off until its tenant turns it on.</summary>
    public int TurnOffAfter { get; set; } = 20;

    /// <summary>How long the secret a rotation replaces still signs beside the new one, while the tenant moves to it.</summary>
    public TimeSpan Overlap { get; set; } = TimeSpan.FromHours(24);

    /// <summary>
    /// Sends each delivery through the app's own operation, made from it: an internal one in the delivery's scope
    /// (<c>Internal = true</c>, <c>IScopedOperation</c> whose key is <see cref="WebhookDue.Scope"/>, <c>Effects.External</c>,
    /// <c>Idempotency.Idempotent</c>), sent as the platform (<see cref="WebhookSender.Subject"/>), whose handler returns
    /// <c>await webhooks.SendAsync(operation.Delivery, ct)</c>.
    /// </summary>
    public WebhookOptions Deliver<TOperation>(Func<WebhookDue, TOperation> send) where TOperation : IOperation<Unit>
    {
        ArgumentNullException.ThrowIfNull(send);
        Delivery = new(typeof(TOperation), due => send(due));
        return this;
    }

    internal void Hold()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(Every, TimeSpan.FromSeconds(1), nameof(Every));
        ArgumentOutOfRangeException.ThrowIfLessThan(Attempts, 1, nameof(Attempts));
        ArgumentOutOfRangeException.ThrowIfLessThan(RetryAfter, TimeSpan.Zero, nameof(RetryAfter));
        ArgumentOutOfRangeException.ThrowIfLessThan(TurnOffAfter, 1, nameof(TurnOffAfter));
        ArgumentOutOfRangeException.ThrowIfLessThan(Overlap, TimeSpan.Zero, nameof(Overlap));
    }
}

/// <summary>A delivery due, as the app's delivery operation is made from it: its id, and the scope it was recorded in, which the operation runs in.</summary>
public sealed record WebhookDue(Guid Delivery, string Scope);

/// <summary>The app's operation a delivery is sent through, and how it's made from one.</summary>
internal sealed record WebhookDeliverer(Type Operation, Func<WebhookDue, IOperation<Unit>> Make);

public static class WebhookOptionsExtensions
{
    /// <summary>Configures Levee's webhooks, a module of Levee's own the app composes by referencing Levee.Webhooks.</summary>
    public static LeveeOptions Webhooks(this LeveeOptions options, Action<WebhookOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(configure);
        configure(options.Module<WebhookOptions>());
        return options;
    }
}
