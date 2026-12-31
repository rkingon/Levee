using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Client;

public sealed class LeveeClientOptions
{
    /// <summary>
    /// Where the platform maps its operations (its <c>o.Paths.Operations</c>), beneath the client's <c>BaseAddress</c>, which
    /// names where the platform is mounted (<c>https://example.com/api/</c>).
    /// </summary>
    public string Prefix { get; set; } = "/ops";

    /// <summary>
    /// How many times a transient failure (<see cref="Error.Transient"/>) is tried again before it's answered. A write is
    /// retried under the idempotency key it was first sent with, so a retry after a lost response gets the first result. What
    /// one did outside the platform (<see cref="Effects.External"/>) is harmless to repeat, as it declares
    /// (<see cref="Idempotency.Idempotent"/>, LEVEE105).
    /// </summary>
    public int Retries { get; set; } = 2;

    /// <summary>The wait before the first retry, doubled each time, unless the failure says when to come back.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// How long after its first send a call is still sent again. A write's key is the platform's for its
    /// <c>LeveeOptions.IdempotencyKeyLifetime</c> (24 hours, from just before its commit), so a window well inside that is what
    /// makes a retry find the first result rather than write again.
    /// </summary>
    public TimeSpan RetryWindow { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Whether each write carries an idempotency key. Off for a client that sends as no one (what anyone may do), whose
    /// caller the platform can't tell apart from anyone else's, so it holds no key: its writes are sent once, never retried.
    /// A web (Levee.Web) whose visitors may sign in leaves it on: a signed-out visitor's write goes with no key, and once.
    /// </summary>
    public bool IdempotencyKeys { get; set; } = true;

    /// <summary>The clock its retries wait by and its window is measured on.</summary>
    internal TimeProvider Time { get; set; } = TimeProvider.System;
}

/// <summary>
/// A platform's operations over HTTP, typed by a Contracts project's catalog (<c>LeveeCatalog.Catalog</c>; a web's,
/// <c>LeveeWebCatalog.Catalog</c>, every Contracts project it references), on the contract
/// wire the platform itself reads and writes, so what it refuses is refused here the same way. Authentication is the app's,
/// a handler on the <see cref="HttpClient"/> (<c>AddLeveeClient(...).AddHttpMessageHandler&lt;T&gt;()</c>). Anything that
/// isn't the platform's own answer (a connection refused, a body cut off, a sign-in page, what the contract doesn't read, a
/// problem that disagrees with its status) is <see cref="ErrorKind.Unavailable"/> <see cref="LeveeErrors.Unreachable"/>; the
/// caller's cancellation is thrown, never answered.
/// </summary>
[Brief("Another service, a CLI or a web calling the platform",
    Shape = "Levee.Client in a Client project: AddLeveeClient with a Contracts project's LeveeCatalog (in a web, LeveeWebCatalog: every Contracts project it references, a module's too), then SendAsync(operation) for a typed Result; resending a lost write, SendAsync(operation, key, ct). Never its own HttpClient aimed at /ops.",
    Index = "`AddLeveeClient(...)`, then `LeveeClient.SendAsync(operation)`",
    Doc = "docs/clients.md#You write")]
public sealed class LeveeClient(HttpClient http, OperationCatalog catalog, LeveeClientOptions? options = null)
{
    private readonly LeveeClientOptions _options = options ?? new();

    /// <summary>
    /// Sends <paramref name="operation"/> and answers its result, or its failure. A write carries an idempotency key of its
    /// own, kept across its retries, so what it commits in its own transaction is written once however many times it's sent
    /// within <see cref="LeveeClientOptions.RetryWindow"/>; an operation it sends that commits on its own isn't held by that key.
    /// Sent from a web's post fragment by whoever is signed in as it's sent (a guest the post itself started too), a write's
    /// key is its form's instead (<c>Levee.Web</c>'s <c>HxForm</c>), so the form sent again after its answer was lost gets the
    /// first answer.
    /// </summary>
    public Task<Result<TResult>> SendAsync<TResult>(IOperation<TResult> operation, CancellationToken ct) =>
        SendAsync(operation, idempotencyKey: null, ct);

