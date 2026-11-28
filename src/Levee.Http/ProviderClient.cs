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
        where TResponse : notnull =>
        SendAsync(request, Succeeded<TResponse>, ct, action);

    /// <summary>
    /// Sends <paramref name="request"/> as the action it's called from, and has <paramref name="read"/> read whatever answer
    /// Levee doesn't answer itself: the action's own statuses (a 404 that means none, a 422 with the vendor's refusal) into the
    /// vendor's records, and <see cref="ProviderReply.Unexpected"/> for anything else.
    /// </summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The action is the compiler's to fill (CallerMemberName) and refused written by hand (LEVEE023), so no call binds to it.")]
    public async Task<Result<TResponse>> SendAsync<TResponse>(ProviderRequest request, Func<ProviderReply, Result<TResponse>> read, CancellationToken ct,
        [CallerMemberName] string action = "")
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(read);
        var declared = ProviderActions<TClient>.Find(action);
        var address = _http.BaseAddress ?? throw new InvalidOperationException(
            $"{_provider.Name}'s base address isn't set: set it where it's registered, AddLeveeProvider<{typeof(TClient).Name}>(http => http.BaseAddress = ...).");
        using var activity = Dispatcher.Source.StartActivity($"{_provider.Name} {declared.Name}", ActivityKind.Client);
        var call = new ProviderCall(_provider, declared, AmbientOperation.Current?.Descriptor.Name, activity, _log, _time);
        using var message = request.ToMessage(address, _provider.Wire);
        message.Options.Set(ProviderCall.Key, call);
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            call.Cancelled();
            throw;
        }
        catch (Exception e) when (call.Failure(e) is { } failure)
        {
            call.Ended<TResponse>(failure, request, reply: null);
            return failure;
        }
        Result<TResponse> result;
        ProviderReply? reply = null;
        // Past the send's own failures: whatever the action's read throws is its bug, never the vendor's.
        using (response)
        {
            if (call.Refused(response) is { } refused)
            {
                result = refused;
            }
            else
            {
                reply = new ProviderReply(call, response, await response.Content.ReadAsByteArrayAsync(ct));
                result = read(reply);
            }
        }
        call.Ended(result, request, reply);
        return result;
    }

    private static Result<TResponse> Succeeded<TResponse>(ProviderReply reply)
        where TResponse : notnull =>
        (int)reply.Status is >= 200 and < 300 ? reply.Read<TResponse>() : reply.Unexpected();
}
