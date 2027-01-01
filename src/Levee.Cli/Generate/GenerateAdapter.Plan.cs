using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Levee.Cli;

internal static partial class GenerateAdapter
{
    private sealed record Selection(Func<string, string>? Edit, string? Note);

    private static readonly JsonSerializerOptions Settings = new() { WriteIndented = true, IndentSize = 2, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// The port's setting, naming the new adapter, in the one Host's settings: only where it's unset and the port has no
    /// default, since the Host doesn't start without it then, and only by adding it where nothing of it is: no key on its
    /// path, as configuration reads keys (nested or written flat with colons, in any case). A file that isn't UTF-8 JSON
    /// written as .NET writes it is the deployment's, left as it is.
    /// </summary>
    private static Selection Select(string settings, string setting, string adapter, string? fallback, string file)
    {
        var manual = $"{setting} chooses the adapter: set it to {adapter} in {file}";
        if (Plan.Utf8(settings) is not { } text || Parse(text) is not { } document || document.ToJsonString(Settings) + "\n" != text)
        {
            return new(null, $"{manual} ({file} is written in a way this doesn't rewrite).");
        }
        // Anything at the setting or under it, or a value where a section on its path would be: a section it's added into isn't.
        var on = Keys(document, "").Where(k => string.Equals(k.Key, setting, StringComparison.OrdinalIgnoreCase)
            || k.Key.StartsWith(setting + ":", StringComparison.OrdinalIgnoreCase)
            || (setting.StartsWith(k.Key + ":", StringComparison.OrdinalIgnoreCase) && k.Value is not JsonObject)).ToList();
        if (on is [{ Value: JsonValue value } only] && string.Equals(only.Key, setting, StringComparison.OrdinalIgnoreCase) && value.TryGetValue<string>(out var chosen))
        {
            return string.Equals(chosen.Trim(), adapter, StringComparison.Ordinal) ? new(null, null)
                : new(null, $"{setting} chooses '{chosen}' in {file}: set it to {adapter} where {adapter} is to serve.");
        }
        if (on.Count > 0)
        {
            return new(null, $"{manual}: {string.Join(", ", on.Select(k => k.Key))} is there already, so it's left as it is.");
        }
        if (fallback is not null)
        {
            return new(null, $"{setting} is unset, so {fallback} serves: set it to {adapter} where {adapter} is to.");
        }
        var path = setting.Split(':');
        JsonObject section = document;
        foreach (var key in path[..^1])
        {
            var found = section.Where(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count > 1 || found is [{ Value: not JsonObject }])
            {
                return new(null, $"{manual}: it names {key} more than one way, so it's left as it is.");
            }
            if (found is not [{ Value: JsonObject inner }])
            {
                break;
            }
            section = inner;
        }
        return new(Choose(path, adapter), null);
    }

    /// <summary>
    /// The vendor's addresses (<c>{name}:Url</c>), in a Host's settings, so it starts with only its key to set: only where
    /// nothing of <paramref name="name"/> is there, in a file written as .NET writes it. Null otherwise.
    /// </summary>
    internal static Func<string, string>? Address(string settings, string name, params (string Key, string Url)[] addresses)
    {
        if (Plan.Utf8(settings) is not { } text || Parse(text) is not { } document || document.ToJsonString(Settings) + "\n" != text
            || Keys(document, "").Any(k => string.Equals(k.Key, name, StringComparison.OrdinalIgnoreCase) || k.Key.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }
        return text => addresses.Aggregate(text, (edited, a) => Choose([name, a.Key], a.Url)(edited));
    }

    /// <summary>What a settings file says <paramref name="key"/> is (<c>Billing:Url</c>), or null where it doesn't.</summary>
    internal static string? Setting(string settings, string key) =>
        Plan.Utf8(settings) is { } text && Parse(text, new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) is { } document
            ? Keys(document, "").FirstOrDefault(k => string.Equals(k.Key, key, StringComparison.OrdinalIgnoreCase)).Value?.ToString() : null;

    private static JsonObject? Parse(string text, JsonDocumentOptions options = default)
    {
        try
        {
            return JsonNode.Parse(text, documentOptions: options) as JsonObject;
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    // Every key configuration reads from the file, and the node it reads it from: a section, a value, a list's item.
    private static IEnumerable<(string Key, JsonNode? Value)> Keys(JsonNode? node, string prefix)
    {
        var children = node switch
        {
            JsonObject o => o.Select(p => (p.Key, p.Value)),
            JsonArray a => a.Select((v, i) => (i.ToString(CultureInfo.InvariantCulture), v)),
            _ => [],
        };
        foreach (var (key, child) in children)
        {
            var full = prefix.Length == 0 ? key : $"{prefix}:{key}";
            yield return (full, child);
            foreach (var nested in Keys(child, full))
            {
                yield return nested;
            }
        }
    }

    // Each section on the path as the file already names it, the setting added under the last that's there.
    private static Func<string, string> Choose(string[] path, string adapter) => text =>
    {
        var document = Parse(text) ?? throw new CliException("The settings changed since this read them; nothing was written. Fix: run it again.");
        var section = document;
        foreach (var key in path[..^1])
        {
            if (section.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)).Value is JsonObject inner)
            {
                section = inner;
                continue;
            }
            JsonObject added = [];
            section[key] = added;
            section = added;
        }
        section[path[^1]] = adapter;
        return document.ToJsonString(Settings) + "\n";
    };

    /// <summary>
    /// What the command would change: each file it creates, unless one is there (kept, whatever it holds), and each it
    /// edits, by insertions alone, read as LF and written back with the line breaks and byte-order mark it had. A file that
    /// isn't UTF-8 is refused. Each file is written only if it's still as it was read, checked as it's written, under a lock.
    /// </summary>
    internal sealed class Plan(string root)
    {
        private sealed record Read(byte[]? Raw, string? Before, string After);

        private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

        private readonly Dictionary<string, Read> _changes = new(StringComparer.Ordinal);

        public List<string> Kept { get; } = [];

        public IReadOnlyList<(string Path, string? Before, string After)> Changes =>
            [.. _changes.Where(c => c.Value.Before != c.Value.After).Select(c => (c.Key, c.Value.Before, c.Value.After))];

        public void Create(string path, string content)
        {
            if (File.Exists(path))
            {
                if (Utf8(path) is not { } there || Files.Lf(there) != content)
                {
                    Kept.Add(path);
                }
                return;
            }
            _changes[path] = new(null, null, content);
        }

        public void Edit(string path, Func<string, string> edit)
        {
            if (!_changes.TryGetValue(path, out var planned))
            {
                var raw = File.ReadAllBytes(path);
                var text = Decode(raw) ?? throw new CliException($"{Display(path)} isn't UTF-8, which this edits alone; nothing was written. Fix: save it as UTF-8, or make its change by hand.");
                planned = new(raw, Files.Lf(text), Files.Lf(text));
            }
            _changes[path] = planned with { After = edit(planned.After) };
        }

        public string Display(string path) => Relative(root, path);

        /// <summary>Called as each file is about to be written: what a test changes there, between the check and the write.</summary>
        internal Action<string>? Writing { get; init; }

        public void Write()
        {
            var changes = _changes.Where(c => c.Value.Before != c.Value.After).ToList();
            foreach (var (path, read) in changes)
            {
                try
                {
                    if (read.Raw is null ? File.Exists(path) : !File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(read.Raw))
                    {
                        throw new IOException("changed");
                    }
                }
                catch (IOException)
                {
                    throw new CliException($"{Display(path)} changed since this read it; nothing was written. Fix: run it again.");
                }
            }
            List<string> written = [];
            var fresh = Files.Unfoldered(changes.Select(c => c.Key));
            foreach (var (path, read) in changes)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                Writing?.Invoke(path);
                try
                {
                    // Held from the check to the write, so nothing written between them is written over.
                    using var file = new FileStream(path, read.Raw is null ? FileMode.CreateNew : FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    if (read.Raw is not null)
                    {
                        using var current = new MemoryStream();
                        file.CopyTo(current);
                        if (!current.ToArray().AsSpan().SequenceEqual(read.Raw))
                        {
                            throw new IOException("changed");
                        }
                        file.SetLength(0);
                    }
                    file.Write(Encode(read));
                    written.Add(Display(path));
                }
                catch (IOException)
                {
                    throw new CliException($"{Display(path)} changed as this wrote it, so it wasn't written{(written.Count == 0 ? ", nor anything else" : $"; {string.Join(", ", written)} was")}. Fix: look at it, then run it again.");
                }
            }
            Files.Announce(fresh);
        }

        /// <summary>The file's text if it's UTF-8 (a byte-order mark aside), or null.</summary>
        public static string? Utf8(string path) => Decode(File.ReadAllBytes(path));

        private static string? Decode(byte[] raw)
        {
            try
            {
                var text = Strict.GetString(raw.AsSpan().StartsWith(Bom) ? raw[Bom.Length..] : raw);
                // UTF-16 without its mark decodes as UTF-8 with a NUL beside each character.
                return text.Contains('\0', StringComparison.Ordinal) ? null : text;
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
        }

        private static byte[] Encode(Read read)
        {
            var crlf = read.Raw is not null && Decode(read.Raw)!.Contains("\r\n", StringComparison.Ordinal);
            var text = Strict.GetBytes(crlf ? read.After.Replace("\n", "\r\n", StringComparison.Ordinal) : read.After);
            return read.Raw is not null && read.Raw.AsSpan().StartsWith(Bom) ? [.. Bom, .. text] : text;
        }
    }

    /// <summary>The change as a unified diff, three lines of context around each hunk.</summary>
    internal static IEnumerable<string> UnifiedDiff(string path, string? before, string after)
    {
        string[] Lines(string? text) => text is null or "" ? [] : text.TrimEnd('\n').Split('\n');
        var (a, b) = (Lines(before), Lines(after));
        yield return before is null ? "--- /dev/null" : $"--- a/{path}";
        yield return $"+++ b/{path}";
        var lcs = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
        {
            for (var j = b.Length - 1; j >= 0; j--)
            {
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }
        var script = new List<(char Op, string Line, int A, int B)>();
        for (int i = 0, j = 0; i < a.Length || j < b.Length;)
        {
            if (i < a.Length && j < b.Length && a[i] == b[j])
            {
                script.Add((' ', a[i], i++, j++));
            }
            else if (i < a.Length && (j == b.Length || lcs[i + 1, j] >= lcs[i, j + 1]))
            {
                script.Add(('-', a[i], i++, j));
            }
            else
            {
                script.Add(('+', b[j], i, j++));
            }
        }
        const int Context = 3;
        for (var k = 0; k < script.Count;)
        {
            if (script[k].Op == ' ')
            {
                k++;
                continue;
            }
            var start = Math.Max(0, k - Context);
            var end = k;
            for (var last = k; end < script.Count; end++)
            {
                if (script[end].Op != ' ')
                {
                    last = end;
                }
                else if (end - last > Context * 2)
                {
                    end = last + Context + 1;
                    break;
                }
            }
            end = Math.Min(end, script.Count);
            var hunk = script.GetRange(start, end - start);
            var removed = hunk.Count(h => h.Op != '+');
            var added = hunk.Count(h => h.Op != '-');
            yield return $"@@ -{(removed == 0 ? hunk[0].A : hunk[0].A + 1)},{removed} +{(added == 0 ? hunk[0].B : hunk[0].B + 1)},{added} @@";
            foreach (var h in hunk)
            {
                yield return $"{h.Op}{h.Line}";
            }
            k = end;
        }
    }
}