    /// <summary>
    /// As <see cref="SendAsync{TResult}(IOperation{TResult}, CancellationToken)"/>, under the caller's own key: a write sent
    /// again with the same <paramref name="idempotencyKey"/> by the same caller, in the same scope, with the same input,
    /// within the platform's <c>IdempotencyKeyLifetime</c>, answers what the first committed rather than writing twice (or
    /// <c>idempotency.replayed</c>, if that answer carried a <c>[Secret]</c>); other input under a key that committed is
    /// <c>idempotency.mismatch</c>, though a change only to a <c>[Secret]</c> member of it isn't other input. Null is the
    /// key the other overload sends; a read ignores it. Refused before it's sent
    /// (<c>idempotency.invalid_key</c>) when it isn't 1 to 255 visible ASCII characters, which a header carries intact, or
    /// the client holds no keys (<see cref="LeveeClientOptions.IdempotencyKeys"/>). From a web, a signed-out visitor's write
    /// goes with no key, this one dropped, and is sent once.
    /// </summary>
    public async Task<Result<TResult>> SendAsync<TResult>(IOperation<TResult> operation, string? idempotencyKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var found = Find(operation);
        if (!found.IsSuccess)
        {
            return found.Error;
        }
        var (descriptor, input) = found.Value;
        // Asked once, before a form's key is taken: a send as no one takes none, so it neither numbers nor refuses one.
        var noOne = SentAsNoOne.Now;
        if (idempotencyKey is null && !descriptor.ReadOnly && _options.IdempotencyKeys && !noOne)
        {
            idempotencyKey = FormKey.Take(descriptor.Name);
        }
        if (idempotencyKey is not null && !descriptor.ReadOnly)
        {
            // Stricter than the platform's: a header carries no character past ASCII, and loses the spaces at its edges.
            if (!FormKey.IsKey(idempotencyKey))
            {
                return Error.Validation(LeveeErrors.InvalidIdempotencyKey,
                    $"{descriptor.Name}'s idempotency key isn't one this client sends: 1 to 255 characters, each visible ASCII.");
            }
            if (!_options.IdempotencyKeys)
            {
                return Error.Validation(LeveeErrors.InvalidIdempotencyKey,
                    $"{descriptor.Name} was given an idempotency key by a client that holds none (LeveeClientOptions.IdempotencyKeys is off, for callers who don't sign in, whose key the platform refuses).");
            }
        }
        var key = descriptor.ReadOnly || !_options.IdempotencyKeys || noOne ? null : idempotencyKey ?? Guid.CreateVersion7().ToString();
        var answered = await PostAsync(descriptor, input, key, origin: null, ContractWire.ReadResult, ct);
        return answered.IsSuccess ? Result<TResult>.Success((TResult)answered.Value!) : answered.Error;
    }

    /// <summary>
    /// <paramref name="input"/> sent to <paramref name="descriptor"/>'s operation as it is, answered with the platform's JSON once
    /// the contract reads it: what Levee.Assistant sends for a model's call. A write goes under a key of its own, kept across its
    /// retries, never a form's (a model's calls repeat none of a post's); <paramref name="origin"/> is what the call says sent it
    /// (<see cref="ReportedOrigin"/>).
    /// </summary>
    internal Task<Result<JsonElement>> SendWireAsync(OperationDescriptor descriptor, JsonElement input, string? origin, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var key = descriptor.ReadOnly || !_options.IdempotencyKeys || SentAsNoOne.Now ? null : Guid.CreateVersion7().ToString();
        return PostAsync(descriptor, input, key, origin, (descriptor, wire, unread) =>
        {
            var read = ContractWire.ReadResult(descriptor, wire, unread);
            return read.IsSuccess ? Result<JsonElement>.Success(wire) : read.Error;
        }, ct);
    }

