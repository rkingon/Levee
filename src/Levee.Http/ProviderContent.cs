using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Levee.Http;

/// <summary>
/// A request's body that's no record of the vendor's: a document's bytes under its media type (<see cref="Bytes"/>), or a
/// multipart body of parts, a vendor's record and a document's bytes side by side (<see cref="Related"/>, as Google's
/// uploads take a file's metadata and its bytes; <see cref="FormData"/>, as a form's upload does). Sent by
/// <c>ProviderRequest.Post</c>, <c>Put</c>, <c>Patch</c> or <c>Delete</c>, written once for the call as every body is, so
/// each attempt, and the send after a 401, carries the same bytes. Levee keeps its own copy of what it's handed, and a multipart body
/// framed once more as it's written; past the provider's <see cref="ProviderOptions.MaxRequestBytes"/>, the send is
/// answered <c>provider.request_too_large</c>, nothing sent. Never logged, never shown: a trace says a body was sent, not
/// what it was.
/// </summary>
[Brief("A document sent to a vendor (an upload as its bytes, a file's metadata and bytes as multipart/related, a form's upload)",
    Shape = "ProviderRequest.Post(\"<your-path>\", ProviderContent.Bytes(\"<media/type>\", <yourBytes>)), or ProviderContent.Related(ProviderPart.Json(new <YourVendorMetadata>(...)), ProviderPart.Bytes(\"<media/type>\", <yourBytes>)), or ProviderContent.FormData(ProviderPart.Bytes(...).Named(\"<field>\", \"<file name>\")), with its credential as any send's (ProviderCredential.Granted(grant)). Never an HttpContent, a stream or a JSON body as bytes.",
    Index = "`ProviderContent.Bytes(...)`, `ProviderContent.Related(ProviderPart.Json(...), ProviderPart.Bytes(...))`",
    Doc = "docs/providers.md#A document, sent as its bytes")]
public sealed class ProviderContent
{
    private readonly byte[]? _bytes;
    private readonly string _mediaType;
    private readonly ProviderPart[] _parts;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonSerializerOptions, Prepared> _prepared = [];

    private ProviderContent(string mediaType, byte[]? bytes, ProviderPart[] parts)
    {
        _mediaType = mediaType;
        _bytes = bytes;
        _parts = parts;
    }

    /// <summary>
    /// A document's bytes, sent as they are under <paramref name="mediaType"/> (<c>application/pdf</c>, <c>image/png</c>,
    /// <c>text/csv; charset=utf-8</c>, its parameters as written). Copied as it's made: changing the array after changes
    /// nothing sent. Not JSON, a form or multipart, each of which has its own shape.
    /// </summary>
    public static ProviderContent Bytes(string mediaType, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var held = Held(mediaType, nameof(mediaType));
        if (Json(held) || string.Equals(held.MediaType, "application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"A body of {held.MediaType} is one of the vendor's records, sent as one so the vendor is held to its members: ProviderRequest.Post(\"<your-path>\", new <YourVendorRecord>(...)), "
                + "or ProviderRequest.PostForm(\"<your-path>\", new <YourVendorForm>(...)). A document that's JSON goes as a part, ProviderPart.Bytes(\"application/json\", <yourBytes>), beside its metadata.",
                nameof(mediaType));
        }
        return new(held.ToString(), [.. bytes], []);
    }

    /// <summary>
    /// A <c>multipart/related</c> body (RFC 2387) of <paramref name="parts"/> in order, the first its root: a file's metadata,
    /// <see cref="ProviderPart.Json{TRecord}"/>, then its bytes, <see cref="ProviderPart.Bytes"/>, as Google's
    /// <c>uploadType=multipart</c> takes them. No part named.
    /// </summary>
    public static ProviderContent Related(params ProviderPart[] parts)
    {
        Held(parts);
        if (parts.FirstOrDefault(p => p.Name is not null) is { } named)
        {
            throw new ArgumentException($"A multipart/related part is known by its place, not a name: drop .Named(\"{named.Name}\"), or send a form's upload, ProviderContent.FormData(...).", nameof(parts));
        }
        return new("multipart/related", null, [.. parts]);
    }

    /// <summary>A <c>multipart/form-data</c> body (RFC 7578) of <paramref name="parts"/>, each named as the vendor's form names it (<see cref="ProviderPart.Named"/>).</summary>
    public static ProviderContent FormData(params ProviderPart[] parts)
    {
        Held(parts);
        if (parts.Any(p => p.Name is null))
        {
            throw new ArgumentException("Each part of a multipart/form-data body is a field the vendor's form names: ProviderPart.Bytes(\"<media/type>\", <yourBytes>).Named(\"<field>\", \"<file name>\").", nameof(parts));
        }
        return new("multipart/form-data", null, [.. parts]);
    }

    private static void Held(ProviderPart[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Length == 0 || parts.Any(p => p is null))
        {
            throw new ArgumentException("A multipart body is one part or more, none null.", nameof(parts));
        }
    }

