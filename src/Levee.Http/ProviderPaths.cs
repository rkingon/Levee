using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Levee.Http;

/// <summary>Where a vendor's body broke, as a log may say it.</summary>
internal static class ProviderPaths
{
    /// <summary>
    /// <paramref name="path"/> (System.Text.Json's, <c>$.prices['ada@example.com'][2]</c>) walked through
    /// <paramref name="record"/>'s contract: a member the record declares and an array's index are the record's own, so they
    /// stay; anything else (a dictionary's key, a name past where the contract can follow) is the vendor's data, masked.
    /// </summary>
    public static string Masked(string path, Type record, JsonSerializerOptions wire)
    {
        var masked = new StringBuilder("$");
        JsonTypeInfo? at = wire.GetTypeInfo(record);
        var i = path.StartsWith('$') ? 1 : 0;
        while (i < path.Length)
        {
            string? name = null;
            if (path[i] == '.')
            {
                var end = path.IndexOfAny(['.', '['], i + 1);
                end = end < 0 ? path.Length : end;
                name = path[(i + 1)..end];
                i = end;
            }
            else if (path[i] == '[' && i + 1 < path.Length && path[i + 1] == '\'')
            {
                // A quote inside the name is escaped (\'), so the name ends at the first quote that isn't.
                var close = i + 2;
                while (close < path.Length && path[close] != '\'')
                {
                    close += path[close] == '\\' ? 2 : 1;
                }
                if (close + 1 >= path.Length || path[close + 1] != ']')
                {
                    return masked.Append("[*]").ToString();
                }
                name = path[(i + 2)..close];
                i = close + 2;
            }
            else if (path[i] == '[')
            {
                var close = path.IndexOf(']', i);
                // An index is only digits; anything else between brackets is no index of the record's.
                if (close < 0 || close == i + 1 || path.AsSpan(i + 1, close - i - 1).ContainsAnyExceptInRange('0', '9'))
                {
                    return masked.Append("[*]").ToString();
                }
                masked.Append(path, i, close - i + 1);
                at = at is { Kind: JsonTypeInfoKind.Enumerable, ElementType: { } element } ? wire.GetTypeInfo(element) : null;
                i = close + 1;
                continue;
            }
            else
            {
                return masked.Append("[*]").ToString();
            }
            var member = at is { Kind: JsonTypeInfoKind.Object } ? at.Properties.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) : null;
            if (member is not null)
            {
                masked.Append('.').Append(member.Name);
                at = wire.GetTypeInfo(member.PropertyType);
            }
            else
            {
                masked.Append("[*]");
                at = at is { Kind: JsonTypeInfoKind.Dictionary, ElementType: { } value } ? wire.GetTypeInfo(value) : null;
            }
        }
        return masked.ToString();
    }
}
