using System.Text;
using System.Text.Json;

namespace Levee.Cli;

/// <summary>
/// What was connected to and what was taken of it, kept beside the client (<c>&lt;Platform&gt;.connection.json</c>, committed), so
/// <c>connect &lt;Platform&gt;</c> alone asks the same again and no filter is dropped by running it without one.
/// </summary>
/// <param name="Url">Where the platform serves its operations, ending in <c>/</c>.</param>
/// <param name="TokenUrl">Where its client's credentials are exchanged for a token.</param>
/// <param name="Catalog">The catalog file it's written from in place of asking, relative to this file, its separators <c>/</c>; null asks.</param>
/// <param name="Access">The access words taken; none is every one the client was granted.</param>
/// <param name="Operations">The operations taken, by name; none is every one.</param>
/// <param name="LeftOut">The namespace left out of the types' names, fixed when first connected, so a later catalog renames none.</param>
internal sealed record Connection(Uri Url, Uri TokenUrl, string? Catalog,
    IReadOnlyList<string> Access, IReadOnlyList<string> Operations, string LeftOut)
{
    private static readonly JsonSerializerOptions Options = new(LeveeJson.Options) { WriteIndented = true, NewLine = "\n" };

    public string Serialize() => JsonSerializer.Serialize(this, Options) + "\n";

    public static Connection? Read(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<Connection>(File.ReadAllText(path, Encoding.UTF8), Options) is { } read
                && Https(read.Url) && Https(read.TokenUrl) ? read : throw new JsonException("its addresses are https");
        }
        catch (JsonException e)
        {
            throw new CliException($"{path} isn't a connection dotnet levee connect writes ({e.Message}). Fix: restore it, or delete it and connect again with --url.");
        }
    }

    public static bool Https(Uri url) => url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttps && url.UserInfo.Length == 0;
}