    /// <summary>
    /// The body's length as it's sent (a multipart's parts, their headers and its framing), measured part by part before
    /// anything is framed and kept for the write; null once it passes <paramref name="max"/>, where it stops: no later part is
    /// written, a record's no further than the bound, and nothing of it kept.
    /// </summary>
    internal long? Length(JsonSerializerOptions wire, long max) => Prepare(wire, max)?.Length;

    /// <summary>
    /// The body as it's sent, written once per wire: a document's bytes as handed, or the parts framed into one array between
    /// a boundary made of what they carry, so the same parts are the same bytes on every write (a recording finds them), no
    /// part carries the boundary, and no record's getter runs twice.
    /// </summary>
    internal ProviderBody Written(JsonSerializerOptions wire)
    {
        var prepared = Prepare(wire, Array.MaxLength)
            ?? throw new InvalidOperationException($"A {_mediaType} body is more than one array holds; it's refused before it's written.");
        lock (prepared)
        {
            return prepared.Body ??= Frame(prepared);
        }
    }

    private Prepared? Prepare(JsonSerializerOptions wire, long max)
    {
        lock (_prepared)
        {
            if (_prepared.TryGetValue(wire, out var kept))
            {
                return kept.Length <= max ? kept : null;
            }
            Prepared prepared;
            if (_bytes is not null)
            {
                if (_bytes.LongLength > max)
                {
                    return null;
                }
                prepared = new([], "", _bytes.LongLength)
                {
                    Body = new ProviderBody(_bytes, MediaTypeHeaderValue.Parse(_mediaType).MediaType!) { ContentType = _mediaType },
                };
            }
            else
            {
                // A part's delimiter line and the CRLF after its bytes, and the close, each frame a 54-byte boundary in 60.
                const long Delimiting = 60;
                var parts = new List<(byte[] Head, byte[] Bytes)>(_parts.Length);
                var length = Delimiting;
                foreach (var part in _parts)
                {
                    if (part.Written(wire, max - length - Delimiting) is not { } written)
                    {
                        return null;
                    }
                    parts.Add(written);
                    length += Delimiting + written.Head.LongLength + written.Bytes.LongLength;
                    if (length > max)
                    {
                        return null;
                    }
                }
                prepared = new([.. parts], Boundary([.. parts]), length);
            }
            _prepared.Add(wire, prepared);
            return prepared;
        }
    }

    private ProviderBody Frame(Prepared prepared)
    {
        var delimiter = Encoding.ASCII.GetBytes($"--{prepared.Boundary}\r\n");
        var framed = new byte[prepared.Length];
        var at = 0;
        void Put(ReadOnlySpan<byte> bytes)
        {
            bytes.CopyTo(framed.AsSpan(at));
            at += bytes.Length;
        }
        foreach (var (head, bytes) in prepared.Parts)
        {
            Put(delimiter);
            Put(head);
            Put(bytes);
            Put("\r\n"u8);
        }
        Put(Encoding.ASCII.GetBytes($"--{prepared.Boundary}--\r\n"));
        if (at != framed.Length)
        {
            throw new System.Diagnostics.UnreachableException($"A {_mediaType} body measured {framed.Length} bytes was framed in {at}.");
        }
        // RFC 2387 names the root's media type on a multipart/related body: its first part's, without parameters.
        var type = _mediaType == "multipart/related" ? $"; type=\"{MediaTypeHeaderValue.Parse(_parts[0].MediaType).MediaType}\"" : "";
        return new ProviderBody(framed, _mediaType) { ContentType = $"{_mediaType}; boundary={prepared.Boundary}{type}" };
    }

    /// <summary>A body measured under one wire: its parts as written, its boundary and its whole length; framed once, when it's sent.</summary>
    private sealed record Prepared((byte[] Head, byte[] Bytes)[] Parts, string Boundary, long Length)
    {
        public ProviderBody? Body { get; set; }
    }

    private string Boundary((byte[] Head, byte[] Bytes)[] parts)
    {
        for (var salt = 0; ; salt++)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(Encoding.ASCII.GetBytes($"{_mediaType}\n{salt}\n"));
            foreach (var (head, bytes) in parts)
            {
                hash.AppendData(BitConverter.GetBytes(head.LongLength));
                hash.AppendData(head);
                hash.AppendData(BitConverter.GetBytes(bytes.LongLength));
                hash.AppendData(bytes);
            }
            var boundary = $"levee_{Convert.ToHexStringLower(hash.GetHashAndReset().AsSpan(0, 24))}";
            var marker = Encoding.ASCII.GetBytes($"--{boundary}");
            if (!parts.Any(p => p.Head.AsSpan().IndexOf(marker) >= 0 || p.Bytes.AsSpan().IndexOf(marker) >= 0))
            {
                return boundary;
            }
        }
    }

    internal static MediaTypeHeaderValue Held(string mediaType, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaType, parameter);
        if (!MediaTypeHeaderValue.TryParse(mediaType, out var held) || held.MediaType is not { } type || type.Contains('*', StringComparison.Ordinal)
            || type.Split('/') is not [{ Length: > 0 }, { Length: > 0 }])
        {
            throw new ArgumentException($"'{mediaType}' isn't one media type: type/subtype, its parameters after (text/csv; charset=utf-8), no wildcard.", parameter);
        }
        if (type.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"A {type} body is made of its parts, its boundary Levee's: ProviderContent.Related(...) or ProviderContent.FormData(...).", parameter);
        }
        return held;
    }

    internal static bool Json(MediaTypeHeaderValue type) => string.Equals(type.MediaType, "application/json", StringComparison.OrdinalIgnoreCase)
        || type.MediaType!.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// One part of a multipart body (<see cref="ProviderContent.Related"/>, <see cref="ProviderContent.FormData"/>): one of the
