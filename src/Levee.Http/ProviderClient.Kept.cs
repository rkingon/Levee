using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Levee.Http;

/// <summary>What a kept action needs beside its client: where its answers are kept, their tokens, and the fills under way.</summary>
internal sealed record KeptServices(IKeptStore? Store, IKeptTokens? Tokens, KeptFills Fills);

/// <summary>
/// One call of a kept action through its keeping read: what its read decided, and its lookup, as the send's steps fill them
/// in. Off where nothing is looked up or kept (outside an operation's handler, a once marker's landed read, a polled consent).
/// </summary>
internal abstract class KeptCall
{
    public bool Off { get; set; }

    /// <summary>The sealed credential the operation loaded, whose row's still being it lets an answer be kept.</summary>
    public ISealed? Loaded { get; set; }

    /// <summary>The account it's kept under, named as it was handed, before a connection's own client's token stands in for its credential.</summary>
    public KeptAccount? Account { get; set; }

    /// <summary>The body as written once, for the key and every attempt.</summary>
    public ProviderBody? Written { get; set; }

    public KeptLookup? Lookup { get; set; }

    /// <summary>The fill this call leads, or its Fresh's own.</summary>
    public KeptFill? Fill { get; set; }

    /// <summary>How long the last read said its answer is kept; null for none.</summary>
    public TimeSpan? Time { get; protected set; }

    /// <summary>What the last read answered, as the provider's wire writes it.</summary>
    public abstract System.Text.Json.Nodes.JsonNode? Value(JsonSerializerOptions wire);
}

internal sealed class KeptCall<T>(Func<ProviderReply, Kept<T>> read) : KeptCall
{
    private T? _value;

    public Result<T> Read(ProviderReply reply)
    {
        var kept = read(reply);
        (Time, _value) = kept.Result.IsSuccess ? (kept.Time, kept.Result.Value) : (null, default);
        return kept.Result;
    }

    public override System.Text.Json.Nodes.JsonNode? Value(JsonSerializerOptions wire) => JsonSerializer.SerializeToNode(_value, wire);
}

public sealed partial class ProviderClient<TClient>
{
    // A kept action sent where nothing is kept is logged once per action, not per send.
    private static readonly ConcurrentDictionary<string, bool> LoggedLive = new(StringComparer.Ordinal);

    // A Fresh's new tokens, for later lookups of the same unit, whose own snapshot doesn't see them committed beside it.
    // Used only while the unit still reads the tokens the Fresh replaced: a forget since, its own or one it sees committed, wins.
    private static readonly ConditionalWeakTable<OperationContext, ConcurrentDictionary<string, (KeptTokens Seen, KeptTokens Fresh)>> Refreshed = [];

