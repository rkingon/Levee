using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;

namespace Levee.Http;

/// <summary>
/// What a typed provider client sends through: its vendor's base address and authentication, configured once where it's
/// registered, its timeouts and retries, its failures as Levee's, its logs redacted, an event per attempt. Each send is made
/// from one of <typeparamref name="TClient"/>'s actions, the method marked <see cref="ProviderActionAttribute"/> it's called
/// in, which says whether it's safe to repeat. Made only by its registration, so no other HttpClient reaches the vendor.
/// </summary>
/// <remarks>
/// An action not safe to repeat is sent only from the handler of an operation that declares <see cref="Effects.External"/>,
/// and goes out at most once per send, whatever handlers sit between. Its bodies are the vendor's records.
/// Failures: a rate limit is <see cref="LeveeErrors.ProviderRateLimited"/>, and a vendor unreached or that never had the
/// request whole (408) <see cref="LeveeErrors.ProviderUnavailable"/>, each with the vendor's wait when it says. A 5xx (a 503
/// included), a timeout or an answer cut off is <see cref="LeveeErrors.ProviderUnavailable"/> when the action is safe to repeat, and
/// <see cref="LeveeErrors.ProviderOutcomeUnknown"/> when it isn't, which nothing retries. An answer the action doesn't read is
/// <see cref="LeveeErrors.ProviderUnexpectedResponse"/>. The caller's cancellation is thrown, never answered.
/// </remarks>
public sealed class ProviderClient<TClient>
    where TClient : class
{
    private readonly HttpClient _http;
    private readonly ProviderRegistration _provider;
    private readonly ILogger _log;
    private readonly TimeProvider _time;

    internal ProviderClient(HttpClient http, ProviderRegistration provider, ILogger log, TimeProvider time)
    {
        _http = http;
        _provider = provider;
        _log = log;
        _time = time;
    }

    /// <summary>Sends <paramref name="request"/> as the action it's called from, and reads a 2xx's body as <typeparamref name="TResponse"/>.</summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The action is the compiler's to fill (CallerMemberName) and refused written by hand (LEVEE023), so no call binds to it.")]
    public Task<Result<TResponse>> SendAsync<TResponse>(ProviderRequest request, CancellationToken ct, [CallerMemberName] string action = "")
        where TResponse : notnull
    {
        ArgumentNullException.ThrowIfNull(request);
        var declared = ProviderActions<TClient>.Find(action);
        if (typeof(TResponse) != typeof(Unit))
        {
            VendorRecords.Hold(typeof(TResponse), _provider.Wire);
        }
        return SendAsync(request, declared, Succeeded<TResponse>, ct);
    }

    /// <summary>
    /// Sends <paramref name="request"/> as the action it's called from, and has <paramref name="read"/> read whatever answer
    /// Levee doesn't answer itself: the action's own statuses (a 404 that means none, a 422 with the vendor's refusal) into the
    /// vendor's records, and <see cref="ProviderReply.Unexpected"/> for anything else.
    /// </summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The action is the compiler's to fill (CallerMemberName) and refused written by hand (LEVEE023), so no call binds to it.")]
    public Task<Result<TResponse>> SendAsync<TResponse>(ProviderRequest request, Func<ProviderReply, Result<TResponse>> read, CancellationToken ct,
        [CallerMemberName] string action = "")
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(read);
        return SendAsync(request, ProviderActions<TClient>.Find(action), read, ct);
    }

    private async Task<Result<TResponse>> SendAsync<TResponse>(ProviderRequest request, ProviderAction action, Func<ProviderReply, Result<TResponse>> read,
        CancellationToken ct)
    {
        var operation = AmbientOperation.Current?.Descriptor;
        HoldToOperation(action, operation);
        var address = _http.BaseAddress ?? throw new InvalidOperationException(
            $"{_provider.Name}'s base address isn't set: set it where it's registered, AddLeveeProvider<{typeof(TClient).Name}>(http => http.BaseAddress = ...).");
        var snapshot = request.Snapshot(address, _provider.Wire);
        using var activity = Dispatcher.Source.StartActivity($"{_provider.Name} {action.Name}", ActivityKind.Client);
        var call = new ProviderCall(_provider, action, snapshot, operation?.Name, activity, _log, _time);
        try
        {
            var result = await ExchangeAsync(call, read, ct);
            call.Ended(result);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            call.Cancelled();
            throw;
        }
        catch
        {
            // A bug (the read's, a handler's): the span ends saying so, and the dispatcher answers it.
            call.Faulted();
            throw;
        }
    }

    private async Task<Result<TResponse>> ExchangeAsync<TResponse>(ProviderCall call, Func<ProviderReply, Result<TResponse>> read, CancellationToken ct)
    {
        using var message = call.Request.Message();
        message.Options.Set(ProviderCall.Key, call);
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested) && call.Failure(e) is { } failure)
        {
            return failure;
        }
        // Past the send's own failures: whatever the action's read throws is its bug, never the vendor's.
        using (response)
        {
            return call.Refused(response) is { } refused
                ? refused
                : read(new ProviderReply(call, response, await response.Content.ReadAsByteArrayAsync(ct)));
        }
    }

    /// <summary>
    /// An action not safe to repeat is sent only from an operation that says it acts outside the platform
    /// (<see cref="Effects.External"/>): a caller tries any other again (a read freely, a write by its idempotency key), and
    /// each try would send the action again. Held before anything is sent.
    /// </summary>
    private void HoldToOperation(ProviderAction action, OperationDescriptor? operation)
    {
        if (action.SafeToRepeat || (operation is not null && operation.Effects.HasFlag(Effects.External)))
        {
            return;
        }
        throw new InvalidOperationException(
            $"{_provider.Name} {action.Name} isn't safe to repeat, and {(operation is null ? "is sent outside any operation" : $"{operation.Name} doesn't declare Effects.External")}: "
            + "a caller tries an operation that doesn't again (a read freely, a write by its idempotency key), and each try would send it again. "
            + "Fix: send it from the handler of an operation declared [Operation(..., Effects = Effects.Write | Effects.External)], which a caller tries again only when it also declares "
            + "Idempotency.Idempotent; or, if the vendor holds the action to an idempotency key it sends, declare it [ProviderAction(..., SafeToRepeat = true)].");
    }

    private static Result<TResponse> Succeeded<TResponse>(ProviderReply reply)
        where TResponse : notnull =>
        (int)reply.Status is >= 200 and < 300 ? reply.Read<TResponse>() : reply.Unexpected();
}
