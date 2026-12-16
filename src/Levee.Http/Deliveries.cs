using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Levee.Http;

/// <summary>
/// On a provider action, beside its <see cref="ProviderActionAttribute"/>: it delivers to a person or another system (a mail,
/// a text, a push, a webhook). Under <c>dotnet levee dev</c> the send is captured instead, answered with the response its
/// mapping declares (<see cref="LeveeDeliveryServiceCollectionExtensions.AddLeveeDelivery{TClient, TBody}"/>) and kept in the
/// checkout's inbox, unless the provider is let through to its vendor. An action not marked is never taken for a delivery.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
[Brief("A vendor's delivery (a mail, a text, a push, a webhook) captured in development, not sent",
    Shape = "[Delivers(DeliveryChannel.Email)] beside the action's [ProviderAction], and no member for it on the provider's stand-in (a delivery is captured, never stood in); where the provider is registered, services.AddLeveeDelivery<<YourProvider>, <YourBody>>(nameof(<YourProvider>.<YourAction>), body => new DevDelivery([body.<YourRecipient>]) { Subject = ..., Text = ... }); for an action that reads the vendor's answer, all three type arguments, which C# can't infer: services.AddLeveeDelivery<<YourProvider>, <YourBody>, <YourAnswer>>(nameof(<YourProvider>.<YourAction>), body => new DevDelivery([body.<YourRecipient>]) { ... }, body => new <YourAnswer>(...)). Never an IsDevelopment() branch or an adapter of the app's own that writes files.",
    Index = "`[Delivers(DeliveryChannel.Email)]` on the action, `AddLeveeDelivery<TClient, TBody>(nameof(...), ...)` where it's registered (`<TClient, TBody, TAnswer>` for one that reads an answer)",
    Doc = "docs/dev.md#Inbox")]
public sealed class DeliversAttribute(DeliveryChannel channel) : Attribute
{
    public DeliveryChannel Channel { get; } = channel;
}

/// <summary>What a delivery reaches someone by, as the inbox lists it.</summary>
public enum DeliveryChannel
{
    Email,
    Sms,
    Push,
    Webhook,
    Other,
}

/// <summary>
/// What a captured delivery shows in the inbox: who it's to (an address, a number, a device), and what it says. A sign-in
/// code or an invitation sent from the operation sign-in or membership sends is code-bearing without saying so; one the app
/// sends from elsewhere (its own magic link) says <see cref="CodeBearing"/>, so its subject and bodies are shown only to
/// <c>dotnet levee dev inbox --code --to</c>.
/// </summary>
public sealed class DevDelivery(IReadOnlyList<string> to)
{
    public IReadOnlyList<string> To { get; } = to ?? throw new ArgumentNullException(nameof(to));

    public string? Subject { get; init; }

    public string? Text { get; init; }

    /// <summary>Shown inert: rendered in a sandboxed frame, never inline.</summary>
    public string? Html { get; init; }

    public bool CodeBearing { get; init; }
}

public static class LeveeDeliveryServiceCollectionExtensions
{
    /// <summary>
    /// How <typeparamref name="TClient"/>'s <paramref name="action"/> (<c>nameof</c> the method, marked <see cref="DeliversAttribute"/>)
    /// is captured under <c>dotnet levee dev</c>: <paramref name="delivery"/> reads the body it sends, one of the vendor's
    /// records, into what the inbox shows. Answered with no body: for an action that reads nothing of the vendor's answer;
    /// one that reads a record takes the overload with it.
    /// </summary>
    public static IServiceCollection AddLeveeDelivery<TClient, TBody>(this IServiceCollection services, string action, Func<TBody, DevDelivery> delivery)
        where TClient : class
        where TBody : class
    {
        ArgumentNullException.ThrowIfNull(delivery);
        return Add<TClient, TBody>(services, action, delivery, answer: null, answers: null);
    }

    /// <summary>
    /// As the overload without an answer, for an action that reads one: <paramref name="answer"/> makes the vendor's record
    /// the action reads (its 2xx body, not what the action returns), written on the provider's wire as the vendor's would be.
    /// Every type argument is written, since no argument carries <typeparamref name="TClient"/>:
    /// <c>AddLeveeDelivery&lt;AcmeMailApi, AcmeMessage, AcmeSent&gt;(nameof(AcmeMailApi.SendAsync), m =&gt; new DevDelivery([m.To]), m =&gt; new AcmeSent("dev"))</c>.
    /// </summary>
    public static IServiceCollection AddLeveeDelivery<TClient, TBody, TAnswer>(this IServiceCollection services, string action, Func<TBody, DevDelivery> delivery,
        Func<TBody, TAnswer> answer)
        where TClient : class
        where TBody : class
        where TAnswer : notnull
    {
        ArgumentNullException.ThrowIfNull(delivery);
        ArgumentNullException.ThrowIfNull(answer);
        return Add<TClient, TBody>(services, action, delivery, body => answer((TBody)body), typeof(TAnswer));
    }