    /// <summary>
    /// The names <c>GET</c> on the operations' path lists to this client's caller, at <paramref name="place"/> where one is
    /// named, as the platform lists them; said to come from <paramref name="origin"/> (<see cref="ReportedOrigin"/>).
    /// </summary>
    internal async Task<Result<IReadOnlySet<string>>> ListedAsync(ListingPlace? place, string? origin, CancellationToken ct)
    {
        var query = place?.Scope is { } scope ? $"?scope={Uri.EscapeDataString(scope)}" : place?.Parent is { } parent ? $"?parent={Uri.EscapeDataString(parent)}" : "";
        var ui = UiOrigin.Header;
        return await WithRetriesAsync<IReadOnlySet<string>>(_options.Retries, async () =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Listing(query));
            UiOrigin.Stamp(request, ui);
            if (origin is not null)
            {
                request.Headers.Add(ReportedOrigin.Header, origin);
            }
            using var deadline = Deadline(ct);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!response.IsSuccessStatusCode)
            {
                return await FailureAsync(response, deadline, ct);
            }
            if (await ReadWholeAsync(response, deadline, ct) is { } stalled)
            {
                return stalled;
            }
            if (!Is(response, "application/json"))
            {
                return NotThePlatform(response);
            }
            await using var content = await response.Content.ReadAsStreamAsync(ct);
            JsonElement listed;
            try
            {
                listed = (await JsonDocument.ParseAsync(content, cancellationToken: ct)).RootElement.Clone();
            }
            catch (JsonException e)
            {
                return Unreachable($"The listing was answered with what isn't JSON: {e.Message}", RetryAfter(response.Headers.RetryAfter, _options.Time));
            }
            if (listed.ValueKind != JsonValueKind.Array || !listed.EnumerateArray().All(o => o.ValueKind == JsonValueKind.Object
                    && o.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String))
            {
                return Unreachable("The listing was answered with what isn't the platform's: an array of operations, each with its name.",
                    RetryAfter(response.Headers.RetryAfter, _options.Time));
            }
            return Result<IReadOnlySet<string>>.Success(listed.EnumerateArray().Select(o => o.GetProperty("name").GetString()!).ToHashSet(StringComparer.Ordinal));
        }, ct);
    }

    /// <summary>The catalog this client sends by.</summary>
    internal OperationCatalog Catalog => catalog;

    private async Task<Result<T>> PostAsync<T>(OperationDescriptor descriptor, JsonElement input, string? key, string? origin,
        Func<OperationDescriptor, JsonElement, Func<string, Error>, Result<T>> read, CancellationToken ct)
    {
        var body = System.Text.Encoding.UTF8.GetBytes(input.GetRawText());
        var ui = UiOrigin.Header;
        var retries = descriptor.MayTryAgain(writesHeld: key is not null) ? _options.Retries : 0;
        return await WithRetriesAsync<T>(retries, async () =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Path(descriptor.Name)) { Content = new ByteArrayContent(body) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            if (key is not null)
            {
                request.Headers.Add("Idempotency-Key", key);
            }
            UiOrigin.Stamp(request, ui);
            if (origin is not null)
            {
                request.Headers.Add(ReportedOrigin.Header, origin);
            }
            using var deadline = Deadline(ct);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!response.IsSuccessStatusCode)
            {
                return await FailureAsync(response, deadline, ct);
            }
            if (await ReadWholeAsync(response, deadline, ct) is { } stalled)
            {
                return stalled;
            }
            if (!Is(response, "application/json"))
            {
                return NotThePlatform(response);
            }
            // Whatever answered may say when to come back, whatever it sent.
            var retryAfter = RetryAfter(response.Headers.RetryAfter, _options.Time);
            await using var content = await response.Content.ReadAsStreamAsync(ct);
            JsonElement wire;
            try
            {
                wire = (await JsonDocument.ParseAsync(content, cancellationToken: ct)).RootElement.Clone();
            }
            catch (JsonException e)
            {
                return Unreachable($"{descriptor.Name} was answered with what isn't JSON: {e.Message}", retryAfter);
            }
            return read(descriptor, wire, message => Unreachable(message, retryAfter));
        }, ct);
    }

    /// <summary>
    /// Opens <paramref name="subscription"/>'s stream: its items as they come, ended by the platform's last failure if it
    /// fails. The stream is the caller's to dispose, whether or not it's read: that's what closes it.
    /// </summary>
    public async Task<Result<LeveeSubscription<TItem>>> SubscribeAsync<TItem>(ISubscription<TItem> subscription, CancellationToken ct)
    {
        var opened = await OpenAsync(subscription, after: null, ct);
        return opened.IsSuccess
            ? new LeveeSubscription<TItem>(opened.Value.Response, opened.Value.Descriptor, item => (TItem)item!, control: null, resuming: false)
            : opened.Error;
    }

    /// <summary>
    /// Opens <paramref name="subscription"/>'s stream to resume it past <paramref name="after"/>, a position an earlier one
    /// handed (<see cref="ResumableEventKind.Position"/>), or anew where it's null. Read in order: first
    /// <see cref="ResumableEventKind.Resumed"/> (what follows changed since <paramref name="after"/>) or
    /// <see cref="ResumableEventKind.Reset"/> (what follows is what is: discard what's held, a fresh open's first too); then its
    /// items, each run of them followed by the position past it, to resume from. A reset may come again in a replay, meaning
    /// the same. A subscription whose handler doesn't resume (or a platform that resumes none) is a reset, then its items.
    /// </summary>
    public async Task<Result<LeveeSubscription<ResumableEvent<TItem>>>> ResumeAsync<TItem>(ISubscription<TItem> subscription, string? after, CancellationToken ct)
    {
        // Only what a platform hands out is sent back: anything else (a browser's URL can carry anything) opens anew.
        var held = Position(after) ? after : null;
        var opened = await OpenAsync(subscription, held, ct);
        return opened.IsSuccess
            ? new LeveeSubscription<ResumableEvent<TItem>>(opened.Value.Response, opened.Value.Descriptor, item => new ResumableEvent<TItem>(ResumableEventKind.Item, (TItem)item!, null),
                (kind, position) => new ResumableEvent<TItem>(kind, default!, position), resuming: held is not null)
            : opened.Error;
    }

    /// <summary>Whether <paramref name="text"/> can be a position a platform handed out: sealed, URL-safe and at most 2,048 characters.</summary>
    internal static bool Position([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? text) =>
        text is { Length: > 0 and <= 2048 } && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private async Task<Result<(HttpResponseMessage Response, OperationDescriptor Descriptor)>> OpenAsync(IOperation subscription, string? after, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        var found = Find(subscription);
        if (!found.IsSuccess)
        {
            return found.Error;
        }
        var (descriptor, input) = found.Value;
        var ui = UiOrigin.Header;
        var opened = await WithRetriesAsync<HttpResponseMessage>(_options.Retries, async () =>
        {
            // The open is held to the client's timeout, not the stream it opens.
            using var deadline = Deadline(ct);
            var request = new HttpRequestMessage(HttpMethod.Get, Path(descriptor.Name, $"/events?input={Uri.EscapeDataString(input.GetRawText())}"));
            UiOrigin.Stamp(request, ui);
            if (after is not null)
            {
                request.Headers.TryAddWithoutValidation("Last-Event-ID", after);
            }
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.IsSuccessStatusCode && Is(response, "text/event-stream"))
            {
                return Result<HttpResponseMessage>.Success(response);
            }
            using (response)
            {
                if (response.IsSuccessStatusCode)
                {
                    return NotThePlatform(response);
                }
                return await FailureAsync(response, deadline, ct);
            }
        }, ct);
        return opened.IsSuccess ? (opened.Value, descriptor) : opened.Error;
    }

    /// <summary>The operation's contract and its input on the wire, refused as the platform would refuse it.</summary>
    private Result<(OperationDescriptor Descriptor, JsonElement Input)> Find(IOperation operation)
    {
        if (catalog.Find(operation.GetType()) is not { } descriptor)
        {
            return Error.NotFound(LeveeErrors.UnknownOperation, $"{operation.GetType().Name} isn't in the catalog this client was given.");
        }
        // Written as the wire carries it, refused here exactly as the platform would refuse it on reading it back.
        var input = ContractWire.Snapshot(descriptor, operation);
        return input.IsSuccess ? (descriptor, input.Value.Wire) : input.Error;
    }

    private Uri Path(string name, string? query = null) => Operations($"/{name}{query}");

    /// <summary>Where the platform lists its operations: the operations' path itself.</summary>
    private Uri Listing(string query) => Operations(query);

    private Uri Operations(string rest) =>
        AppPaths.Problem(Rooted(_options.Prefix)) is { } problem
            ? throw new InvalidOperationException($"LeveeClientOptions.Prefix is '{_options.Prefix}', and {problem}: it names the platform's o.Paths.Operations, "
                + "a path beneath the client's BaseAddress. Fix: AddLeveeClient(catalog, http => http.BaseAddress = <YourPlatformUri>, o => o.Prefix = \"/<your-path>\").")
            : Mount.At(http, $"{_options.Prefix.Trim('/')}{rest}");

    // 0.14 sent "ops" relative to a base address ending in /, which is where "/ops" goes beneath it now: read from the base
    // address either way, and held to the same checks.
    private static string? Rooted(string? prefix) => prefix switch
    {
        null or "" => prefix,
        _ when prefix.Length > 1 && prefix.EndsWith('/') => Rooted(prefix.TrimEnd('/')),
        ['/', ..] => prefix,
        _ => "/" + prefix,
    };

    /// <summary>Sends, and sends again after a transient failure, never past <see cref="LeveeClientOptions.RetryWindow"/> from the first send.</summary>
    private async Task<Result<T>> WithRetriesAsync<T>(int retries, Func<Task<Result<T>>> send, CancellationToken ct)
    {
        var time = _options.Time;
        var since = time.GetTimestamp();
        for (var attempt = 0; ; attempt++)
        {
            Result<T> answered;
            try
            {
                answered = await send();
            }
            // A body cut off is an IOException (HttpIOException) as it's read, past the status that said it was coming.
            catch (Exception e) when (e is HttpRequestException or IOException && !ct.IsCancellationRequested)
            {
                answered = Unreachable($"The platform couldn't be reached: {e.Message}");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                answered = Unreachable("The platform didn't answer in time.");
            }
            var delay = answered.IsSuccess ? TimeSpan.Zero : answered.Error.RetryAfter ?? _options.RetryDelay * Math.Pow(2, attempt);
            // A retry that would be sent past the window isn't waited for: the failure is the answer now.
            if (answered.IsSuccess || !answered.Error.Transient || attempt >= retries || time.GetElapsedTime(since) + delay > _options.RetryWindow)
            {
                return answered;
            }
            await Task.Delay(delay, time, ct);
            // And none is sent past it, however late the wait ended.
            if (time.GetElapsedTime(since) > _options.RetryWindow)
            {
                return answered;
            }
        }
    }

    /// <summary>
    /// The platform's problem, read back into its error within the send's deadline, and no further than a failure is read;
    /// anything else (a proxy's page) is the platform out of reach.
    /// </summary>
    private Task<Error> FailureAsync(HttpResponseMessage response, CancellationTokenSource deadline, CancellationToken ct) =>
        ProblemResponse.ReadAsync(response, _options.Time, deadline.Token, ct);

    /// <summary>One send's time, from before it's sent to the last byte of its answer: the client's own timeout.</summary>
    private CancellationTokenSource Deadline(CancellationToken ct)
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(http.Timeout);
        return deadline;
    }

    /// <summary>
    /// An answer's body, read whole by its send's deadline; null once it's read. One that stalls past it, or breaks off, is the
    /// platform out of reach, as whatever answered said when to come back (its headers arrived).
    /// </summary>
    private async Task<Error?> ReadWholeAsync(HttpResponseMessage response, CancellationTokenSource deadline, CancellationToken ct)
    {
        try
        {
            await response.Content.LoadIntoBufferAsync(deadline.Token);
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Unreachable("The platform didn't answer in time.", RetryAfter(response.Headers.RetryAfter, _options.Time));
        }
        // A body cut off is an IOException (HttpIOException) as it's read; one that won't decode as its encoding says, an
        // InvalidDataException.
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException && !ct.IsCancellationRequested)
        {
            return Unreachable($"The platform's answer broke off: {e.Message}", RetryAfter(response.Headers.RetryAfter, _options.Time));
        }
    }

    private static TimeSpan? RetryAfter(RetryConditionHeaderValue? header, TimeProvider time) => ProblemResponse.RetryAfter(header, time);

    private static bool Is(HttpResponseMessage response, string mediaType) => ProblemResponse.Is(response, mediaType);

    /// <summary>An answer that isn't the platform's contract; whatever gave it may still say when to come back.</summary>
    private Error NotThePlatform(HttpResponseMessage response) =>
        Unreachable($"Something answered {(int)response.StatusCode} as {response.Content.Headers.ContentType?.MediaType ?? "nothing"}, not the platform's contract (a sign-in page, a proxy).",
            RetryAfter(response.Headers.RetryAfter, _options.Time));

    internal static Error Unreachable(string message) => Unreachable(message, retryAfter: null);

    private static Error Unreachable(string message, TimeSpan? retryAfter) => ProblemResponse.Unreachable(message, retryAfter);
}

