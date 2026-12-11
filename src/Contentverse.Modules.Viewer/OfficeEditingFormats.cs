namespace Contentverse.Modules.Viewer;

// Only formats with a verified same-format export path may be edited inline.
public static class OfficeEditingFormats
{
    public static bool Supports(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() is
        ".doc" or ".docx" or ".dot" or ".dotx" or ".rtf" or ".xls" or ".xlsx" or ".csv";
}
