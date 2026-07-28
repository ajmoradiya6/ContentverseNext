using System.Globalization;
using System.Text;

namespace Contentverse.LegacyConfigurationImporter;

public static class JavaPropertiesParser
{
    public static IReadOnlyDictionary<string, string> Parse(IEnumerable<string> lines)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var logicalLine = new StringBuilder();

        foreach (var physicalLine in lines)
        {
            if (logicalLine.Length == 0 && IsCommentOrBlank(physicalLine)) continue;
            logicalLine.Append(logicalLine.Length == 0 ? physicalLine : physicalLine.TrimStart());
            if (HasContinuation(logicalLine))
            {
                logicalLine.Length--;
                continue;
            }
            ParseLogicalLine(logicalLine.ToString(), result);
            logicalLine.Clear();
        }
        if (logicalLine.Length > 0) ParseLogicalLine(logicalLine.ToString(), result);
        return result;
    }

    private static void ParseLogicalLine(string line, IDictionary<string, string> result)
    {
        var start = 0;
        while (start < line.Length && char.IsWhiteSpace(line[start])) start++;
        if (start == line.Length || line[start] is '#' or '!') return;

        var separator = FindSeparator(line, start);
        var keyEnd = separator.Index < 0 ? line.Length : separator.Index;
        var valueStart = separator.Index < 0 ? line.Length : separator.Index + (separator.Explicit ? 1 : 0);
        while (valueStart < line.Length && char.IsWhiteSpace(line[valueStart])) valueStart++;
        if (valueStart < line.Length && line[valueStart] is '=' or ':') valueStart++;
        while (valueStart < line.Length && char.IsWhiteSpace(line[valueStart])) valueStart++;

        var key = Unescape(line[start..keyEnd].TrimEnd());
        if (key.Length > 0) result[key] = Unescape(line[valueStart..]);
    }

    private static (int Index, bool Explicit) FindSeparator(string line, int start)
    {
        var escaped = false;
        for (var index = start; index < line.Length; index++)
        {
            var character = line[index];
            if (!escaped && character is '=' or ':') return (index, true);
            if (!escaped && char.IsWhiteSpace(character)) return (index, false);
            escaped = !escaped && character == '\\';
            if (character != '\\') escaped = false;
        }
        return (-1, false);
    }

    private static bool HasContinuation(StringBuilder line)
    {
        var slashCount = 0;
        for (var index = line.Length - 1; index >= 0 && line[index] == '\\'; index--) slashCount++;
        return slashCount % 2 == 1;
    }

    private static bool IsCommentOrBlank(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.Length == 0 || trimmed[0] is '#' or '!';
    }

    private static string Unescape(string value)
    {
        var output = new StringBuilder(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] != '\\' || index + 1 >= value.Length)
            {
                output.Append(value[index]);
                continue;
            }
            var escaped = value[++index];
            output.Append(escaped switch
            {
                't' => '\t', 'n' => '\n', 'r' => '\r', 'f' => '\f',
                'u' when index + 4 < value.Length => ParseUnicode(value, ref index),
                _ => escaped
            });
        }
        return output.ToString();
    }

    private static char ParseUnicode(string value, ref int index)
    {
        var code = value.Substring(index + 1, 4);
        if (!ushort.TryParse(code, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var character))
            throw new FormatException($"Invalid Java properties Unicode escape: \\u{code}");
        index += 4;
        return (char)character;
    }
}
