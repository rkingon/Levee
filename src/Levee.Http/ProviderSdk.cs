namespace Levee.Http;

/// <summary>
/// One SDK call, made in one of its typed client's actions (<c>ProviderClient.SendAsync(call, ct)</c>): which provider's
/// transport it may go through, as what, under which key, and the one request the SDK may make in it. Ambient, so the SDK's
/// request finds it however the SDK reaches its transport; closed as the action's send returns, so a task the SDK left
/// running past it (a paginator enumerated later) finds it closed, and a request still in flight then is cancelled.
/// </summary>
internal sealed class SdkCall(ProviderRegistration provider, ProviderAction action, string? key,
    Func<ProviderRequest, Func<ProviderReply, Result<HttpResponseMessage>>, CancellationToken, Task<Result<HttpResponseMessage>>> send, HttpResponseMessage? stands,
    CancellationToken ct)
{
    private static readonly AsyncLocal<SdkCall?> Running = new();

    private readonly CancellationTokenSource _lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);

    private int _entered;
    private volatile bool _closed;
    private volatile bool _landedBefore;
    private Error? _answered;

    public static SdkCall? Current => Running.Value;

    public ProviderRegistration Provider => provider;

    public ProviderAction Action => action;

    public string? Key => key;

    public bool Closed => _closed;

    /// <summary>What its end is ordered by against a hand-off of its request starting.</summary>
    public Lock Gate { get; } = new();

    /// <summary>
    /// Its request's cancellation, whatever token the SDK passes: the action's caller's, and the call's end, so nothing of it
    /// is sent, or waited on, once its action has returned.
    /// </summary>
    public CancellationToken Lifetime { get; private set; }

    /// <summary>The first failure Levee answered for its request: the call's answer, whatever the SDK made of it after.</summary>
    public Error? Answered => Volatile.Read(ref _answered);

    /// <summary>
    /// Whether an <see cref="Acts.Once"/> call's read found an earlier send of its key landed, so its request wasn't sent: what
    /// the read found is the call's answer, whatever the SDK made of it after.
    /// </summary>
    public bool LandedBefore => _landedBefore;

    /// <summary>Whether <paramref name="answer"/> stands for an earlier send found landed, no answer of the vendor's to hand the SDK.</summary>
    public bool Landed(HttpResponseMessage answer) => ReferenceEquals(answer, stands) && (_landedBefore = true);

    public Task<Result<HttpResponseMessage>> SendAsync(ProviderRequest request, Func<ProviderReply, Result<HttpResponseMessage>> read, CancellationToken ct) =>
        send(request, read, ct);

    /// <summary>Whether this is the call's first request: a call is one send of its action, so a second is never sent.</summary>
    public bool Admit() => Interlocked.Increment(ref _entered) == 1;

    public void Answer(Error error) => Interlocked.CompareExchange(ref _answered, error, null);

    public Restore Enter()
    {
        Lifetime = _lifetime.Token;
        var outer = Running.Value;
        Running.Value = this;
        return new Restore(outer, this);
    }

    public readonly struct Restore(SdkCall? outer, SdkCall ended) : IDisposable
    {
        public void Dispose()
        {
            lock (ended.Gate)
            {
                ended._closed = true;
            }
            ended._lifetime.Cancel();
            ended._lifetime.Dispose();
            Running.Value = outer;
        }
    }
}

