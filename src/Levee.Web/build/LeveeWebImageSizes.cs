// A project's component images: each image in a folder with a .razor component, its size read from its header (nothing
// decoded). LeveeWebImageSizes lists them in obj for the generator, as "relative/path|width|height"; LeveeWebImagesJson
// lists a web's, its own and its shared Web projects', in ui/.levee/images.json for its Vite. Compiled by MSBuild's
// RoslynCodeTaskFactory from this file (Levee.Web.targets), and by Levee.Web.Tests, which hold each format to it.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

public sealed class LeveeWebImageSizes : Task
{
    /// <summary>Every image file under the project, beside a component or not.</summary>
    public ITaskItem[] Candidates { get; set; } = Array.Empty<ITaskItem>();

    /// <summary>The project's components (.razor, _Imports.razor aside): an image is a component's when it's in a folder of one.</summary>
    public ITaskItem[] Components { get; set; } = Array.Empty<ITaskItem>();

    [Required] public string ProjectDirectory { get; set; } = "";

    [Required] public string AssemblyName { get; set; } = "";

    [Required] public string Listing { get; set; } = "";

    /// <summary>Each component image, its Key (the assembly's name and its path in the project), Width and Height.</summary>
    [Output] public ITaskItem[] Images { get; set; } = Array.Empty<ITaskItem>();

    public override bool Execute()
    {
        var root = Path.GetFullPath(ProjectDirectory).Replace('\\', '/').TrimEnd('/') + "/";
        var folders = new HashSet<string>(Components.Select(c => Folder(Path.GetFullPath(c.ItemSpec))), StringComparer.Ordinal);
        var lines = new List<string>();
        var images = new List<ITaskItem>();
        foreach (var path in Candidates.Select(c => Path.GetFullPath(c.ItemSpec).Replace('\\', '/')).Distinct().OrderBy(p => p, StringComparer.Ordinal))
        {
            if (!folders.Contains(Folder(path)) || !path.StartsWith(root, StringComparison.Ordinal))
            {
                continue;
            }
            var size = ImageSize.Read(path);
            if (size is null)
            {
                Log.LogError(null, null, null, path, 0, 0, 0, 0,
                    "{0} is beside a component, so it's built as the component's image, but its size can't be read from it: it isn't a PNG, JPEG, WebP, GIF or SVG with a width and height (or a viewBox). Fix: save it again in one of those formats, or move it out of the component's folder (a file the page links as it is goes in wwwroot).",
                    path);
                continue;
            }
            var relative = path.Substring(root.Length);
            lines.Add($"{relative}|{size.Value.Width}|{size.Value.Height}");
            var image = new TaskItem(path);
            image.SetMetadata("Key", AssemblyName + "/" + relative);
            image.SetMetadata("Width", size.Value.Width.ToString(System.Globalization.CultureInfo.InvariantCulture));
            image.SetMetadata("Height", size.Value.Height.ToString(System.Globalization.CultureInfo.InvariantCulture));
            images.Add(image);
        }
        Images = images.ToArray();
        Write(Listing, string.Concat(lines.Select(l => l + "\n")));
        return !Log.HasLoggedErrors;
    }

    private static string Folder(string path)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.Substring(0, normalized.LastIndexOf('/') + 1);
    }

    internal static void Write(string path, string text)
    {
        if (!File.Exists(path) || File.ReadAllText(path) != text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
    }
}

public sealed class LeveeWebImagesJson : Task
{
    /// <summary>The web's component images and its shared Web projects', each with its Key, Width and Height; a key twice is the first's.</summary>
    public ITaskItem[] Images { get; set; } = Array.Empty<ITaskItem>();

    [Required] public string Json { get; set; } = "";

    public override bool Execute()
    {
        var from = Path.GetDirectoryName(Path.GetFullPath(Json))!;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<string>();
        foreach (var image in Images)
        {
            var key = image.GetMetadata("Key");
            if (!seen.Add(key))
            {
                continue;
            }
            // Relative to ui/.levee, as elements.d.ts's imports are, so the listing holds wherever the app is checked out.
            var file = Relative(from, Path.GetFullPath(image.ItemSpec));
            entries.Add($"    {{ \"key\": {Quoted(key)}, \"file\": {Quoted(file)}, \"width\": {image.GetMetadata("Width")}, \"height\": {image.GetMetadata("Height")} }}");
        }
        LeveeWebImageSizes.Write(Json, "{\n  \"images\": [" + (entries.Count == 0 ? "" : "\n" + string.Join(",\n", entries) + "\n  ") + "]\n}\n");
        return true;
    }

