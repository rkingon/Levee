using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Levee.Http;

namespace Levee.IntegrationTests;

/// <summary>A vendor that holds its letters to no key: each one it's sent is a letter posted. Its letters are read back by the id they were sent under.</summary>
[Provider("post")]
internal sealed class PostApi(ProviderClient<PostApi> post)
{
    /// <param name="hold">A gate of <see cref="PostHandler"/>'s that holds the attempt before it's handed over, or null.</param>
    [ProviderAction("letters.send", Acts.Once)]
    public Task<Result<PostLetter>> SendAsync(string to, string sendId, string? hold, CancellationToken ct) =>
        post.SendAsync<PostLetter>((hold is null ? ProviderRequest.Post("letters", new PostLetterRequest(to))
            : ProviderRequest.Post("letters", new PostLetterRequest(to)).WithHeader(PostHandler.Hold, hold)).WithIdempotencyKey(sendId), c => FindAsync(sendId, c), ct);

    /// <summary>The letter posted through the vendor's SDK, which maps what stops its request to an exception of its own, and read back through it too.</summary>
    /// <param name="swallows">Whether the action's call makes a failure of its own of whatever the SDK throws.</param>
    [ProviderAction("letters.send_sdk", Acts.Once)]
    public Task<Result<PostLetter>> SendBySdkAsync(string to, string sendId, bool swallows, CancellationToken ct) =>
        post.SendAsync<PostLetter>(async t =>
        {
            try
            {
                return await new PostSdk(post.Transport()).PostAsync(to, t);
            }
            catch (PostSdkException) when (swallows)
            {
                return Error.Validation("probe.sdk_failed", "The SDK failed.");
            }
        }, sendId, c => FindBySdkAsync(sendId, c), ct);

    [ProviderAction("letters.find_sdk", Acts.Reads)]
    public Task<Result<Landing<PostLetter>>> FindBySdkAsync(string sendId, CancellationToken ct) =>
        post.SendAsync<Landing<PostLetter>>(async t => await new PostSdk(post.Transport()).FindAsync(sendId, t) is { } letter ? Landing.Of(letter) : Landing<PostLetter>.Absent, ct);

    [ProviderAction("letters.find", Acts.Reads)]
    public Task<Result<Landing<PostLetter>>> FindAsync(string sendId, CancellationToken ct) =>
        post.SendAsync<Landing<PostLetter>>(ProviderRequest.Get($"letters/{Uri.EscapeDataString(sendId)}"), reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Read<PostLetter>().Map(l => Landing.Of(l)),
            HttpStatusCode.NotFound => Landing<PostLetter>.Absent,
            HttpStatusCode.Accepted => Landing<PostLetter>.Unknown,
            _ => reply.Unexpected(),
        }, ct);

    /// <summary>Authenticated by the app's exchange, and made a 401 of by a handler of the app's after the wire answered.</summary>
    [ProviderAction("letters.send_exchanged", Acts.Once)]
    public Task<Result<PostLetter>> SendExchangedAsync(string to, string sendId, CancellationToken ct) =>
        post.SendAsync(ProviderRequest.Post("letters", new PostLetterRequest(to)).WithHeader(PostHandler.Rewrite, "401")
            .WithCredential((refused, _) => Task.FromResult(Result<ProviderCredential>.Success(ProviderCredential.Bearer("conn-post", refused is null ? "stale" : "fresh"))))
            .WithIdempotencyKey(sendId), reply => reply.Status switch
            {
                HttpStatusCode.OK => reply.Read<PostLetter>(),
                HttpStatusCode.Unauthorized => reply.CredentialRefused(),
                _ => reply.Unexpected(),
            }, c => FindAsync(sendId, c), ct);

    /// <summary>A ping, which answers nothing: its read says it landed or not, with nothing to replay.</summary>
    [ProviderAction("pings.send", Acts.Once)]
    public Task<Result<Unit>> PingAsync(string sendId, CancellationToken ct) =>
        post.SendAsync<Unit>(ProviderRequest.Post("pings").WithIdempotencyKey(sendId), c => PingedAsync(sendId, c), ct);

    /// <summary>A ping whose 2xx says in its body that it failed, as its own read finds.</summary>
    [ProviderAction("pings.send_failing", Acts.Once)]
    public Task<Result<Unit>> PingFailingAsync(string sendId, CancellationToken ct) =>
        post.SendAsync<Unit>(ProviderRequest.Post("pings", new PostLetterRequest("ada")).WithIdempotencyKey(sendId), _ => Error.Validation("probe.refused", "It failed."),
            c => PingedAsync(sendId, c), ct);

    /// <param name="edit">What <see cref="PostHandler"/> makes of its request before it leaves.</param>
    [ProviderAction("pings.send_edited", Acts.Once)]
    public Task<Result<Unit>> PingEditedAsync(string sendId, string edit, CancellationToken ct) =>
        post.SendAsync<Unit>(ProviderRequest.Post("pings", new PostLetterRequest("ada")).WithHeader(PostHandler.Edit, edit).WithIdempotencyKey(sendId), c => PingedAsync(sendId, c), ct);

    /// <param name="reached">The SDK's request is left on its way once this ends, its call returning then; null waits for its answer.</param>
    [ProviderAction("pings.send_sdk_early", Acts.Once)]
    public Task<Result<Unit>> PingEarlyAsync(string sendId, Task? reached, CancellationToken ct) =>
        post.SendAsync<Unit>(async t =>
        {
            var sent = new PostSdk(post.Transport()).PostAsync("ada", t);
            _ = sent.ContinueWith(s => s.Exception, TaskScheduler.Default);
            await (reached ?? sent);
            return Unit.Value;
        }, sendId, c => PingedAsync(sendId, c), ct);

    [ProviderAction("pings.find", Acts.Reads)]
    public Task<Result<Landing<Unit>>> PingedAsync(string sendId, CancellationToken ct) =>
        post.SendAsync<Landing<Unit>>(ProviderRequest.Get($"pings/{Uri.EscapeDataString(sendId)}"), reply => reply.Status switch
        {
            HttpStatusCode.OK => Landing.Of(Unit.Value),
            HttpStatusCode.NotFound => Landing<Unit>.Absent,
            _ => Landing<Unit>.Unknown,
        }, ct);
}