/// <summary>
/// An open subscription's items, read once, as they come. It holds the stream open until it's disposed (or read to its
/// end); disposing it, read or not, closes it.
/// </summary>
public sealed class LeveeSubscription<TItem> : IAsyncEnumerable<TItem>, IAsyncDisposable
{
    private readonly HttpResponseMessage _response;
    private readonly OperationDescriptor _descriptor;
    private readonly Func<object?, TItem> _item;
    private readonly Func<ResumableEventKind, string?, TItem>? _control;
    private readonly bool _resuming;
    private int _read;
    private readonly TaskCompletionSource _following = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <param name="item">An item as it's read, as this stream yields it.</param>
    /// <param name="control">What a resumable stream says beside its items, as this stream yields it; null to yield items alone.</param>
    /// <param name="resuming">Whether it was opened with a position to resume past.</param>
    internal LeveeSubscription(HttpResponseMessage response, OperationDescriptor descriptor, Func<object?, TItem> item,
        Func<ResumableEventKind, string?, TItem>? control, bool resuming)
    {
        _response = response;
        _descriptor = descriptor;
        _item = item;
        _control = control;
        _resuming = resuming;
        Resumes = response.Headers.TryGetValues(SubscriptionResuming.Header, out var resumes) && resumes.SequenceEqual(["1"]);
    }

