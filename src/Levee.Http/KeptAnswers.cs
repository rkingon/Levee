using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.DataProtection;

namespace Levee.Http;

/// <summary>
/// The account a kept answer stands for, named without its secret: what goes in its key (<see cref="Identity"/>) and what a
/// forget of it names (<see cref="Row"/>: the physical row, every slot on it, or the provider's own credential).
/// </summary>
internal sealed record KeptAccount(IReadOnlyList<string> Identity, IReadOnlyList<string> Row);

/// <summary>A kept action's lookup in one call: the key its answer is kept under, and what made it, which a Fresh's key is made again from.</summary>
/// <param name="Read">The tokens as the operation's own transaction read them, which a Fresh's replacement is used in place of.</param>
internal sealed record KeptLookup(string Key, byte[] Account, byte[] Request, KeptTokens Tokens, KeptTokens Read, byte[] Secret, string Source);

/// <summary>
/// The keys a kept answer is kept and forgotten under: HMAC-SHA256 under the installation's secret, derived apart from a
/// vendor's idempotency keys, over fields each prefixed by its length, so no part's text runs into the next and nothing of
/// the scope, the account or the request is readable in the store or the token table.
/// </summary>
internal static class KeptKeys
{
    // Every key ever kept depends on these bytes: moved only with what a kept entry is.
    private static readonly byte[] Domain = "levee.kept-answer.1"u8.ToArray();

    private const string Format = "1";

    public static byte[] Derived(byte[] installation) => HMACSHA256.HashData(installation, Domain);

    public static byte[] Mac(byte[] secret, IEnumerable<string> fields)
    {
        using var message = new MemoryStream();
        Span<byte> length = stackalloc byte[4];
        foreach (var field in fields)
        {
            var bytes = Encoding.UTF8.GetBytes(field);
            BinaryPrimitives.WriteInt32BigEndian(length, bytes.Length);
            message.Write(length);
            message.Write(bytes);
        }
        return HMACSHA256.HashData(secret, message.ToArray());
    }

    /// <summary>Who shares an answer: the scope and its holder, or, kept across scopes, the holder alone, which always stays apart.</summary>
    public static IReadOnlyList<string> Population(WorkScope scope, bool acrossScopes)
    {
        var holder = scope switch
        {
            { Holder: { } held } => new[] { "holder", held },
            { EveryHolder: true } => ["every-holder", ""],
            _ => ["no-holder", ""],
        };
        if (acrossScopes)
        {
            return ["shared", .. holder];
        }
        var (kind, name) = scope switch
        {
            { Key: { } key } => ("scope", key),
            { Parent: { } parent } => ("parent", parent),
            { Unscoped: true } => ("unscoped", ""),
            _ => ("platform", ""),
        };
        return ["scoped", kind, name, .. holder];
    }

    /// <summary>What an account's token is kept under for one population.</summary>
    public static byte[] Account(byte[] secret, KeptAccount account, IReadOnlyList<string> population) =>
        Mac(secret, ["account", .. account.Row, .. population]);

    /// <summary>What a request's token is kept under: everything its answer depends on but the record it's read as.</summary>
    public static byte[] Request(byte[] secret, KeptAccount account, IReadOnlyList<string> population, string provider, string action, KeptRequest request) =>
        Mac(secret, ["request", .. population, .. account.Identity, provider, action, .. request.Fields]);

    public static string Key(byte[] secret, byte[] request, string record, KeptAction kept, bool billed, string source, KeptTokens tokens) =>
        "levee:kept:" + Convert.ToHexStringLower(Mac(secret, ["key", Format, Convert.ToHexString(request), record, kept.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
            billed ? "billed" : "unbilled", source, tokens.Account.ToString("N"), tokens.Request.ToString("N")]));

    /// <summary>A sealed credential's account: its row, its slot and what of it goes where, never what's in it.</summary>
    public static KeptAccount Sealed(ISealed source, ProviderCredential credential, Uri address)
    {
        var slot = source.Slot!;
        string[] row = ["row", slot.Database, slot.Schema, slot.Table, slot.Key.ToString("D")];
        return new([.. row, "column", slot.Column, "at", address.AbsoluteUri, "place", credential.Place.ToString(),
            .. credential.Selected.SelectMany(p => new[] { p.Name, p.Member, p.Prefix, p.Password ?? "" })], row);
    }

    /// <summary>A connection's own OAuth client's account: its row and slot, and what its registration reads of it.</summary>
    public static KeptAccount Client(ISealed source, ConnectionClients clients, Uri address)
    {
        var slot = source.Slot!;
        string[] row = ["row", slot.Database, slot.Schema, slot.Table, slot.Key.ToString("D")];
        return new([.. row, "column", slot.Column, "at", address.AbsoluteUri, "client", clients.Credential.FullName ?? clients.Credential.Name, clients.ClientId,
            clients.Secret, clients.TokenEndpoint.AbsoluteUri], row);
    }