    /// <summary>A path relative to a folder, by segment: a Uri would read a '#' or '%' in a file's name as its own.</summary>
    private static string Relative(string from, string to)
    {
        var a = from.Replace('\\', '/').TrimEnd('/').Split('/');
        var b = to.Replace('\\', '/').Split('/');
        var common = 0;
        while (common < a.Length && common < b.Length - 1 && string.Equals(a[common], b[common], StringComparison.Ordinal))
        {
            common++;
        }
        return string.Join("/", Enumerable.Repeat("..", a.Length - common).Concat(b.Skip(common)));
    }

    private static string Quoted(string text)
    {
        var quoted = new StringBuilder("\"");
        foreach (var c in text)
        {
            quoted.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                < ' ' => $"\\u{(int)c:x4}",
                _ => c.ToString(),
            });
        }
        return quoted.Append('"').ToString();
    }
}

public static class ImageSize
{
    /// <summary>The size a browser lays the image out at: a JPEG's EXIF rotation applied, as the build's variants are.</summary>
    public static (int Width, int Height)? Read(string path)
    {
        try
        {
            if (path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                return Svg(File.ReadAllText(path));
            }
            var head = new byte[Math.Min(new FileInfo(path).Length, 1 << 20)];
            using (var stream = File.OpenRead(path))
            {
                var read = 0;
                while (read < head.Length && stream.Read(head, read, head.Length - read) is var n and > 0)
                {
                    read += n;
                }
            }
            return Of(head);
        }
        catch (IOException)
        {
            return null;
        }
    }

    public static (int Width, int Height)? Of(byte[] b)
    {
        if (b.Length >= 24 && b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G')
        {
            return Positive(Big32(b, 16), Big32(b, 20));
        }
        if (b.Length >= 10 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F')
        {
            return Positive(b[6] | b[7] << 8, b[8] | b[9] << 8);
        }
        if (b.Length >= 30 && Ascii(b, 0, "RIFF") && Ascii(b, 8, "WEBP"))
        {
            return WebP(b);
        }
        if (b.Length >= 4 && b[0] == 0xFF && b[1] == 0xD8)
        {
            return Jpeg(b);
        }
        return null;
    }

    private static (int, int)? WebP(byte[] b)
    {
        if (Ascii(b, 12, "VP8 ") && b.Length >= 30)
        {
            return Positive((b[26] | b[27] << 8) & 0x3FFF, (b[28] | b[29] << 8) & 0x3FFF);
        }
        if (Ascii(b, 12, "VP8L") && b.Length >= 25)
        {
            var bits = b[21] | b[22] << 8 | b[23] << 16 | b[24] << 24;
            return Positive((bits & 0x3FFF) + 1, (bits >> 14 & 0x3FFF) + 1);
        }
        if (Ascii(b, 12, "VP8X") && b.Length >= 30)
        {
            return Positive((b[24] | b[25] << 8 | b[26] << 16) + 1, (b[27] | b[28] << 8 | b[29] << 16) + 1);
        }
        return null;
    }

    private static (int, int)? Jpeg(byte[] b)
    {
        var orientation = 1;
        var at = 2;
        while (at + 9 < b.Length)
        {
            if (b[at] != 0xFF)
            {
                return null;
            }
            var marker = b[at + 1];
            if (marker == 0xFF)
            {
                at++;
                continue;
            }
            var length = b[at + 2] << 8 | b[at + 3];
            if (marker == 0xE1 && Ascii(b, at + 4, "Exif"))
            {
                orientation = Orientation(b, at + 10, length - 8);
            }
            // SOF0-SOF15 but DHT (C4), JPG (C8) and DAC (CC).
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                var height = b[at + 5] << 8 | b[at + 6];
                var width = b[at + 7] << 8 | b[at + 8];
                return orientation >= 5 ? Positive(height, width) : Positive(width, height);
            }
            at += 2 + length;
        }
        return null;
    }

    /// <summary>EXIF's orientation tag (0x0112) in IFD0 of the TIFF block at <paramref name="tiff"/>; 1 where there's none.</summary>
    private static int Orientation(byte[] b, int tiff, int length)
    {
        if (tiff + 8 > b.Length || length < 8)
        {
            return 1;
        }
        var little = b[tiff] == 'I';
        int U16(int i) => little ? b[i] | b[i + 1] << 8 : b[i] << 8 | b[i + 1];
        int U32(int i) => little ? b[i] | b[i + 1] << 8 | b[i + 2] << 16 | b[i + 3] << 24 : b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3];
        var ifd = tiff + U32(tiff + 4);
        if (ifd + 2 > b.Length)
        {
            return 1;
        }
        var entries = U16(ifd);
        for (var e = 0; e < entries && ifd + 2 + e * 12 + 12 <= b.Length; e++)
        {
            var entry = ifd + 2 + e * 12;
            if (U16(entry) == 0x0112)
            {
                return U16(entry + 8);
            }
        }
        return 1;
    }