/// <summary>The post's SDK over an <see cref="HttpClient"/> it's handed: every failure of its transport is an exception of its own.</summary>
internal sealed class PostSdk(HttpClient http)
{
    public async Task<PostLetter> PostAsync(string to, CancellationToken ct) => (await SendAsync(new(HttpMethod.Post, "https://post.test/letters")
    {
        Content = new StringContent($$"""{"to":"{{to}}"}""", Encoding.UTF8, "application/json"),
    }, ct))!;

    public Task<PostLetter?> FindAsync(string id, CancellationToken ct) => SendAsync(new(HttpMethod.Get, $"https://post.test/letters/{id}"), ct);

    private async Task<PostLetter?> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            using var answer = await http.SendAsync(request, ct);
            return answer.StatusCode == HttpStatusCode.NotFound ? null
                : new(System.Text.Json.JsonDocument.Parse(await answer.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("id").GetString()!);
        }
        catch (Exception e)
        {
            throw new PostSdkException(e);
        }
    }
}

internal sealed class PostSdkException(Exception inner) : Exception("The post's SDK failed.", inner);

internal sealed record PostLetterRequest(string To);

internal sealed record PostLetter(string Id);

/// <summary>A handler of the app's: holds an attempt that names a gate until it opens, then sends it on as if it had no timeout; makes a 401 of a 2xx that asks to be.</summary>
internal sealed class PostHandler : DelegatingHandler
{
    public const string Hold = "X-Test-Hold";

    public const string Rewrite = "X-Test-Rewrite";

    public const string Edit = "X-Test-Edit";

    public static readonly ConcurrentDictionary<string, TaskCompletionSource> Gates = new();

    public static readonly ConcurrentDictionary<string, TaskCompletionSource> Arrived = new();

    public static TaskCompletionSource Gate(string name) => Gates.GetOrAdd(name, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));

    public static TaskCompletionSource Reached(string name) => Arrived.GetOrAdd(name, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Headers.TryGetValues(Hold, out var held))
        {
            var name = held.Single();
            Reached(name).TrySetResult();
            await Gate(name).Task;
            return await base.SendAsync(request, CancellationToken.None);
        }
        if (request.Headers.TryGetValues(Edit, out var edits))
        {
            switch (edits.Single())
            {
                case "expect":
                    request.Headers.ExpectContinue = true;
                    break;
                case "bodiless":
                    request.Content = null;
                    break;
            }
        }
        var response = await base.SendAsync(request, cancellationToken);
        if (request.Headers.Contains(Rewrite) && response.IsSuccessStatusCode)
        {
            response.Dispose();
            return new HttpResponseMessage(HttpStatusCode.Unauthorized) { RequestMessage = request };
        }
        return response;
    }
}

/// <summary>The post's wire, faked: each POST answered in turn, each GET by what <see cref="Reads"/> finds at its path.</summary>
internal sealed class PostWire : HttpMessageHandler
{
    private readonly ConcurrentQueue<Func<CancellationToken, Task<HttpResponseMessage>>> _posts = new();

    public ConcurrentQueue<(string Method, string Path, string? WebhookId)> Sent { get; } = new();

    public Func<string, HttpStatusCode> Reads { get; set; } = _ => HttpStatusCode.NotFound;

