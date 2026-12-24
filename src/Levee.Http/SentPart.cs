using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Levee.Http;

/// <summary>
/// One part of a multipart body as it was sent (<see cref="ProviderContent.Related"/>, <see cref="ProviderContent.FormData"/>),
/// read back by what the vendor would see: a stand-in's request, a faked wire's send.
/// </summary>
public sealed class SentPart
{
    private readonly byte[] _bytes;
    private readonly JsonSerializerOptions _wire;

    private SentPart(string contentType, string? name, string? fileName, byte[] bytes, JsonSerializerOptions wire)
    {
        ContentType = contentType;
        Name = name;
        FileName = fileName;
        _bytes = bytes;
        _wire = wire;
    }

    /// <summary>Its <c>Content-Type</c>, as sent.</summary>
    public string ContentType { get; }

    /// <summary>A form's field name, or null for a part known by its place.</summary>
    public string? Name { get; }

    /// <summary>A form's upload's file name, or null.</summary>
    public string? FileName { get; }

    /// <summary>Its bytes, as sent.</summary>
    public ReadOnlyMemory<byte> Bytes => _bytes;

    /// <summary>The part read back as one of the vendor's records, as strictly as the provider's wire reads an answer.</summary>
    public T Read<T>()
        where T : class
    {
        VendorRecords.Hold(typeof(T));
        return JsonSerializer.Deserialize<T>(_bytes, _wire) ?? throw new InvalidOperationException($"A part is null, not a {typeof(T).Name}.");
    }

    /// <summary>
    /// The parts of a body sent under <paramref name="contentType"/>, in order; empty where it isn't multipart. One that
    /// names multipart and isn't framed as its boundary says is thrown: what was sent isn't what Levee wrote.
    /// </summary>
    internal static IReadOnlyList<SentPart> Of(string? contentType, ReadOnlySpan<byte> body, JsonSerializerOptions wire)
    {
        if (contentType is null || !MediaTypeHeaderValue.TryParse(contentType, out var type) || type.MediaType?.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase) != true)
        {
            return [];
        }
        var boundary = type.Parameters.FirstOrDefault(p => string.Equals(p.Name, "boundary", StringComparison.OrdinalIgnoreCase))?.Value?.Trim('"')
            ?? throw new InvalidOperationException($"A {type.MediaType} body was sent with no boundary.");
        var delimiter = Encoding.ASCII.GetBytes($"--{boundary}");
        var between = Encoding.ASCII.GetBytes($"\r\n--{boundary}");
        if (!body.StartsWith(delimiter))
        {
            throw new InvalidOperationException($"A {type.MediaType} body doesn't open with its boundary.");
        }
        var parts = new List<SentPart>();
        var rest = body[delimiter.Length..];
        while (!rest.StartsWith("--"u8))
        {
            var end = rest.StartsWith("\r\n"u8) ? rest[2..].IndexOf(between) : -1;
            if (end < 0)
            {
                throw new InvalidOperationException($"A {type.MediaType} body's part isn't closed by its boundary.");
            }
            var part = rest.Slice(2, end);
            var blank = part.IndexOf("\r\n\r\n"u8);
            if (blank < 0)
            {
                throw new InvalidOperationException($"A {type.MediaType} body's part has no blank line after its headers.");
            }
            parts.Add(Part(Encoding.UTF8.GetString(part[..blank]), part[(blank + 4)..].ToArray(), wire));
            rest = rest[(2 + end + between.Length)..];
        }
        return parts;
    }

    private static SentPart Part(string head, byte[] bytes, JsonSerializerOptions wire)
    {
        string? contentType = null, name = null, fileName = null;
        foreach (var line in head.Split("\r\n"))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0)
            {
                continue;
            }
            var (header, value) = (line[..colon].Trim(), line[(colon + 1)..].Trim());
            if (header.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                contentType = value;
            }
            else if (header.Equals("Content-Disposition", StringComparison.OrdinalIgnoreCase) && ContentDispositionHeaderValue.TryParse(value, out var disposition))
            {
                name = disposition.Name?.Trim('"');
                fileName = disposition.FileName?.Trim('"');
            }
        }
        return new(contentType ?? "text/plain", name, fileName, bytes, wire);
    }
}
