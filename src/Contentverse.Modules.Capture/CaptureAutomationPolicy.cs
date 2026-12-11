using System.Globalization;
using System.Text;

namespace Contentverse.Modules.Capture;

public static class CaptureAutomationPolicy
{
    public static bool RequiresReview(decimal confidence, decimal threshold, bool reviewApproved) =>
        !reviewApproved && confidence < threshold;

    public static IReadOnlyList<decimal> ParseTesseractWordConfidences(string tsv)
    {
        var result = new List<decimal>();
        using var reader = new StringReader(tsv);
        _ = reader.ReadLine();
        while (reader.ReadLine() is { } line)
        {
            var columns = line.Split('\t');
            if (columns.Length < 12 || string.IsNullOrWhiteSpace(columns[11])) continue;
            if (decimal.TryParse(columns[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var confidence) &&
                confidence >= 0)
                result.Add(decimal.Clamp(confidence / 100m, 0m, 1m));
        }
        return result;
    }

    public static CaptureOcrPageResult ParseTesseractPageResult(int ordinal, string tsv)
    {
        var confidences = ParseTesseractWordConfidences(tsv);
        var text = new StringBuilder();
        string? previousLine = null;
        using var reader = new StringReader(tsv);
        _ = reader.ReadLine();
        while (reader.ReadLine() is { } row)
        {
            var columns = row.Split('\t');
            if (columns.Length < 12 || string.IsNullOrWhiteSpace(columns[11])) continue;
            var lineKey = string.Join(':', columns[1], columns[2], columns[3], columns[4]);
            if (previousLine is not null && !string.Equals(previousLine, lineKey, StringComparison.Ordinal))
                text.Append('\n');
            else if (text.Length > 0)
                text.Append(' ');
            text.Append(columns[11].Trim());
            previousLine = lineKey;
        }
        var confidence = confidences.Count == 0
            ? 0m
            : decimal.Round(confidences.Average(), 4, MidpointRounding.AwayFromZero);
        return new(ordinal, text.ToString(), confidence);
    }
}