    /// <summary>The provider's own credential's account: the provider, at its address.</summary>
    public static KeptAccount Own(string provider, Uri address) => new(["provider", provider, "at", address.AbsoluteUri], ["provider", provider]);
}

/// <summary>
/// A kept request's fields, as it's sent but for its credential: its method, its path as written (a credential in it
/// still its placeholder), its query's pairs and its headers' set by hand, each counted, and its body as written once.
/// </summary>
internal sealed record KeptRequest(IReadOnlyList<string> Fields);

/// <summary>
/// What a kept answer's record is, as the provider's wire reads it: its shape, never the build it's in, so a deploy that
/// leaves it alone keeps every answer, and one that changes it misses. Its member names as the wire writes them, whether
/// each is required or may be null, the constructor it's made by, each member's type as deep as it goes, an enum's values as
/// written, every converter by its type, and the derived types a polymorphic one declares. A converter's or a constructor's
/// changed code under the same names isn't: that's <see cref="ProviderActionAttribute.KeepsVersion"/>.
/// </summary>
internal static class KeptRecords
{
    private static readonly ConditionalWeakTable<JsonSerializerOptions, ConcurrentDictionary<Type, string>> Shapes = new();

    public static string Of(Type type, JsonSerializerOptions wire) =>
        Shapes.GetOrCreateValue(wire).GetOrAdd(type, t =>
        {
            var written = new StringBuilder();
            Write(t, wire, written, []);
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(written.ToString())));
        });

    private static void Write(Type type, JsonSerializerOptions wire, StringBuilder written, List<Type> seen)
    {
        var underlying = Nullable.GetUnderlyingType(type);
        if (underlying is not null)
        {
            written.Append("nullable(");
            Write(underlying, wire, written, seen);
            written.Append(')');
            return;
        }
        if (seen.IndexOf(type) is var at and >= 0)
        {
            written.Append("ref(").Append(at).Append(')');
            return;
        }
        seen.Add(type);
        var info = wire.GetTypeInfo(type);
        written.Append(info.Kind).Append('{');
        if (info.Converter.GetType() is var converter && converter.Assembly != typeof(JsonSerializer).Assembly)
        {
            written.Append("converter:").Append(converter.FullName).Append('@').Append(converter.Assembly.GetName().Name).Append(';');
        }
        if (type.IsEnum)
        {
            written.Append("enum:").Append(Enum.GetUnderlyingType(type).Name).Append(';');
            foreach (var value in Enum.GetValues(type))
            {
                written.Append(JsonSerializer.Serialize(value, type, wire)).Append('=')
                    .Append(((IFormattable)Convert.ChangeType(value, Enum.GetUnderlyingType(type), System.Globalization.CultureInfo.InvariantCulture)).ToString(null, System.Globalization.CultureInfo.InvariantCulture)).Append(';');
            }
        }
        switch (info.Kind)
        {
            case JsonTypeInfoKind.None:
                written.Append(type.FullName);
                break;
            case JsonTypeInfoKind.Enumerable:
                Write(info.ElementType!, wire, written, seen);
                break;
            case JsonTypeInfoKind.Dictionary:
                Write(info.KeyType!, wire, written, seen);
                written.Append("->");
                Write(info.ElementType!, wire, written, seen);
                break;
            case JsonTypeInfoKind.Object:
                if (info.PolymorphismOptions is { } polymorphic)
                {
                    written.Append("polymorphic:").Append(polymorphic.TypeDiscriminatorPropertyName).Append(';');
                    foreach (var derived in polymorphic.DerivedTypes)
                    {
                        written.Append(derived.TypeDiscriminator).Append(':');
                        Write(derived.DerivedType, wire, written, seen);
                        written.Append(';');
                    }
                }
                if (type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) is var constructors)
                {
                    foreach (var made in constructors.Where(c => c.IsPublic || c.IsDefined(typeof(JsonConstructorAttribute))).OrderBy(c => c.GetParameters().Length))
                    {
                        written.Append("ctor(").AppendJoin(',', made.GetParameters().Select(p => $"{p.Name}:{p.ParameterType.FullName}")).Append(");");
                    }
                }
                foreach (var member in info.Properties.OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    written.Append(member.Name).Append(member.IsRequired ? "!" : "").Append(member.IsGetNullable ? "?" : "").Append(member.IsSetNullable ? "?" : "")
                        .Append(member.Get is null ? "w" : "").Append(member.Set is null ? "r" : "").Append(':');
                    if (member.CustomConverter is { } custom)
                    {
                        written.Append("converter:").Append(custom.GetType().FullName).Append('@').Append(custom.GetType().Assembly.GetName().Name).Append(';');
                    }
                    Write(member.PropertyType, wire, written, seen);
                    written.Append(';');
                }
                break;
        }
        written.Append('}');
        seen.RemoveAt(seen.Count - 1);
    }
}