    public int Posts => Sent.Count(s => s.Method == "POST");

    public static HttpResponseMessage Letter(string id) => new(HttpStatusCode.OK)
    {
        Content = new StringContent($$"""{"id":"{{id}}"}""", Encoding.UTF8, "application/json"),
    };

    public PostWire Answers(string id) => Then(_ => Task.FromResult(Letter(id)));

    public PostWire Then(Func<CancellationToken, Task<HttpResponseMessage>> answer)
    {
        _posts.Enqueue(answer);
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        Sent.Enqueue((request.Method.Method, path, request.Headers.TryGetValues("webhook-id", out var ids) ? ids.Single() : null));
        if (request.Method == HttpMethod.Get)
        {
            var status = Reads(path);
            return Task.FromResult(status == HttpStatusCode.OK && path.StartsWith("/letters/", StringComparison.Ordinal) ? Letter($"letter-of-{path[9..]}") : new HttpResponseMessage(status));
        }
        return _posts.TryDequeue(out var answer) ? answer(cancellationToken) : throw new InvalidOperationException("No answer.");
    }
}

[Operation("probe.post_letter", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record PostLetterOnce(string Tenant, string To, string SendId, string? Hold = null) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.post_letter_sdk", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record PostLetterBySdk(string Tenant, string SendId, bool Swallows = false) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Posts the letter, writes a note, then refuses: the note goes, the marker stays.</summary>
[Operation("probe.post_letter_then_refuse", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent, Errors = ["probe.refused"])]
public sealed record PostLetterThenRefuse(string Tenant, string SendId, Guid Note) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.post_letter_exchanged", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record PostLetterExchanged(string Tenant, string SendId) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.post_ping", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record PostPing(string Tenant, string SendId, bool Failing = false, string? Edit = null) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.post_letter_across", "system", Platform = true, Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record PostLetterAcross(string SendId) : IOperation<string>;

/// <summary>An effect outside Levee.Http, done once under its key: how it acts and how its read answers, by <paramref name="Act"/> and <paramref name="Read"/>.</summary>
[Operation("probe.remind_once", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record RemindOnce(string Tenant, string Key, RemindAct Act, RemindRead Read) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public enum RemindAct
{
    Acts,
    Fails,
}

public enum RemindRead
{
    None,
    Absent,
    Unknown,
    Landed,
    SendsAgain,
    PostsALetter,
}

[Operation("probe.pending_effects", "system", Platform = true)]
public sealed record ListPendingEffects : IOperation<IReadOnlyList<PendingView>>;

public sealed record PendingView(Guid Marker, string? Scope, string Effect, string Key);

[Operation("probe.settle_effect", "system", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record SettleEffect(Guid Marker, bool Landed) : IOperation<bool>;

/// <summary>The platform's read, settling: refused, as a settlement is a write the audit records.</summary>
[Operation("probe.settle_effect_reading", "system", Platform = true)]
public sealed record SettleEffectReading(Guid Marker) : IOperation<bool>;

/// <summary>The platform's operation declaring only a vendor's effect, settling: refused, writable as it is, since it declares no write.</summary>
[Operation("probe.settle_effect_outside", "system", Platform = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record SettleEffectOutside(Guid Marker) : IOperation<bool>;

/// <summary>An External operation in the marker's own scope, settling: refused, as it's the platform's operator's.</summary>
[Operation("probe.settle_effect_as_tenant", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record SettleEffectAsTenant(string Tenant, Guid Marker) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>What each reminder's act did, by its key.</summary>
internal static class Reminders
{
    public static readonly ConcurrentDictionary<string, int> Acted = new();
}

internal sealed class PostLetterOnceHandler(PostApi post) : IOperationHandler<PostLetterOnce, string>
{
    public async Task<Result<string>> HandleAsync(PostLetterOnce operation, OperationContext context, CancellationToken ct) =>
        (await post.SendAsync(operation.To, operation.SendId, operation.Hold, ct)).Map(l => l.Id);
}

internal sealed class PostLetterBySdkHandler(PostApi post) : IOperationHandler<PostLetterBySdk, string>
{
    public async Task<Result<string>> HandleAsync(PostLetterBySdk operation, OperationContext context, CancellationToken ct) =>
        (await post.SendBySdkAsync("ada", operation.SendId, operation.Swallows, ct)).Map(l => l.Id);
}

internal sealed class PostLetterThenRefuseHandler(PostApi post, Sample.Application.INotes notes) : IOperationHandler<PostLetterThenRefuse, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PostLetterThenRefuse operation, OperationContext context, CancellationToken ct)
    {
        var sent = await post.SendAsync("ada", operation.SendId, null, ct);
        notes.Add(Sample.Domain.Note.Create(operation.Note, operation.Tenant, Sample.Domain.NoteText.From(sent.IsSuccess ? "posted" : "unposted").Value, context.Now));
        return Error.Validation("probe.refused", "No.");
    }
}

internal sealed class PostLetterExchangedHandler(PostApi post) : IOperationHandler<PostLetterExchanged, string>
{
    public async Task<Result<string>> HandleAsync(PostLetterExchanged operation, OperationContext context, CancellationToken ct) =>
        (await post.SendExchangedAsync("ada", operation.SendId, ct)).Map(l => l.Id);
}

internal sealed class PostPingHandler(PostApi post) : IOperationHandler<PostPing, Unit>
{
    public Task<Result<Unit>> HandleAsync(PostPing operation, OperationContext context, CancellationToken ct) =>
        operation.Edit is "early" or "waits" ? post.PingEarlyAsync(operation.SendId, operation.Edit == "early" ? PostHandler.Reached(operation.SendId).Task : null, ct)
        : operation.Edit is { } edit ? post.PingEditedAsync(operation.SendId, edit, ct)
        : operation.Failing ? post.PingFailingAsync(operation.SendId, ct) : post.PingAsync(operation.SendId, ct);
}

internal sealed class PostLetterAcrossHandler(PostApi post) : IOperationHandler<PostLetterAcross, string>
{
    public async Task<Result<string>> HandleAsync(PostLetterAcross operation, OperationContext context, CancellationToken ct) =>
        (await post.SendAsync("ops", operation.SendId, null, ct)).Map(l => l.Id);
}

internal sealed class RemindOnceHandler(IExternalEffects effects, PostApi post) : IOperationHandler<RemindOnce, Unit>
{
    public Task<Result<Unit>> HandleAsync(RemindOnce operation, OperationContext context, CancellationToken ct) =>
        effects.OnceAsync("probe.remind", operation.Key, _ =>
        {
            Reminders.Acted.AddOrUpdate(operation.Key, 1, (_, n) => n + 1);
            return Task.FromResult<Result<Unit>>(operation.Act == RemindAct.Fails ? Error.Unavailable(LeveeErrors.StoreUnavailable, "The mail server didn't answer.") : Unit.Value);
        }, operation.Read switch
        {
            RemindRead.None => null,
            RemindRead.Absent => _ => Task.FromResult<Result<Landing<Unit>>>(Landing<Unit>.Absent),
            RemindRead.Unknown => _ => Task.FromResult<Result<Landing<Unit>>>(Landing<Unit>.Unknown),
            RemindRead.Landed => _ => Task.FromResult<Result<Landing<Unit>>>(Landing.Of(Unit.Value)),
            // A read that does something itself: refused, whatever it does.
            RemindRead.SendsAgain => async c => (await effects.OnceAsync("probe.remind.nested", operation.Key, _ => Task.FromResult<Result<Unit>>(Unit.Value), null, c))
                .Map(_ => Landing<Unit>.Absent),
            RemindRead.PostsALetter => async c => (await post.SendAsync("ada", operation.Key, null, c)).Map(_ => Landing<Unit>.Absent),
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        }, ct);
}

internal sealed class ListPendingEffectsHandler(IExternalEffects effects) : IOperationHandler<ListPendingEffects, IReadOnlyList<PendingView>>
{
    public async Task<Result<IReadOnlyList<PendingView>>> HandleAsync(ListPendingEffects operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<PendingView>>.Success([.. (await effects.PendingAsync(ct)).Select(p => new PendingView(p.Marker, p.Scope, p.Effect, p.Key))]);
}

internal sealed class SettleEffectHandler(IExternalEffects effects) : IOperationHandler<SettleEffect, bool>
{
    public async Task<Result<bool>> HandleAsync(SettleEffect operation, OperationContext context, CancellationToken ct) =>
        await effects.SettleAsync(operation.Marker, operation.Landed, ct);
}

internal sealed class SettleEffectReadingHandler(IExternalEffects effects) : IOperationHandler<SettleEffectReading, bool>
{
    public async Task<Result<bool>> HandleAsync(SettleEffectReading operation, OperationContext context, CancellationToken ct) =>
        await effects.SettleAsync(operation.Marker, true, ct);
}

internal sealed class SettleEffectOutsideHandler(IExternalEffects effects) : IOperationHandler<SettleEffectOutside, bool>
{
    public async Task<Result<bool>> HandleAsync(SettleEffectOutside operation, OperationContext context, CancellationToken ct) =>
        await effects.SettleAsync(operation.Marker, true, ct);
}

internal sealed class SettleEffectAsTenantHandler(IExternalEffects effects) : IOperationHandler<SettleEffectAsTenant, bool>
{
    public async Task<Result<bool>> HandleAsync(SettleEffectAsTenant operation, OperationContext context, CancellationToken ct) =>
        await effects.SettleAsync(operation.Marker, true, ct);
}