    /// <summary>
    /// Whether the platform said its handler has sent what is and follows what changes: an item read once this is true is
    /// one that changed since the stream opened, any before it the subscription's opening read. A web whose page already
    /// shows what is skips those (Levee.Web's live pages).
    /// </summary>
    internal bool Following => _following.Task.IsCompleted;

    /// <summary>
    /// Done once the platform says so (<see cref="Following"/>), while the stream is read: what a reader that brings its page
    /// up to date as the subscription starts following waits on, since no item need come with it.
    /// </summary>
    internal Task Followed => _following.Task;

    /// <summary>
    /// Whether the platform said the subscription ended on its own (its handler's stream done), read as its last event: what
    /// tells it from a stream that just stopped, which a reader that follows on (a live page) opens again.
    /// </summary>
    internal bool Completed { get; private set; }

    /// <summary>Whether the platform resumes this stream: it hands positions, and says whether one it was given was resumed past.</summary>
    internal bool Resumes { get; }

    public ValueTask DisposeAsync()
    {
        _response.Dispose();
        return ValueTask.CompletedTask;
    }

    public IAsyncEnumerator<TItem> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
        Interlocked.Exchange(ref _read, 1) == 0
            ? Items(cancellationToken).GetAsyncEnumerator(cancellationToken)
            : throw new InvalidOperationException("A stream is read once.");