/// <summary>
/// What's kept under a kept answer's key: the record as the provider's wire writes it (or null), and the billed send that
/// answered, sealed by the app's key ring under the key itself, so an entry moved under another key doesn't open.
/// </summary>
internal static class KeptEntries
{
    private const string Purpose = "Levee.KeptAnswer.v1";

    public static string Seal(IDataProtectionProvider protection, string key, JsonNode? value, SavedSend? saved)
    {
        var entry = new JsonObject
        {
            ["value"] = value,
            ["saved"] = saved is null ? null : JsonSerializer.SerializeToNode(saved),
        };
        var plain = Encoding.UTF8.GetBytes(entry.ToJsonString());
        try
        {
            return Convert.ToBase64String(protection.CreateProtector(Purpose, key).Protect(plain));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>What <paramref name="kept"/> holds; thrown where it doesn't open or isn't an entry, which its caller answers as a miss.</summary>
    public static (byte[] Value, SavedSend? Saved) Open(IDataProtectionProvider protection, string key, string kept)
    {
        var plain = protection.CreateProtector(Purpose, key).Unprotect(Convert.FromBase64String(kept));
        try
        {
            var entry = JsonNode.Parse(plain)?.AsObject() ?? throw new JsonException("A kept entry is an object.");
            if (!entry.ContainsKey("value") || !entry.ContainsKey("saved"))
            {
                throw new JsonException("A kept entry holds its value and the send it saved.");
            }
            var value = Encoding.UTF8.GetBytes(entry["value"]?.ToJsonString() ?? "null");
            var saved = entry["saved"] is { } named ? named.Deserialize<SavedSend>() : null;
            return (value, saved);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }
}

/// <summary>
/// The kept answers being asked of a vendor in this process, by key, shared by every typed client of every provider: a miss
/// of one waits for it rather than sending again. Joined before the store is asked, so a miss that's slow to reach the store
/// still finds the send under way.
/// </summary>
internal sealed class KeptFills
{
    private readonly ConcurrentDictionary<string, KeptFill> _fills = new(StringComparer.Ordinal);

    /// <summary>How many callers wait on a fill now.</summary>
    public int Waiting => _fills.Values.Sum(f => f.Waiting);

    /// <summary>The fill this caller leads, or the one it waits on; null where it neither leads nor waits (a fill's own flow).</summary>
    public (KeptFill Fill, bool Leads)? Join(string key)
    {
        if (KeptFlow.Current is { Leads: true })
        {
            return null;
        }
        var fill = _fills.GetOrAdd(key, static (k, fills) => new KeptFill(k, fills), _fills);
        if (fill.Lead())
        {
            KeptFlow.Current?.Leading();
            return (fill, true);
        }
        return (fill, false);
    }

    /// <summary>A Fresh call's own fill: any fill already under way for its key is fenced, its answer handed on but not kept.</summary>
    public KeptFill Fence(string key)
    {
        var fresh = new KeptFill(key, _fills);
        fresh.Lead();
        if (_fills.TryGetValue(key, out var older))
        {
            older.Fenced = true;
        }
        KeptFlow.Current?.Leading();
        return fresh;
    }
}

/// <summary>
/// A kept send's flow, entered where the send begins so everything it awaits shares it: once it leads a fill, nothing under it
/// (a handler of its send, a send its own sends) waits on any fill, so none waits on itself.
/// </summary>
internal sealed class KeptFlow
{
    private static readonly AsyncLocal<KeptFlow?> Flowing = new();

    public static KeptFlow? Current => Flowing.Value;

    public bool Leads { get; private set; }

    public void Leading() => Leads = true;

    /// <summary>This send's flow, unless it's under one already, whose it stays.</summary>
    public static IDisposable? Enter()
    {
        if (Flowing.Value is not null)
        {
            return null;
        }
        Flowing.Value = new KeptFlow();
        return new Left();
    }

    private sealed class Left : IDisposable
    {
        public void Dispose() => Flowing.Value = null;
    }
}

/// <summary>One send of a kept answer every concurrent miss of its key in this process waits for.</summary>
internal sealed class KeptFill(string key, ConcurrentDictionary<string, KeptFill> fills)
{
    private readonly TaskCompletionSource<string?> _kept = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _led;
    private int _waiting;

    public int Waiting => Volatile.Read(ref _waiting);

    /// <summary>A Fresh call began after it: what it answers is handed to its waiters, and never kept.</summary>
    public bool Fenced { get; set; }

    public bool Lead() => Interlocked.Exchange(ref _led, 1) == 0;

    /// <summary>What its waiters are answered: the sealed answer its leader read, whatever the store does with it.</summary>
    public void Hand(string sealedAnswer) => _kept.TrySetResult(sealedAnswer);

    /// <summary>Ended however its leader's call ended: nothing for its waiters, unless it handed them something already.</summary>
    public void End()
    {
        // Gone first, so a waiter it hands nothing finds no ended fill to wait on again.
        fills.TryRemove(KeyValuePair.Create(key, this));
        _kept.TrySetResult(null);
    }

    /// <summary>What it handed on; this caller's cancellation ends its wait alone, never the send.</summary>
    public async Task<string?> WaitAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref _waiting);
        try
        {
            return await _kept.Task.WaitAsync(ct);
        }
        finally
        {
            Interlocked.Decrement(ref _waiting);
        }
    }
}

/// <summary>
/// Kept answers' tokens in memory, a test's: where no database keeps them (a test of an adapter alone). A forget holds at
/// once, as no transaction is there to roll it back.
/// </summary>
internal sealed class KeptTokensInMemory : IKeptTokens
{
    private readonly ConcurrentDictionary<string, Guid> _tokens = new(StringComparer.Ordinal);

