using System.Text;

namespace Aquitera.GameBooster.Games;

/// <summary>A node of Valve's text KeyValues format (libraryfolders.vdf, appmanifest_*.acf).</summary>
public sealed class VdfObject
{
    public Dictionary<string, object> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? GetString(string key) => Values.TryGetValue(key, out var v) ? v as string : null;
    public VdfObject? GetObject(string key) => Values.TryGetValue(key, out var v) ? v as VdfObject : null;
}

public static class VdfParser
{
    public static VdfObject Parse(string text)
    {
        var root = new VdfObject();
        var i = 0;
        ParseInto(root, text, ref i, topLevel: true);
        return root;
    }

    private static void ParseInto(VdfObject obj, string t, ref int i, bool topLevel)
    {
        while (true)
        {
            SkipTrivia(t, ref i);
            if (i >= t.Length)
            {
                if (!topLevel) throw new FormatException("Unexpected end of VDF: missing '}'");
                return;
            }
            if (t[i] == '}')
            {
                if (topLevel) throw new FormatException($"Unexpected '}}' at position {i}");
                i++;
                return;
            }

            var key = ReadToken(t, ref i);
            SkipTrivia(t, ref i);
            if (i >= t.Length) throw new FormatException($"Key '{key}' has no value");

            if (t[i] == '{')
            {
                i++;
                var child = new VdfObject();
                ParseInto(child, t, ref i, topLevel: false);
                obj.Values[key] = child;
            }
            else
            {
                obj.Values[key] = ReadToken(t, ref i);
            }
        }
    }

    private static void SkipTrivia(string t, ref int i)
    {
        while (i < t.Length)
        {
            if (char.IsWhiteSpace(t[i])) { i++; continue; }
            if (t[i] == '/' && i + 1 < t.Length && t[i + 1] == '/')
            {
                while (i < t.Length && t[i] != '\n') i++;
                continue;
            }
            break;
        }
    }

    private static string ReadToken(string t, ref int i)
    {
        var sb = new StringBuilder();
        if (t[i] == '"')
        {
            i++;
            while (i < t.Length && t[i] != '"')
            {
                if (t[i] == '\\' && i + 1 < t.Length)
                {
                    i++;
                    sb.Append(t[i] switch { 'n' => '\n', 't' => '\t', var c => c });
                }
                else sb.Append(t[i]);
                i++;
            }
            if (i >= t.Length) throw new FormatException("Unterminated string in VDF");
            i++; // closing quote
            return sb.ToString();
        }

        while (i < t.Length && !char.IsWhiteSpace(t[i]) && t[i] != '{' && t[i] != '}' && t[i] != '"')
            sb.Append(t[i++]);
        if (sb.Length == 0) throw new FormatException($"Unexpected character '{t[i]}' at position {i}");
        return sb.ToString();
    }
}