    private async IAsyncEnumerable<TItem> Items([EnumeratorCancellation] CancellationToken ct)
    {
        using (_response)
        {
            // A fresh open says first that what follows is what is; one opened with a position waits for the platform to say
            // which, unless it resumes nothing (a handler that reads whole, a platform from before resuming).
            if (_control is not null && !(_resuming && Resumes))
            {
                yield return _control(ResumableEventKind.Reset, null);
            }
            await using var stream = await _response.Content.ReadAsStreamAsync(ct);
            await using var items = SseParser.Create(stream).EnumerateAsync(ct).GetAsyncEnumerator(ct);
            while (true)
            {
                try
                {
                    if (!await items.MoveNextAsync())
                    {
                        yield break;
                    }
                }
                catch (Exception e) when (e is IOException or HttpRequestException && !ct.IsCancellationRequested)
                {
                    throw new OperationFailedException(LeveeClient.Unreachable($"{_descriptor.Name}'s stream broke off: {e.Message}"));
                }
                var current = items.Current;
                if (current.EventType == "following")
                {
                    _following.TrySetResult();
                    continue;
                }
                if (current.EventType == SubscriptionCompleted.Event)
                {
                    Completed = true;
                    yield break;
                }
                if (_control is not null && Resumes)
                {
                    switch (current.EventType)
                    {
                        case SubscriptionResuming.Position:
                            yield return _control(ResumableEventKind.Position, string.IsNullOrEmpty(current.EventId) ? null : current.EventId);
                            continue;
                        case SubscriptionResuming.Resumed:
                            yield return _control(ResumableEventKind.Resumed, null);
                            continue;
                        case SubscriptionResuming.Reset:
                            yield return _control(ResumableEventKind.Reset, null);
                            continue;
                    }
                }
                // An item is a message, the stream's end an error; any other event (a keepalive) carries neither.
                if (current.EventType is SseParser.EventTypeDefault or "error")
                {
                    yield return _item(Item(current));
                }
            }
        }
    }