/// vendor's records as the provider's wire writes it (<see cref="Json{TRecord}"/>), or a document's bytes
/// (<see cref="Bytes"/>).
/// </summary>
public sealed class ProviderPart
{
    private readonly object? _record;
    private readonly Type? _recordType;
    private readonly byte[]? _bytes;
    private readonly string _mediaType;

    private ProviderPart(string mediaType, object? record, Type? recordType, byte[]? bytes, string? name = null, string? fileName = null)
    {
        _mediaType = mediaType;
        _record = record;
        _recordType = recordType;
        _bytes = bytes;
        Name = name;
        FileName = fileName;
    }

    /// <summary>One of the vendor's records, held to the rule for a body and written by the provider's wire as JSON (a file's metadata).</summary>
    public static ProviderPart Json<TRecord>(TRecord record)
        where TRecord : notnull
    {
        ArgumentNullException.ThrowIfNull(record);
        return new("application/json; charset=UTF-8", record, typeof(TRecord), null);
    }

    /// <summary>A document's bytes under <paramref name="mediaType"/>, copied as it's made. A document that's JSON is sent as it is here, beside its metadata.</summary>
    public static ProviderPart Bytes(string mediaType, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return new(ProviderContent.Held(mediaType, nameof(mediaType)).ToString(), null, null, [.. bytes]);
    }

    /// <summary>The part as a form's field (<see cref="ProviderContent.FormData"/>): its name, and a file's name where it's an upload.</summary>
    public ProviderPart Named(string name, string? fileName = null)
    {
        Quotable(name, nameof(name));
        if (fileName is not null)
        {
            Quotable(fileName, nameof(fileName));
        }
        return new(_mediaType, _record, _recordType, _bytes, name, fileName);
    }

    private static void Quotable(string value, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameter);
        if (value.Any(c => c is '"' or '\\' || char.IsControl(c)))
        {
            throw new ArgumentException($"A form field's {parameter} is sent quoted, so it holds no quote, backslash or control character: '{value}'.", parameter);
        }
    }

    internal string? Name { get; }

    internal string? FileName { get; }

    internal string MediaType => _mediaType;

    /// <summary>
    /// Its headers, each line ended and the blank line after them, and its bytes; null where they'd pass <paramref name="budget"/>,
    /// its headers counted before its record is read.
    /// </summary>
    internal (byte[] Head, byte[] Bytes)? Written(JsonSerializerOptions wire, long budget)
    {
        var head = Head();
        budget -= head.LongLength;
        if (_recordType is not { } type)
        {
            return _bytes!.LongLength > budget ? null : (head, _bytes);
        }
        VendorRecords.Hold(type);
        var capped = new CappedWriter(budget);
        using (var json = new Utf8JsonWriter(capped))
        {
            try
            {
                JsonSerializer.Serialize(json, _record, type, wire);
            }
            catch (CappedWriter.Passed)
            {
                return null;
            }
        }
        return capped.WrittenCount > budget ? null : (head, capped.WrittenSpan.ToArray());
    }

    private byte[] Head()
    {
        var head = new StringBuilder();
        if (Name is { } name)
        {
            head.Append("Content-Disposition: form-data; name=\"").Append(name).Append('"');
            if (FileName is { } file)
            {
                head.Append("; filename=\"").Append(file).Append('"');
            }
            head.Append("\r\n");
        }
        head.Append("Content-Type: ").Append(_mediaType).Append("\r\n\r\n");
        return Encoding.UTF8.GetBytes(head.ToString());
    }

    /// <summary>
    /// A record's JSON written no further than a budget, refused as the writer asks for room past it: before the value that
    /// would pass it is buffered, and before any later member of the record is read.
    /// </summary>
    private sealed class CappedWriter(long budget) : System.Buffers.IBufferWriter<byte>
    {
        private readonly System.Buffers.ArrayBufferWriter<byte> _written = new();

        public int WrittenCount => _written.WrittenCount;

        public ReadOnlySpan<byte> WrittenSpan => _written.WrittenSpan;

        public void Advance(int count) => _written.Advance(count);

        public Memory<byte> GetMemory(int sizeHint = 0) => _written.GetMemory(Room(sizeHint));

        public Span<byte> GetSpan(int sizeHint = 0) => _written.GetSpan(Room(sizeHint));

        private int Room(int sizeHint) => _written.WrittenCount + (long)Math.Max(sizeHint, 1) > budget ? throw new Passed() : sizeHint;

        internal sealed class Passed : Exception;
    }
}
