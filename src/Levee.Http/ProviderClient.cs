using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;

namespace Levee.Http;

/// <summary>
/// What a typed provider client sends through: its vendor's base address and authentication, configured once where it's
/// registered, its timeouts and retries, its failures as Levee's, an event and a log per attempt. Each send is made from one
/// of <typeparamref name="TClient"/>'s actions, the method marked <see cref="ProviderActionAttribute"/> it's called in,
/// which says what it does at the vendor. Made only by its registration, so no other HttpClient reaches the vendor.
/// </summary>
/// <remarks>
/// An action that changes the vendor's state (<see cref="Acts.Idempotently"/>, <see cref="Acts.ByKey"/>) is sent only from
/// the handler of an operation that declares <see cref="Effects.External"/>; a keyed one carries its key on every attempt.
/// Its bodies are the vendor's records.
/// Failures: a rate limit is <see cref="LeveeErrors.ProviderRateLimited"/>; a vendor unreached, a 408, a 5xx, a timeout or an
/// answer cut off <see cref="LeveeErrors.ProviderUnavailable"/>, each with the vendor's wait when it says, and tried again
/// within the call when it names none; an answer the action doesn't read <see cref="LeveeErrors.ProviderUnexpectedResponse"/>.
/// The caller's cancellation is thrown, never answered.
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
            VendorRecords.Hold(typeof(TResponse));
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
        var snapshot = request.Snapshot(address, _provider.Wire, action, _provider.Name);
        var before = Activity.Current;
        // Started and stopped as the dispatcher's spans are, so a listener that throws is logged and never the vendor's answer.
        var activity = Telemetry.Start($"{_provider.Name} {action.Name}", links: null, before, _log, ActivityKind.Client);
        try
        {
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
        finally
        {
            Telemetry.Stop(activity, before, _log);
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
    /// An action that changes the vendor's state is sent only from an operation that says it acts outside the platform
    /// (<see cref="Effects.External"/>): the catalog is what an operation is known by, and one that charges, messages or
    /// deletes says so there, however harmless its repeat. Held before anything is sent, so an admission or an access policy
    /// (no operation is current there) changes nothing at a vendor either.
    /// </summary>
    private void HoldToOperation(ProviderAction action, OperationDescriptor? operation)
    {
        if (action.Acts == Acts.Reads || (operation is not null && operation.Effects.HasFlag(Effects.External)))
        {
            return;
        }
        throw new InvalidOperationException(
            $"{_provider.Name} {action.Name} changes the vendor's state (Acts.{action.Acts}), and {(operation is null ? "is sent outside any operation's handler" : $"{operation.Name} doesn't declare Effects.External")}: "
            + "what an operation does outside the platform is declared in the catalog. "
            + "Fix: send it from the handler of an operation declared [Operation(..., Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]; "
            + "or, if it changes nothing at the vendor (a lookup, a quote), declare it [ProviderAction(..., Acts.Reads)].");
    }

    private static Result<TResponse> Succeeded<TResponse>(ProviderReply reply)
        where TResponse : notnull =>
        (int)reply.Status is >= 200 and < 300 ? reply.Read<TResponse>() : reply.Unexpected();
}