    private static IServiceCollection Add<TClient, TBody>(IServiceCollection services, string action, Func<TBody, DevDelivery> delivery, Func<object, object>? answer,
        Type? answers)
        where TClient : class
        where TBody : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        var declared = DeliveredActions.Of<TClient>();
        if (!declared.ByMethod.TryGetValue(action, out var delivered))
        {
            throw new ArgumentException(DeliveryChecks.NotADelivery.Format(typeof(TClient).Name, action), nameof(action));
        }
        if (services.Any(d => d.ImplementationInstance is DeliveryMapping { } mapped && mapped.Client == typeof(TClient) && mapped.Method == action))
        {
            throw new InvalidOperationException(DeliveryChecks.MappedTwice.Format(typeof(TClient).Name, action));
        }
        services.AddSingleton(new DeliveryMapping(typeof(TClient), action, delivered.Action, typeof(TBody), body => delivery((TBody)body), answer, answers));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IProviderDevWire, DevDeliveries>());
        return services;
    }
}

/// <summary>One action's capture: the body it reads and the vendor's answer it makes, by the vendor's action name.</summary>
internal sealed record DeliveryMapping(Type Client, string Method, string Action, Type Body, Func<object, DevDelivery> Deliver, Func<object, object>? Answer,
    Type? Answers);

/// <summary>A provider's actions marked <see cref="DeliversAttribute"/>, by the vendor's action name, as its registration declares them.</summary>
internal sealed record DeliveredActions(Type Client, IReadOnlyDictionary<string, DeliveredAction> ByAction)
{
    public IReadOnlyDictionary<string, DeliveredAction> ByMethod { get; } = ByAction.Values.ToDictionary(a => a.Method, StringComparer.Ordinal);

    /// <summary>Its actions marked <see cref="DeliversAttribute"/>; one marked without being an action is refused as the client is registered.</summary>
    public static DeliveredActions Of<TClient>()
        where TClient : class
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var actions = new Dictionary<string, DeliveredAction>(StringComparer.Ordinal);
        foreach (var method in typeof(TClient).GetMethods(all))
        {
            if (method.GetCustomAttribute<DeliversAttribute>() is not { } delivers)
            {
                continue;
            }
            if (method.GetCustomAttribute<ProviderActionAttribute>() is null)
            {
                throw new InvalidOperationException(DeliveryChecks.NotAnAction.Format(typeof(TClient).Name, method.Name));
            }
            var action = ProviderActions<TClient>.Find(method.Name);
            actions[action.Name] = new DeliveredAction(method.Name, action.Name, delivers.Channel);
        }
        return new DeliveredActions(typeof(TClient), actions);
    }

}

internal sealed record DeliveredAction(string Method, string Action, DeliveryChannel Channel);

internal static class DeliveryChecks
{
    public static readonly RunTimeCheck NotADelivery = new("Providers",
        "AddLeveeDelivery names {0}.{1}, which isn't one of {0}'s actions marked [Delivers]: only a declared delivery is captured, and nothing else is taken for one. "
        + "Fix: mark it [Delivers(DeliveryChannel.<YourChannel>)] beside its [ProviderAction], or name the action that delivers: nameof({0}.<YourAction>).");

    public static readonly RunTimeCheck NotAnAction = new("Providers",
        "{0}.{1} is marked [Delivers] and isn't one of {0}'s actions: a delivery is an action the vendor is sent. "
        + "Fix: mark it [ProviderAction(\"<your-action>\", Acts.ByKey)] where the vendor takes an idempotency key, Acts.Once (with its landed read) where it takes none; or remove [Delivers].");

    public static readonly RunTimeCheck MappedTwice = new("Providers",
        "{0}.{1}'s capture is registered twice. Fix: register it once, where {0} is registered.");

    public static readonly RunTimeCheck Unmapped = new("Providers",
        "{0} {1} is a delivery ([Delivers]) with no capture registered, so under dotnet levee dev it's refused rather than sent. "
        + "Fix: where {2} is registered, services.AddLeveeDelivery<{2}, <YourBody>>(nameof({2}.{3}), body => new DevDelivery([body.<YourRecipient>]) {{ Subject = body.<YourSubject>, Text = body.<YourText> }}); "
        + "or let {0} through to its vendor: dotnet levee dev --real {0}.");

    public static readonly RunTimeCheck SdkUnsupported = new("Providers",
        "{0} {1} is a delivery ([Delivers]) made through the vendor's SDK, whose request Levee can't read into the inbox, so under dotnet levee dev it's refused rather than sent. "
        + "Fix: let {0} through to its vendor, dotnet levee dev --real {0}; or send the action as a typed request, ProviderRequest.Post(\"<your-path>\", <yourBody>), and register its capture.");

    public static readonly RunTimeCheck BodyUnmatched = new("Providers",
        "{0} {1}'s capture reads a {2}, and the action sent {3}, so under dotnet levee dev it's refused rather than sent. "
        + "Fix: register its capture for the body the action sends, services.AddLeveeDelivery<{4}, {3}>(nameof({4}.{5}), ...).");

    public static readonly RunTimeCheck NoRecipient = new("Providers",
        "{0} {1}'s capture names {2} recipients for this send, so under dotnet levee dev it's refused rather than sent. "
        + "Fix: map one to 16 recipients from what the body says it's sent to: new DevDelivery([body.<YourRecipient>]).");

    public static readonly RunTimeCheck MappingFailed = new("Providers",
        "{0} {1}'s capture threw {2} reading the body it sent, so under dotnet levee dev it's refused rather than sent. "
        + "Fix: make the capture read every body the action sends; one with nothing to name reads what the vendor would deliver to.");
}
