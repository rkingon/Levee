// Each .editorconfig a build found through a symlinked path (macOS's /tmp), by its real path too: the compiler resolves a
// relative source from its working directory, which the OS names by its real path, and a config applies only to sources
// under its own directory, so the path MSBuild found it by alone would match none of them. Compiled by MSBuild's
// RoslynCodeTaskFactory from this file (Levee.targets), against netstandard2.0.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

public sealed class LeveeEditorConfigsByRealPath : Task
{
    // The OS's own limit on links followed in one path (Linux's and macOS's ELOOP).
    private const int MostLinks = 40;

    // FileSystemInfo.LinkTarget, which netstandard2.0 lacks and the runtime running MSBuild has; null on .NET Framework's MSBuild.
    private static readonly PropertyInfo? LinkTarget = typeof(FileSystemInfo).GetProperty("LinkTarget");

    /// <summary>The directory-scoped configs the build found (each named .editorconfig).</summary>
    [Required] public ITaskItem[] Configs { get; set; } = Array.Empty<ITaskItem>();

    /// <summary>Every config the compiler is already given, global ones too: a directory one already scopes gets no other.</summary>
    public ITaskItem[] Given { get; set; } = Array.Empty<ITaskItem>();

    /// <summary>Each config by its real path, where that isn't the path it was found by.</summary>
    [Output] public ITaskItem[] Real { get; set; } = Array.Empty<ITaskItem>();

    public override bool Execute()
    {
        if (LinkTarget is null)
        {
            return true;
        }
        // The compiler takes one directory-scoped config a directory, whatever its name.
        var scoped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var config in Given)
        {
            var path = Path.GetFullPath(config.ItemSpec);
            if (!Global(path))
            {
                scoped.Add(Path.GetDirectoryName(path)!);
            }
        }
        var real = new List<ITaskItem>();
        foreach (var config in Configs)
        {
            var path = Path.GetFullPath(config.ItemSpec);
            // A global config applies whatever a source's path, and under two spellings its keys would conflict and be unset.
            if (!Global(path) && Resolved(Path.GetDirectoryName(path)!) is { } directory && scoped.Add(directory))
            {
                real.Add(new TaskItem(Escaped(Path.Combine(directory, Path.GetFileName(path)))));
            }
        }
        Real = real.ToArray();
        return true;
    }

    /// <summary>
    /// The path as the OS resolves it, in order: each link followed where it's met, its target's own links and a <c>..</c>
    /// after one among them; null past <see cref="MostLinks"/>, where the OS stops too.
    /// </summary>
    private static string? Resolved(string path)
    {
        var rest = new List<string>(Parts(path));
        var at = Path.GetPathRoot(path)!;
        var links = 0;
        while (rest.Count > 0)
        {
            var part = rest[0];
            rest.RemoveAt(0);
            if (part == ".")
            {
                continue;
            }
            if (part == "..")
            {
                at = Path.GetDirectoryName(at) ?? at;
                continue;
            }
            var next = Path.Combine(at, part);
            if (LinkTarget!.GetValue(new DirectoryInfo(next)) is string link)
            {
                if (++links > MostLinks)
                {
                    return null;
                }
                rest.InsertRange(0, Parts(link));
                if (Path.IsPathRooted(link))
                {
                    at = Path.GetPathRoot(link)!;
                }
                continue;
            }
            at = next;
        }
        return at;
    }

    private static string[] Parts(string path) =>
        path.Substring((Path.GetPathRoot(path) ?? "").Length).Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);

    // As the compiler reads a config: global where it's named .globalconfig, or its top, before any section, sets is_global at
    // all (= or :).
    private static readonly Regex Property = new(@"^\s*([\w\.\-_]+)\s*[=:]");

    private static bool Global(string path)
    {
        if (Path.GetFileName(path).Equals(".globalconfig", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (!File.Exists(path))
        {
            return false;
        }
        foreach (var line in File.ReadLines(path))
        {
            var text = line.Trim();
            if (text.StartsWith("[", StringComparison.Ordinal))
            {
                return false;
            }
            if (Property.Match(text) is { Success: true } property && property.Groups[1].Value.Equals("is_global", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    // An item's spec is MSBuild-escaped: a path's own %, ; or * would otherwise be read as an escape, a list or a wildcard.
    private static string Escaped(string path)
    {
        var escaped = new StringBuilder(path.Length);
        foreach (var c in path)
        {
            if ("%*?@$();'".IndexOf(c) >= 0)
            {
                escaped.Append('%').Append(((int)c).ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            }
            else
            {
                escaped.Append(c);
            }
        }
        return escaped.ToString();
    }
}