    /// <summary>Where a test replaces a credential behind its unit's back: whether the one loaded is still its row's.</summary>
    public Func<ISealed, bool>? Current { get; set; }

    public Task<Result<KeptTokens>> ReadAsync(ICallContext call, byte[] account, byte[] request, ISealed? loaded, CancellationToken ct) =>
        Task.FromResult<Result<KeptTokens>>(Read(account, request) with { Current = loaded is null || Current?.Invoke(loaded) != false });

    public Task ForgetAsync(ICallContext call, byte[] account, byte[]? request, CancellationToken ct)
    {
        _tokens[Name(account, request ?? [])] = Guid.NewGuid();
        return Task.CompletedTask;
    }

    public Task<Result<Guid?>> RefreshAsync(ICallContext call, byte[] account, byte[] request, KeptTokens seen, CancellationToken ct)
    {
        lock (_tokens)
        {
            if (Read(account, request) is var now && (now.Account, now.Request) != (seen.Account, seen.Request))
            {
                return Task.FromResult<Result<Guid?>>((Guid?)null);
            }
            var fresh = Guid.NewGuid();
            _tokens[Name(account, request)] = fresh;
            return Task.FromResult<Result<Guid?>>(fresh);
        }
    }

    private KeptTokens Read(byte[] account, byte[] request) =>
        new(_tokens.GetValueOrDefault(Name(account, [])), _tokens.GetValueOrDefault(Name(account, request)));

    private static string Name(byte[] account, byte[] request) => $"{Convert.ToHexString(account)}/{Convert.ToHexString(request)}";
}

/// <summary>Kept answers in this process's memory, a test's: held until their time passes on the clock the test keeps.</summary>
internal sealed class KeptStoreInMemory(TimeProvider time) : IKeptStore
{
    private readonly ConcurrentDictionary<string, (string Value, DateTimeOffset Until)> _kept = new(StringComparer.Ordinal);

    public ValueTask<string?> GetAsync(string key, CancellationToken ct) =>
        ValueTask.FromResult(_kept.TryGetValue(key, out var kept) && kept.Until > time.GetUtcNow() ? kept.Value : null);

    public ValueTask SetAsync(string key, string sealedAnswer, TimeSpan expiry, CancellationToken ct)
    {
        _kept[key] = (sealedAnswer, time.GetUtcNow() + expiry);
        return ValueTask.CompletedTask;
    }

    public ValueTask RemoveAsync(string key, CancellationToken ct)
    {
        _kept.TryRemove(key, out _);
        return ValueTask.CompletedTask;
    }

    /// <summary>Every entry as the store holds it: what a reader of the store sees.</summary>
    public IReadOnlyList<(string Key, string Value)> Entries => [.. _kept.Select(e => (e.Key, e.Value.Value))];

    /// <summary>Every entry's bytes changed, as a store that kept them badly would answer them.</summary>
    public void Corrupt()
    {
        foreach (var (key, kept) in _kept)
        {
            _kept[key] = (Convert.ToBase64String(Encoding.UTF8.GetBytes("not what was kept")), kept.Until);
        }
    }
}
