using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Contentverse.Modules.Capture;

/// <summary>Reads deliberately small, flat metadata sidecars produced by scanners and line-of-business systems.</summary>
public static class CaptureSidecarMetadata
{
    public const int MaximumBytes = 1024 * 1024;
    public const int MaximumFields = 100;
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".json", ".xml", ".csv" };

    public static bool IsSupportedFileName(string fileName) => Extensions.Contains(Path.GetExtension(fileName));

    public static bool IsGroupSidecarFileName(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        return IsSupportedFileName(fileName) &&
            (stem.Equals("metadata", StringComparison.OrdinalIgnoreCase) ||
             stem.Equals("index", StringComparison.OrdinalIgnoreCase));
    }

    public static async ValueTask<IReadOnlyDictionary<string, string?>> ReadFileAsync(
        string path, CancellationToken cancellationToken = default)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("Metadata sidecar was not found.", path);
        await using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            16_384, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (source.Length > MaximumBytes)
            throw new InvalidDataException($"Metadata sidecar '{info.Name}' exceeds the 1 MB limit.");
        using var output = new MemoryStream(checked((int)source.Length));
        var buffer = new byte[16_384];
        while (true)
        {
            var remaining = MaximumBytes - checked((int)output.Length);
            var readLength = remaining >= buffer.Length ? buffer.Length : remaining + 1;
            var read = await source.ReadAsync(buffer.AsMemory(0, readLength), cancellationToken);
            if (read == 0) break;
            if (read > remaining)
                throw new InvalidDataException($"Metadata sidecar '{info.Name}' exceeds the 1 MB limit.");
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        var text = Encoding.UTF8.GetString(output.GetBuffer(), 0, checked((int)output.Length));
        return Parse(info.Name, text);
    }

    public static IReadOnlyDictionary<string, string?> Parse(string fileName, string content)
    {
        if (Encoding.UTF8.GetByteCount(content) > MaximumBytes)
            throw new InvalidDataException($"Metadata sidecar '{fileName}' exceeds the 1 MB limit.");
        IReadOnlyDictionary<string, string?> values = Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".json" => ParseJson(content),
            ".xml" => ParseXml(content),
            ".csv" => ParseCsv(content),
            _ => throw new InvalidDataException($"Metadata sidecar '{fileName}' must be JSON, XML, or CSV.")
        };
        if (values.Count == 0) throw new InvalidDataException($"Metadata sidecar '{fileName}' contains no fields.");
        if (values.Count > MaximumFields) throw new InvalidDataException("Metadata sidecars cannot contain more than 100 fields.");
        var invalid = values.Keys.FirstOrDefault(key => string.IsNullOrWhiteSpace(key) || key.Length > 128 ||
            key.Any(char.IsControl) || key.IndexOfAny(['/', '\\', '\0']) >= 0);
        if (invalid is not null) throw new InvalidDataException($"Metadata sidecar field '{invalid}' is invalid.");
        return values;
    }

    public static IReadOnlyDictionary<string, string?> Merge(
        IEnumerable<IReadOnlyDictionary<string, string?>> sidecars)
    {
        var merged = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var sidecar in sidecars)
            foreach (var item in sidecar)
                if (!merged.TryAdd(item.Key, item.Value))
                    throw new InvalidDataException($"Metadata field '{item.Key}' is supplied by more than one sidecar.");
        return merged;
    }

    private static IReadOnlyDictionary<string, string?> ParseJson(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content, new JsonDocumentOptions
                { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 8 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("A JSON metadata sidecar must contain one object.");
            var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Undefined)
                    throw new InvalidDataException($"Metadata field '{property.Name}' must be a scalar or an array of scalar values.");
                if (property.Value.ValueKind == JsonValueKind.Array &&
                    property.Value.EnumerateArray().Any(value => value.ValueKind is JsonValueKind.Array or JsonValueKind.Object))
                    throw new InvalidDataException($"Metadata field '{property.Name}' contains a nested value.");
                if (!result.TryAdd(property.Name.Trim(), property.Value.GetRawText()))
                    throw new InvalidDataException($"Metadata field '{property.Name}' is duplicated.");
            }
            return result;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The JSON metadata sidecar is malformed.", exception);
        }
    }

    private static IReadOnlyDictionary<string, string?> ParseXml(string content)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(content), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaximumBytes
            });
            var root = XDocument.Load(reader, LoadOptions.None).Root
                ?? throw new InvalidDataException("The XML metadata sidecar has no root element.");
            var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var element in root.Elements())
            {
                if (element.HasElements || element.HasAttributes)
                    throw new InvalidDataException($"Metadata field '{element.Name.LocalName}' must contain plain text only.");
                var key = element.Name.LocalName.Trim();
                if (!result.TryAdd(key, JsonSerializer.Serialize(element.Value.Trim())))
                    throw new InvalidDataException($"Metadata field '{key}' is duplicated.");
            }
            return result;
        }
        catch (XmlException exception)
        {
            throw new InvalidDataException("The XML metadata sidecar is malformed.", exception);
        }
    }

    private static IReadOnlyDictionary<string, string?> ParseCsv(string content)
    {
        var rows = ReadCsvRows(content).Where(row => row.Any(value => value.Length > 0)).ToArray();
        if (rows.Length != 2) throw new InvalidDataException("A CSV metadata sidecar must contain one header row and one data row.");
        if (rows[0].Count != rows[1].Count) throw new InvalidDataException("CSV metadata headers and values do not have the same column count.");
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < rows[0].Count; index++)
        {
            var key = rows[0][index].Trim();
            if (!result.TryAdd(key, JsonSerializer.Serialize(rows[1][index].Trim())))
                throw new InvalidDataException($"Metadata field '{key}' is duplicated.");
        }
        return result;
    }

    private static IReadOnlyList<IReadOnlyList<string>> ReadCsvRows(string content)
    {
        var rows = new List<IReadOnlyList<string>>();
        var row = new List<string>();
        var value = new StringBuilder();
        var quoted = false;
        for (var index = 0; index < content.Length; index++)
        {
            var character = content[index];
            if (quoted)
            {
                if (character == '"' && index + 1 < content.Length && content[index + 1] == '"')
                { value.Append('"'); index++; }
                else if (character == '"') quoted = false;
                else value.Append(character);
            }
            else if (character == '"' && value.Length == 0) quoted = true;
            else if (character == ',') { row.Add(value.ToString()); value.Clear(); }
            else if (character is '\r' or '\n')
            {
                if (character == '\r' && index + 1 < content.Length && content[index + 1] == '\n') index++;
                row.Add(value.ToString()); value.Clear(); rows.Add(row); row = [];
            }
            else value.Append(character);
        }
        if (quoted) throw new InvalidDataException("The CSV metadata sidecar contains an unterminated quoted value.");
        if (value.Length > 0 || row.Count > 0) { row.Add(value.ToString()); rows.Add(row); }
        return rows;
    }
}