    /// <summary>An item, or the stream's last word: an <c>error</c> event is the platform's problem, and anything unreadable ends it as out of reach.</summary>
    private object? Item(SseItem<string> item)
    {
        JsonElement wire;
        try
        {
            wire = JsonDocument.Parse(item.Data).RootElement.Clone();
        }
        catch (JsonException e)
        {
            throw new OperationFailedException(LeveeClient.Unreachable($"{_descriptor.Name}'s stream sent what isn't JSON: {e.Message}"));
        }
        if (item.EventType == "error")
        {
            ProblemView? problem;
            try
            {
                problem = wire.Deserialize<ProblemView>(LeveeJson.Answers);
            }
            catch (JsonException)
            {
                problem = null;
            }
            // The stream's status was sent as it opened; the problem names its own.
            throw new OperationFailedException(problem is null
                ? LeveeClient.Unreachable($"{_descriptor.Name}'s stream ended with an error that isn't a problem.")
                : ContractWire.ReadProblem(problem, problem.Status, null, LeveeClient.Unreachable));
        }
        var read = ContractWire.ReadResult(_descriptor, wire, LeveeClient.Unreachable);
        return read.IsSuccess ? read.Value : throw new OperationFailedException(read.Error);
    }
}

/// <summary>What a resumed stream reads, in order (<see cref="LeveeClient.ResumeAsync{TItem}"/>).</summary>
public readonly record struct ResumableEvent<TItem>
{
    internal ResumableEvent(ResumableEventKind kind, TItem item, string? position)
    {
        Kind = kind;
        Item = item;
        Position = position;
    }

    public ResumableEventKind Kind { get; }

    /// <summary>The item, for <see cref="ResumableEventKind.Item"/>.</summary>
    public TItem Item { get; }

    /// <summary>
    /// For <see cref="ResumableEventKind.Position"/>, what to resume from: opaque, bound to this caller, scope and input, and
    /// held for <c>LeveeOptions.SubscriptionResume</c>. Null where the platform could hand none, so what's held reads whole
    /// on the next open.
    /// </summary>
    public string? Position { get; }
}

public enum ResumableEventKind
{
    /// <summary>What follows is what is: discard what's held.</summary>
    Reset,

    /// <summary>What follows changed since the position resumed from.</summary>
    Resumed,

    Item,

    /// <summary>A position past every item read before it.</summary>
    Position,
}

/// <summary>
/// The page and element the calls in this async flow are sent from, set by a web for each request it serves (<c>Levee.Web</c>,
/// from its <c>HttpContext</c>), and sent with each call as one header, which the platform keeps on the operation's product
/// event (<see cref="ProductEvent.Ui"/>). Internal: no app sets it, and it's analytics alone, since the platform can't tell
/// what a client asserts from what's so.
/// </summary>
internal static class UiOrigin
{
    private static readonly AsyncLocal<string?> Current = new();

    /// <summary>The header the calls in this flow carry: null when none was set, or what was set wasn't well-formed.</summary>
    public static string? Header => Current.Value;

    /// <summary>
    /// From here until it's disposed, every call in this async flow says it came from <paramref name="web"/> (its application
    /// name), <paramref name="route"/>'s page (its template, never its path) and the element htmx names (<c>HX-Trigger</c>,
    /// <c>HX-Trigger-Name</c>). Checked as the platform checks it: a route that isn't a template sets nothing, a trigger or a
    /// web that isn't a name is left out.
    /// </summary>
    public static IDisposable Use(string? web, string? route, string? triggerId, string? triggerName)
    {
        var before = Current.Value;
        Current.Value = UiFacts.Of(route, triggerId, triggerName, web) is { } ui ? UiFacts.Write(ui) : null;
        return new Restore(before);
    }

    public static void Stamp(HttpRequestMessage request, string? header)
    {
        if (header is not null)
        {
            request.Headers.TryAddWithoutValidation(UiFacts.Header, header);
        }
    }