    private static readonly Regex SvgRoot = new(@"<svg\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Singleline);

    /// <summary>
    /// An SVG's size for <c>width</c> and <c>height</c>, whole and positive: its own lengths in px (or unitless), else its
    /// viewBox's ratio, the viewBox's own numbers where they're whole, else its larger side 300 (CSS's default width for a
    /// replaced element); one length given keeps the ratio. A percentage is no size of its own.
    /// </summary>
    public static (int Width, int Height)? Svg(string text)
    {
        if (SvgRoot.Match(text) is not { Success: true } root)
        {
            return null;
        }
        double? Length(string name) =>
            Regex.Match(root.Value, $@"\s{name}\s*=\s*[""']\s*([0-9]*\.?[0-9]+)\s*(px)?\s*[""']") is { Success: true } m
            && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;
        var width = Length("width");
        var height = Length("height");
        if (width is { } w0 && height is { } h0)
        {
            return Whole(w0, h0);
        }
        var box = Regex.Match(root.Value, @"\sviewBox\s*=\s*[""']\s*[-+0-9.eE]+[\s,]+[-+0-9.eE]+[\s,]+([0-9.eE+]+)[\s,]+([0-9.eE+]+)\s*[""']");
        if (!box.Success
            || !double.TryParse(box.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w)
            || !double.TryParse(box.Groups[2].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var h)
            || w <= 0 || h <= 0)
        {
            return null;
        }
        if (width is { } given)
        {
            return Whole(given, given * h / w);
        }
        if (height is { } tall)
        {
            return Whole(tall * w / h, tall);
        }
        if (w >= 1 && h >= 1 && w == Math.Floor(w) && h == Math.Floor(h))
        {
            return Whole(w, h);
        }
        return Ratio(w, h);
    }

    /// <summary>
    /// A fractional viewBox as whole numbers in its exact ratio (0.5 by 600 is 1 by 1200), scaled up whole until its larger
    /// side is 300; a ratio no small pair of whole numbers holds, its larger side 300 and the other rounded.
    /// </summary>
    private static (int, int)? Ratio(double w, double h)
    {
        for (var digits = 0; digits <= 6; digits++)
        {
            var scale = Math.Pow(10, digits);
            var a = Math.Round(w * scale);
            var b = Math.Round(h * scale);
            if (Math.Abs(a - w * scale) > 1e-6 || Math.Abs(b - h * scale) > 1e-6 || a < 1 || b < 1)
            {
                continue;
            }
            var divisor = Gcd((long)a, (long)b);
            var (x, y) = ((long)a / divisor, (long)b / divisor);
            if (Math.Max(x, y) > 10000)
            {
                break;
            }
            var times = Math.Max(1, (long)Math.Ceiling(300.0 / Math.Max(x, y)));
            return Positive(x * times, y * times);
        }
        return w >= h ? Whole(300, 300 * h / w) : Whole(300 * w / h, 300);
    }

    private static long Gcd(long a, long b) => b == 0 ? a : Gcd(b, a % b);

    private static (int, int)? Whole(double width, double height) =>
        Positive(Math.Max(1, (long)Math.Round(width)), Math.Max(1, (long)Math.Round(height)));

    private static (int, int)? Positive(long width, long height) =>
        width > 0 && height > 0 && width <= int.MaxValue && height <= int.MaxValue ? ((int)width, (int)height) : null;

    private static long Big32(byte[] b, int at) => (long)b[at] << 24 | (long)b[at + 1] << 16 | (long)b[at + 2] << 8 | b[at + 3];

    private static bool Ascii(byte[] b, int at, string text) =>
        at + text.Length <= b.Length && Enumerable.Range(0, text.Length).All(i => b[at + i] == text[i]);
}
