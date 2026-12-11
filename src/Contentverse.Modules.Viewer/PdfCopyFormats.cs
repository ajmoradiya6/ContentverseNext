namespace Contentverse.Modules.Viewer;

public static class PdfCopyFormats
{
    public static bool Supports(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() is
        ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif" or ".webp" or ".ico" or ".svg" or ".ccit" or ".tif" or ".tiff" or ".msg" or ".eml";
}