/// <summary>
/// The transport a vendor's SDK is handed (<see cref="ProviderClient{TClient}.Transport"/>): each request the SDK makes is
/// taken as one of its typed client's actions, the one whose SDK call is running, and sent through that client, so it has
/// the provider's timeouts, retries, failures, records and logs. It holds no connection of its own: an SDK that caches it,
/// or disposes it, changes nothing. A request no action of its provider's is running is never sent, and neither is a
/// second in one action's call (the SDK's own retry, or an operation it makes in several requests).
/// </summary>
internal sealed class SdkTransport(ProviderRegistration provider, TimeProvider time) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Judged before the SDK's body is read: a request that isn't sent costs nothing of its upload.
        if (SdkCall.Current is not { Closed: false } call || !ReferenceEquals(call.Provider, provider))
        {
            throw new InvalidOperationException(SdkChecks.Undeclared.Format(provider.Name, request.Method));
        }
        if (!call.Admit())
        {
            throw new InvalidOperationException(SdkChecks.SentAgain.Format(provider.Name, call.Action.Name));
        }
        // The call's one deadline runs from here, through the SDK's upload and the send after it: a stream that stalls is the
        // call's failure, not a hang, and what it took is what the send has left. Both are under the action's own cancellation
        // and its call's end, whatever token the SDK passes.
        var started = time.GetTimestamp();
        using var sending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, call.Lifetime);
        ProviderRequest taken;
        using (var deadline = new CancellationTokenSource(provider.Options.TotalTimeout, time))
        using (var captured = CancellationTokenSource.CreateLinkedTokenSource(sending.Token, deadline.Token))
        {
            try
            {
                taken = (await ProviderRequest.TakenAsync(request, captured.Token)).Since(started).Within(call);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Its action returned while the upload was read: what's sent is only what an open call made.
                if (call.Closed)
                {
                    throw new InvalidOperationException(SdkChecks.Undeclared.Format(provider.Name, request.Method));
                }
                if (!sending.IsCancellationRequested)
                {
                    throw Answered(call, Error.Unavailable(LeveeErrors.ProviderUnavailable, $"{provider.Name} {call.Action.Name}'s SDK didn't hand over its request in time."));
                }
                throw;
            }
        }
        // Its action's call may have ended while the upload was read: what's sent is still only what an open call made.
        if (call.Closed)
        {
            throw new InvalidOperationException(SdkChecks.Undeclared.Format(provider.Name, request.Method));
        }
        var answered = await call.SendAsync(call.Key is { } key ? taken.WithIdempotencyKey(key) : taken, Handed, sending.Token);
        if (!answered.IsSuccess)
        {
            throw Answered(call, answered.Error);
        }
        if (call.Landed(answered.Value))
        {
            throw new ProviderAnsweredException($"{provider.Name} {call.Action.Name} landed under its key before, and isn't sent again.");
        }
        // The SDK's answer is to the request it made, as a transport's is.
        answered.Value.RequestMessage = request;
        return answered.Value;
    }

    private static ProviderAnsweredException Answered(SdkCall call, Error error)
    {
        call.Answer(error);
        return new ProviderAnsweredException(error.Message);
    }

    /// <summary>
    /// What the SDK reads itself: every answer Levee doesn't answer, but a 401, which is the vendor refusing the credential the
    /// SDK signed with, and a redirect, which is never followed.
    /// </summary>
    private static Result<HttpResponseMessage> Handed(ProviderReply reply) => (int)reply.Status switch
    {
        401 => reply.CredentialRefused("the vendor refused the credential its SDK sent"),
        >= 300 and < 400 => reply.Unexpected("a redirect, which isn't followed"),
        _ => reply.Handed(),
    };
}

/// <summary>What Levee answered in place of an SDK's request (a failure, an earlier send found landed), thrown through the SDK to the action's send, which answers it.</summary>
internal sealed class ProviderAnsweredException(string message) : Exception(message);

internal static class SdkChecks
{
    public static readonly RunTimeCheck Undeclared = new("Vendor calls",
        "{0}'s SDK sent a {1} request outside any of its typed client's actions: nothing declares what it does at the vendor, and it isn't sent. "
        + "Fix: make each SDK call in an action of its typed client, [ProviderAction(\"<your-action>\", Acts.Reads)] (or Acts.Idempotently, Acts.ByKey, Acts.Once) "
        + "public Task<Result<YourSdkResult>> <YourActionAsync>(CancellationToken ct) => <yourClient>.SendAsync<YourSdkResult>(async t => await <yourSdkCall>(t), ct); "
        + "enumerate an SDK's paginator inside the action, and make an operation the SDK sends in several requests one action per request.");

    public static readonly RunTimeCheck SentAgain = new("Vendor calls",
        "{0} {1}'s SDK sent a second request in one call of the action, which isn't sent: a call is one send of its action, and Levee's retries are its attempts, "
        + "so an SDK's own retry would send it again past what the action declares. "
        + "Fix: set the SDK's own retries off (AWS: MaxErrorRetry = 0); an operation the SDK sends in several requests is one action per request.");

    public static readonly RunTimeCheck Once = new("Vendor calls",
        "{0} {1} acts once (Acts.Once), and its SDK call was made without the read that says whether an earlier send of its key landed: a run after a lost answer would send it again blind. "
        + "Fix: hand Levee the send id and that read, <yourClient>.SendAsync<YourSdkResult>(async t => await <yourSdkCall>(t), <yourSendId>, ct => <yourLandedRead>(<yourSendId>, ct), ct), "
        + "the read answering Landing<YourSdkResult>.Unknown where the vendor can't tell; if the SDK sends the vendor's idempotency key, declare it [ProviderAction(\"{1}\", Acts.ByKey)] instead, "
        + "<yourClient>.SendAsync<YourSdkResult>(async (key, t) => await <yourSdkCall>(key, t), <yourSendId>, ct).");

    public static readonly RunTimeCheck KeyMissing = new("Vendor calls",
        "{0} {1} is held to its key, and its SDK call was sent with none: every send of it (a retry, a job's, a run after a crash) would be a new act at the vendor. "
        + "Fix: hand Levee the send id, and the SDK the key its call is handed as its idempotency key, <yourClient>.SendAsync<YourSdkResult>(async (key, t) => await <yourSdkCall>(key, t), <yourSendId>, ct), "
        + "the send id taken from what the operation was asked (its job's input).");
}