    /// <summary>
    /// Sends <paramref name="request"/> as the kept action it's called from (<see cref="ProviderActionAttribute.Keeps"/>), and has
    /// <paramref name="read"/> read whatever answer Levee doesn't answer itself, keeping what it keeps
    /// (<see cref="ProviderReply.KeepFor{T}(T, TimeSpan)"/>): asked again within that time, by any caller its key holds, the
    /// action sends nothing and is answered what was kept. The read is static: what it keeps is every later call's.
    /// </summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The action is the compiler's to fill (CallerMemberName) and refused written by hand (LEVEE023), so no call binds to it.")]
    public Task<Result<TResponse>> SendAsync<TResponse>(ProviderRequest request, Func<ProviderReply, Kept<TResponse>> read, CancellationToken ct,
        [CallerMemberName] string action = "")
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(read);
        var declared = Unprobed(ProviderActions<TClient>.Find(action));
        if (declared.Kept is null)
        {
            throw new InvalidOperationException(KeptChecks.KeptKeepForUnkept.Format(_provider.Name, declared.Name));
        }
        // A static lambda's delegate is the compiler's stateless singleton; a static method's has none.
        if (read.Target is { } target && !(target.GetType() is { Name: "<>c" } singleton && singleton.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)))
        {
            throw new InvalidOperationException(KeptChecks.KeptReadCaptures.Format(_provider.Name, declared.Name, target.GetType().Name));
        }
        var kept = new KeptCall<TResponse>(read);
        return SendAsync(request.Keeping(kept), declared, kept.Read, ct);
    }

    /// <summary>
    /// Forgets every answer kept under <paramref name="credential"/>'s row (every slot on it), for this operation's scope and
    /// holder; a platform operation's forget reaches the answers shared across scopes too. Committed with the operation's write.
    /// </summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "Told apart by their parameters' types: a credential, none, or an action's request.")]
    public Task<Result<Unit>> ForgetAsync(ProviderCredential credential, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(credential);
        return ForgetRowAsync(credential, ct);
    }

    /// <summary>
    /// Forgets every answer kept under the provider's own credential, for this operation's scope and holder; a platform
    /// operation's forget reaches the answers shared across scopes too. Committed with the operation's write.
    /// </summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "Told apart by their parameters' types: a credential, none, or an action's request.")]
    public Task<Result<Unit>> ForgetAsync(CancellationToken ct) => ForgetRowAsync(null, ct);

    /// <summary>
    /// Forgets the answer kept for <paramref name="request"/>, as the kept action whose method is <paramref name="action"/>
    /// (<c>nameof(YourAction)</c>) would send it (erasure, an answer found wrong); one shared across scopes only from a platform
    /// operation. Committed with the operation's write.
    /// </summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "Told apart by their parameters' types: a credential, none, or an action's request.")]
    public async Task<Result<Unit>> ForgetAsync(string action, ProviderRequest request, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentNullException.ThrowIfNull(request);
        var declared = ProviderActions<TClient>.Find(action);
        if (declared.Kept is not { } kept)
        {
            throw new InvalidOperationException(KeptChecks.KeptKeepForUnkept.Format(_provider.Name, declared.Name));
        }
        var (context, tokens) = Forgetting("one of its requests");
        var account = KeptAccountOf(request, declared, forget: true);
        if (kept.AcrossScopes && !context.Scope.Platform)
        {
            throw new InvalidOperationException(KeptChecks.ForgetUnreached.Format(context.Descriptor.Name, _provider.Name, $"{declared.Name}'s request",
                "forget it from a platform operation, or forget your scope's answers by the credential's row (ForgetAsync(credential, ct))"));
        }
        var secret = await KeptSecretAsync(context, ct);
        if (!secret.IsSuccess)
        {
            return secret.Error;
        }
        var population = KeptKeys.Population(context.Scope, kept.AcrossScopes);
        await tokens.ForgetAsync(context, KeptKeys.Account(secret.Value, account, population),
            KeptKeys.Request(secret.Value, account, population, _provider.Name, declared.Name, request.Kept(request.Written(_provider.Wire))), ct);
        return Unit.Value;
    }

    private async Task<Result<Unit>> ForgetRowAsync(ProviderCredential? credential, CancellationToken ct)
    {
        var (context, tokens) = Forgetting(credential is null ? "its own credential" : credential.Connection);
        var request = credential is null ? ProviderRequest.Get(".") : ProviderRequest.Get(".").WithCredential(credential);
        var account = KeptAccountOf(request, null, forget: true);
        var secret = await KeptSecretAsync(context, ct);
        if (!secret.IsSuccess)
        {
            return secret.Error;
        }
        await tokens.ForgetAsync(context, KeptKeys.Account(secret.Value, account, KeptKeys.Population(context.Scope, acrossScopes: false)), null, ct);
        // Who shares an answer across scopes is reached by none of them alone: only a platform operation forgets it for all.
        if (context.Scope.Platform)
        {
            await tokens.ForgetAsync(context, KeptKeys.Account(secret.Value, account, KeptKeys.Population(context.Scope, acrossScopes: true)), null, ct);
        }
        return Unit.Value;
    }

    private (OperationContext Context, IKeptTokens Tokens) Forgetting(string what)
    {
        if (AmbientOperation.Current is not OperationContext context)
        {
            throw new InvalidOperationException(KeptChecks.ForgetFromRead.Format("A call outside any operation's handler", _provider.Name));
        }
        if (context.Scope.ReadOnly)
        {
            throw new InvalidOperationException(KeptChecks.ForgetFromRead.Format(context.Descriptor.Name, $"{_provider.Name} ({what})"));
        }
        var tokens = _kept?.Tokens ?? throw new InvalidOperationException(KeptChecks.KeptUnstored.Format(_provider.Name, "its forget", "no store of kept answers' tokens"));
        return (context, tokens);
    }

    private async Task<Result<byte[]>> KeptSecretAsync(OperationContext context, CancellationToken ct)
    {
        var keyring = _keyring ?? throw new InvalidOperationException(KeptChecks.KeptUnstored.Format(_provider.Name, "its kept answers", "no installation's secret to key them under"));
        var secret = await keyring.SecretAsync(context, ct);
        return secret.IsSuccess ? KeptKeys.Derived(secret.Value) : secret.Error;
    }

    /// <summary>
    /// The account <paramref name="request"/>'s credential names, without its secret: the provider's own, a credential sealed on a
    /// row, or a connection's own client; any other refused, since a kept answer stands for an account Levee can name. Where
    /// it's for a forget, the credential is held to the operation that loaded it, as a disconnect is, and never opened.
    /// </summary>
    private KeptAccount KeptAccountOf(ProviderRequest request, ProviderAction? action, bool forget)
    {
        var address = _address ?? throw new InvalidOperationException($"{_provider.Name}'s base address isn't set: set it where it's registered.");
        var name = action?.Name ?? "its kept answers";
        string? refused = request.Exchange is not null ? "a credential the app's exchange has"
            : request.Endpoint is not null ? "a tenant's endpoint"
            : request.Authenticating is { } byHand ? $"{byHand} set by WithHeader"
            : request.Credential switch
            {
                null => null,
                { Place: CredentialPlace.Grant } => "an OAuth grant",
                { Place: CredentialPlace.Signed } => "a signing key",
                { Source: null } text => $"{text.Connection}, a credential made from text",
                _ => null,
            };
        if (refused is not null)
        {
            throw new InvalidOperationException(KeptChecks.KeptUnkeyable.Format(_provider.Name, name, refused,
                "send it with a credential sealed on the connection's row (ProviderCredential.Header(<yourConnection>.<YourKey>, \"<Your-Key-Header>\", k => k.<YourSecret>)), "
                + "or the provider's own, configured where it's registered; or take Keeps = true off"));
        }
        if (request.Credential is not { Source: { } source } credential)
        {
            return KeptKeys.Own(_provider.Name, address);
        }
        if (forget)
        {
            HoldForgettable(source, credential);
        }
        return credential.Place == CredentialPlace.Client
            ? KeptKeys.Client(source, _connections ?? throw new InvalidOperationException(ProviderChecks.ConnectionClientUnregistered.Format(_provider.Name, name)), address)
            : KeptKeys.Sealed(source, credential, address);
    }

    /// <summary>A forget's credential: saved, from a row, and loaded by the operation that forgets, as a send's is.</summary>
    private void HoldForgettable(ISealed source, ProviderCredential credential)
    {
        if (source.Pending is not null)
        {
            throw new InvalidOperationException(SealedChecks.SealedSentBeforeSaved.Format(_provider.Name, "its forget", source.Credential.Name));
        }
        if (source.Slot is not { } slot)
        {
            throw new InvalidOperationException(SealedChecks.SealedSentFromNoRow.Format(_provider.Name, "its forget", source.Credential.Name));
        }
        if (AmbientOperation.Current is not OperationContext { Unit: { } unit } || !ReferenceEquals(source.LoadedBy, unit))
        {
            throw new InvalidOperationException(SealedChecks.SealedSentOutsideItsOperation.Format(_provider.Name, "its forget", credential.Connection));
        }
    }

    /// <summary>
    /// What a kept action's call is refused for before anything else (a request whose answer can't be kept by what it is), and
    /// where it's sent live instead: outside an operation's handler, a once marker's landed read, a polled consent.
    /// </summary>
    private void Admit(KeptCall kept, ProviderRequest request, ProviderAction action)
    {
        if (request.IsTaken)
        {
            throw new InvalidOperationException(KeptChecks.KeptByAnotherOverload.Format(_provider.Name, action.Name, "is made by its SDK, which reads its own answer",
                "an action of its own over HTTP, vendor.SendAsync(<yourRequest>, static reply => reply.Read<YourRecord>().KeepFor(<yourTime>), ct)"));
        }
        if (request.Content)
        {
            throw new InvalidOperationException(KeptChecks.KeptOpenBody.Format(_provider.Name, action.Name, "a document's content", "a part of a document (ProviderContent)"));
        }
        if (request.RecordType is { } body)
        {
            if (!LeveeJson.Closed(body, _provider.Wire))
            {
                throw new InvalidOperationException(KeptChecks.KeptOpenBody.Format(_provider.Name, action.Name, body.Name, "open (a member typed by an interface, a base or a converter's own)"));
            }
            if (LeveeJson.FindSecret(body, _provider.Wire) is { } secret)
            {
                throw new InvalidOperationException(KeptChecks.KeptSecretBody.Format(_provider.Name, action.Name, body.Name, secret));
            }
        }
        kept.Account = KeptAccountOf(request, action, forget: false);
        if (_kept?.Store is null || _kept.Tokens is null)
        {
            throw new InvalidOperationException(KeptChecks.KeptUnstored.Format(_provider.Name, action.Name, "no store of kept answers"));
        }
        if (_protection is null)
        {
            throw new InvalidOperationException(KeptChecks.KeptUnstored.Format(_provider.Name, action.Name, "no key ring to seal them"));
        }
        var live = AmbientOperation.Current is not OperationContext ? "outside an operation's handler (a long step, an access policy, an admission)"
            : Reconciling.Active ? null
            : PolledConsent.Current is not null ? null
            : "";
        if (live is not { Length: 0 })
        {
            kept.Off = true;
            if (live is not null && LoggedLive.TryAdd($"{_provider.Name}/{action.Name}", true))
            {
                LogSentLive(_log, _provider.Name, action.Name, live);
            }
        }
    }

    /// <summary>
    /// A kept action's lookup, once every hold of its send has run and its credential is judged, before any token is had or
    /// anything recorded or sent: what's kept, or what the fill this call waits on handed it; null to send, the lookup and the
    /// fill this call leads left for the send to keep its answer under.
    /// </summary>
    private async Task<Result<TResponse>?> KeptAsync<TResponse>(ProviderRequest request, ProviderAction action, ProviderCredential? opened, CancellationToken ct)
    {
        if (request.KeptCall is not KeptCall<TResponse> { Off: false } kept || AmbientOperation.Current is not OperationContext context)
        {
            return null;
        }
        // The send's own preparation, whole: what it would refuse, a hit refuses too.
        kept.Written = request.Written(_provider.Wire);
        var address = _address!;
        _ = (opened is null ? request : request.Had(opened)).Snapshot(address, _provider.Wire, action, _provider.Name, action.Billed ? Guid.Empty : null, null, kept.Written);
        HoldSendable(action, context);
        var secret = await KeptSecretAsync(context, ct);
        if (!secret.IsSuccess)
        {
            LogKeptUnread(_log, _provider.Name, action.Name, secret.Error.Code);
            kept.Off = true;
            return null;
        }
        var account = kept.Account!;
        var population = KeptKeys.Population(context.Scope, action.Kept!.AcrossScopes);
        var accountKey = KeptKeys.Account(secret.Value, account, population);
        var requestKey = KeptKeys.Request(secret.Value, account, population, _provider.Name, action.Name, request.Kept(kept.Written));
        var read = await _kept!.Tokens!.ReadAsync(context, accountKey, requestKey, kept.Loaded, ct);
        if (!read.IsSuccess)
        {
            LogKeptUnread(_log, _provider.Name, action.Name, read.Error.Code);
            kept.Off = true;
            return null;
        }
        if (!read.Value.Current)
        {
            // Its credential is older than the row's: what's kept under the row's tokens may be its replacement's answer.
            kept.Off = true;
            return null;
        }
        var tokens = Refreshed.TryGetValue(context, out var refreshed) && refreshed.TryGetValue(Convert.ToHexString(requestKey), out var fresh)
            && (fresh.Seen.Account, fresh.Seen.Request) == (read.Value.Account, read.Value.Request)
                ? fresh.Fresh
                : read.Value;
        string source;
        try
        {
            source = _dev is { } dev ? await dev.SourceAsync(_provider, ct) : "vendor";
        }
        // A stand-in's generation unread: what's kept can't be told from what a reset left behind, so it's asked afresh.
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogKeptUnread(_log, _provider.Name, action.Name, $"standins.{e.GetType().Name}");
            kept.Off = true;
            return null;
        }
        var key = KeptKeys.Key(secret.Value, requestKey, KeptRecords.Of(typeof(TResponse), _provider.Wire), action.Kept, action.Billed, source, tokens);
        kept.Lookup = new KeptLookup(key, accountKey, requestKey, tokens, read.Value, secret.Value, source);
        if (request.IsFresh)
        {
            kept.Fill = _kept.Fills.Fence(key);
            return null;
        }
        while (true)
        {
            var joined = _kept.Fills.Join(key);
            if (joined is { Leads: false } waiting)
            {
                if (await waiting.Fill.WaitAsync(ct) is { } handed && Answered<TResponse>(handed, key, action, context) is { } waited)
                {
                    return waited;
                }
                continue;
            }
            kept.Fill = joined?.Fill;
            if (await _kept.Store!.GetAsync(key, ct) is { } hit && Answered<TResponse>(hit, key, action, context) is { } answered)
            {
                kept.Fill?.Hand(hit);
                return answered;
            }
            return null;
        }
    }

    /// <summary>
    /// What's kept, as the call is answered: read by the provider's strict wire as the record its read answers, and the billed
    /// send that answered it told saved, under this call, and kept with any read this call fills. One that doesn't open or read
    /// is a miss, logged by its failure's type alone.
    /// </summary>
    private Result<TResponse>? Answered<TResponse>(string sealedAnswer, string key, ProviderAction action, OperationContext context)
    {
        byte[] value;
        SavedSend? saved;
        object? read;
        try
        {
            (value, saved) = KeptEntries.Open(_protection!, key, sealedAnswer);
            read = VendorRecords.Read(value, typeof(TResponse), _provider.Wire, out var refused);
            if (refused is not null)
            {
                throw new JsonException($"A kept answer isn't {typeof(TResponse).Name}.", refused);
            }
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or FormatException or JsonException or InvalidOperationException)
        {
            LogKeptUnreadable(_log, _provider.Name, action.Name, e.GetType().Name);
            return null;
        }
        if (saved is not null)
        {
            context.Billed(saved);
            if (_events is { } events)
            {
                events.Publish(ObservedFacts.Provider(_caller ?? AmbientOperation.Metered, new ProductEventProvider(saved.Provider, saved.Action, "saved") { SavedFrom = saved.Id.ToString() },
                    _time.GetUtcNow(), status: null, error: null, durationMs: null, System.Diagnostics.Activity.Current?.TraceId.ToHexString(), events.AppVersion));
            }
        }
        return Result<TResponse>.Success((TResponse)read!);
    }

    /// <summary>
    /// Keeps a call's answer, once its last send's read answered it: only what the vendor answered at the wire, read by its own
    /// status, under the lookup the call made, while its credential was still its row's; handed to the call's waiters first,
    /// whatever the store then does. A Fresh's replaces the request's token first, so every older fill is under the old one.
    /// </summary>
    private async Task KeepAsync<TResponse>(ProviderRequest request, ProviderAction action, ProviderCall call, Result<TResponse> result, Guid? sendId, CancellationToken ct)
    {
        if (request.KeptCall is not KeptCall<TResponse> { Off: false, Lookup: { } lookup, Time: { } time } kept || !result.IsSuccess
            || call.WireStatus is not { } wire || call.ReadStatus != wire || AmbientOperation.Current is not OperationContext context)
        {
            return;
        }
        var key = lookup.Key;
        try
        {
            if (request.IsFresh)
            {
                var refreshed = await _kept!.Tokens!.RefreshAsync(context, lookup.Account, lookup.Request, lookup.Tokens, ct);
                if (!refreshed.IsSuccess || refreshed.Value is not { } fresh)
                {
                    return;
                }
                var tokens = lookup.Tokens with { Request = fresh };
                Refreshed.GetOrCreateValue(context)[Convert.ToHexString(lookup.Request)] = (lookup.Read, tokens);
                key = KeptKeys.Key(lookup.Secret, lookup.Request, KeptRecords.Of(typeof(TResponse), _provider.Wire), action.Kept!, action.Billed, lookup.Source, tokens);
            }
            var sealedAnswer = KeptEntries.Seal(_protection!, key, kept.Value(_provider.Wire), sendId is { } id ? new SavedSend(id, _provider.Name, action.Name) : null);
            if (kept.Fill is { } fill && !request.IsFresh)
            {
                fill.Hand(sealedAnswer);
            }
            if (kept.Fill is { Fenced: true })
            {
                return;
            }
            await _kept!.Store!.SetAsync(key, sealedAnswer, time, CancellationToken.None);
        }
        catch (Exception e) when (e is not OutOfMemoryException && !(e is OperationCanceledException && ct.IsCancellationRequested))
        {
            LogKeepFailed(_log, _provider.Name, action.Name, e.GetType().Name);
        }
    }

    /// <summary>What a send refuses before it records anything, that needs no send to tell: run on a hit too.</summary>
    private void HoldSendable(ProviderAction action, OperationContext context)
    {
        HoldToOperation(action, context.Descriptor);
        if (!action.Billed)
        {
            return;
        }
        var billedFor = BilledFor.Of(context);
        if (billedFor is { Scope.Parent: not null })
        {
            throw new InvalidOperationException(ProviderChecks.BilledAtParentLevel.Format(_provider.Name, action.Name, billedFor.Operation));
        }
        if (context.Discarding)
        {
            throw new InvalidOperationException(ProviderChecks.SentFromDiscard.Format(_provider.Name, action.Name, "is billed", context.Descriptor.Name));
        }
        _ = Recorded(action, billedFor, Guid.Empty, null, null, null);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Provider} {Action} keeps its answer, and was sent {Where}, where nothing is kept: it's asked of the vendor every time")]
    private static partial void LogSentLive(ILogger logger, string provider, string action, string where);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Provider} {Action}'s kept answer couldn't be looked up ({Code}), so it was asked of the vendor and nothing is kept")]
    private static partial void LogKeptUnread(ILogger logger, string provider, string action, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Provider} {Action}'s kept answer didn't open or read ({Failure}), so it was asked of the vendor again")]
    private static partial void LogKeptUnreadable(ILogger logger, string provider, string action, string failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Provider} {Action}'s answer couldn't be kept ({Failure}); the call was answered")]
    private static partial void LogKeepFailed(ILogger logger, string provider, string action, string failure);
}