    private sealed class Restore(string? before) : IDisposable
    {
        public void Dispose() => Current.Value = before;
    }
}

/// <summary>
/// The key a web's form posted, set by <c>Levee.Web</c> for the post it answers, so a form sent again after its answer was
/// lost repeats its writes' keys with no app code. The platform holds a claim per caller, operation and key, so each
/// operation's first send takes the key itself and its next ones the key numbered (<c>key/2</c>), in the order the post
/// calls <c>SendAsync</c>, which takes it before its first await: the same order again when the post runs again, for sends
/// awaited in turn or started together over a list (<c>Task.WhenAll</c>). A send as no one takes none, so it numbers nothing. A key posted that isn't one is taken as it is, and refused, rather than written under a fresh one.
/// </summary>
internal static class FormKey
{
    private static readonly AsyncLocal<Posted?> Current = new();

    /// <summary>Until it's disposed, the writes this async flow sends go under <paramref name="key"/>, numbered past each operation's first.</summary>
    public static IDisposable Use(string key)
    {
        var before = Current.Value;
        Current.Value = new Posted(key);
        return new Restore(before);
    }

    /// <summary>Whether a client sends <paramref name="key"/> as it was posted: what a form keeps and the client takes.</summary>
    public static bool IsKey(string key) => key.Length is > 0 and <= 255 && key.All(c => c is > ' ' and <= '~');

    public static string? Take(string operation)
    {
        if (Current.Value is not { } posted)
        {
            return null;
        }
        var sent = posted.Sends.AddOrUpdate(operation, 1, (_, n) => n + 1);
        return sent == 1 || !IsKey(posted.Key) ? posted.Key : $"{posted.Key}/{sent}";
    }

    private sealed record Posted(string Key)
    {
        // A flow's forks (a Task.WhenAll) share it, so counting is atomic; forks of one operation number in the order they send.
        public System.Collections.Concurrent.ConcurrentDictionary<string, int> Sends { get; } = new(StringComparer.Ordinal);
    }

    private sealed class Restore(Posted? before) : IDisposable
    {
        public void Dispose() => Current.Value = before;
    }
}

/// <summary>
/// Whether the calls in this async flow are sent as no one: a web's visitor who didn't sign in (Levee.Web, from its
/// <c>HttpContext</c>), asked as each call is sent, as the web's handler forwarding credentials asks. The platform holds a key
/// only for a caller who signs in, since every anonymous caller is one subject, so such a write carries none and is sent once.
/// </summary>
internal static class SentAsNoOne
{
    // A holder, ended with its request, rather than the question itself: a task the request started captured this AsyncLocal's
    // value, and once the request ends its forwarding handler finds no HttpContext and sends it as no one (IHttpContextAccessor's pattern).
    private static readonly AsyncLocal<Holder?> Current = new();

    public static bool Now => Current.Value is { } holder && (holder.NoOne is not { } noOne || noOne());

    public static IDisposable Use(Func<bool> noOne)
    {
        var before = Current.Value;
        var holder = new Holder { NoOne = noOne };
        Current.Value = holder;
        return new Restore(holder, before);
    }

    private sealed class Holder
    {
        public Func<bool>? NoOne { get; set; }
    }

    private sealed class Restore(Holder holder, Holder? before) : IDisposable
    {
        public void Dispose()
        {
            holder.NoOne = null;
            Current.Value = before;
        }
    }
}

public static class LeveeClientServiceCollectionExtensions
{
    /// <summary>
    /// A <see cref="LeveeClient"/> for the platform whose contract is <paramref name="catalog"/> (a Contracts project's
    /// <c>LeveeCatalog.Catalog</c>; a web's <c>LeveeWebCatalog.Catalog</c>), through <c>IHttpClientFactory</c>: set its base
    /// address in <paramref name="configure"/>, and add the app's authentication to what this returns, as a handler.
    /// </summary>
    public static IHttpClientBuilder AddLeveeClient(this IServiceCollection services, OperationCatalog catalog, Action<HttpClient> configure,
        Action<LeveeClientOptions>? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(catalog);
        var configured = new LeveeClientOptions();
        options?.Invoke(configured);
        return services.AddHttpClient(nameof(LeveeClient), configure).AddTypedClient(http => new LeveeClient(http, catalog, configured));
    }
}
