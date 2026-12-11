using ImageMagick;
using Syncfusion.PdfToImageConverter;

namespace Contentverse.Thumbnailing;

public sealed record DocumentAiRenderedPage(int PageNumber, byte[] Bytes, string MediaType);

public interface IDocumentAiPageRenderer
{
    IReadOnlyList<DocumentAiRenderedPage> RenderPdf(
        Stream source,
        int maximumPages,
        int maximumDimensionPixels = 2048);
    IReadOnlyList<DocumentAiRenderedPage> RenderPdfPages(
        Stream source,
        IReadOnlyList<int> pageNumbers,
        int maximumDimensionPixels = 2048);
}

public sealed class DocumentAiPageRenderer : IDocumentAiPageRenderer
{
    public IReadOnlyList<DocumentAiRenderedPage> RenderPdf(
        Stream source,
        int maximumPages,
        int maximumDimensionPixels = 2048)
    {
        if (maximumPages is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(maximumPages));
        if (maximumDimensionPixels is < 512 or > 4096) throw new ArgumentOutOfRangeException(nameof(maximumDimensionPixels));
        source.Position = 0;
        using var converter = new PdfToImageConverter();
        converter.Load(source);
        if (converter.PageCount > maximumPages)
            throw new DocumentAiPageLimitException(converter.PageCount, maximumPages);
        return Render(converter, Enumerable.Range(1, converter.PageCount).ToArray(), maximumDimensionPixels);
    }

    public IReadOnlyList<DocumentAiRenderedPage> RenderPdfPages(
        Stream source,
        IReadOnlyList<int> pageNumbers,
        int maximumDimensionPixels = 2048)
    {
        if (pageNumbers.Count is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(pageNumbers));
        if (maximumDimensionPixels is < 512 or > 4096) throw new ArgumentOutOfRangeException(nameof(maximumDimensionPixels));
        source.Position = 0;
        using var converter = new PdfToImageConverter();
        converter.Load(source);
        var selected = pageNumbers.Distinct().Order().ToArray();
        if (selected.Any(value => value < 1 || value > converter.PageCount))
            throw new DocumentAiPageSelectionException(converter.PageCount, selected);
        return Render(converter, selected, maximumDimensionPixels);
    }

    private static IReadOnlyList<DocumentAiRenderedPage> Render(
        PdfToImageConverter converter, IReadOnlyList<int> pageNumbers, int maximumDimensionPixels)
    {
        var result = new List<DocumentAiRenderedPage>(pageNumbers.Count);
        foreach (var pageNumber in pageNumbers)
        {
            var index = pageNumber - 1;
            using var rendered = converter.Convert(index, keepTransparency: false, isSkipAnnotations: false)
                ?? throw new InvalidDataException($"PDF page {index + 1} could not be rendered.");
            if (rendered.CanSeek) rendered.Position = 0;
            using var image = new MagickImage(rendered);
            image.AutoOrient();
            if (image.Width > maximumDimensionPixels || image.Height > maximumDimensionPixels)
                image.Resize(new MagickGeometry((uint)maximumDimensionPixels, (uint)maximumDimensionPixels)
                    { IgnoreAspectRatio = false, Greater = true });
            image.Format = MagickFormat.Jpeg;
            image.Quality = 82;
            result.Add(new DocumentAiRenderedPage(pageNumber, image.ToByteArray(), "image/jpeg"));
        }
        return result;
    }
}

public sealed class DocumentAiPageSelectionException(int pageCount, IReadOnlyList<int> requestedPages)
    : Exception($"The requested pages are outside the file's {pageCount}-page range.")
{
    public int PageCount { get; } = pageCount;
    public IReadOnlyList<int> RequestedPages { get; } = requestedPages;
}

public sealed class DocumentAiPageLimitException(int pageCount, int maximumPages)
    : Exception($"The file has {pageCount} pages; this request can process at most {maximumPages} pages.")
{
    public int PageCount { get; } = pageCount;
    public int MaximumPages { get; } = maximumPages;
}
