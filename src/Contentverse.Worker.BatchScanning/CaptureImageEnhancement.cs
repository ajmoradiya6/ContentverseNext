using Contentverse.Modules.Capture;
using ImageMagick;
using ZXing;
using ZXing.Common;

namespace Contentverse.Worker.BatchScanning;

public sealed record CaptureImagePreparationResult(bool IsBlank, string? SeparatorBarcode);

public static class CaptureImageEnhancement
{
    private static readonly BarcodeReaderGeneric SeparatorReader = new()
    {
        AutoRotate = true,
        Options = new DecodingOptions
        {
            TryHarder = true,
            TryInverted = true,
            PossibleFormats =
            [
                BarcodeFormat.QR_CODE,
                BarcodeFormat.CODE_128,
                BarcodeFormat.DATA_MATRIX,
                BarcodeFormat.PDF_417
            ]
        }
    };

    public static CaptureImagePreparationResult Prepare(
        string path,
        string mediaType,
        int rotationDegrees,
        CaptureImageProcessingSettings settings)
    {
        if (mediaType.Equals("image/tiff", StringComparison.OrdinalIgnoreCase))
        {
            using var frames = new MagickImageCollection(path);
            var blank = true;
            string? separator = null;
            foreach (var frame in frames)
            {
                if (rotationDegrees != 0) frame.Rotate(rotationDegrees);
                blank &= IsBlank(frame, settings.BlankPageInkThresholdPercent);
                separator ??= settings.BarcodeSeparators ? ReadSeparatorBarcode(frame) : null;
                ApplyEnhancements(frame, settings);
            }
            frames.Write(path);
            return new(blank, separator);
        }

        using var image = new MagickImage(path);
        if (rotationDegrees != 0) image.Rotate(rotationDegrees);
        var isBlank = IsBlank(image, settings.BlankPageInkThresholdPercent);
        var barcode = settings.BarcodeSeparators ? ReadSeparatorBarcode(image) : null;
        ApplyEnhancements(image, settings);
        image.Write(path);
        return new(isBlank, barcode);
    }

    public static bool IsBlank(string path, decimal maximumInkPercent)
    {
        using var image = new MagickImage(path);
        return IsBlank(image, maximumInkPercent);
    }

    private static bool IsBlank(IMagickImage<ushort> source, decimal maximumInkPercent)
    {
        using var sample = source.Clone();
        sample.ColorSpace = ColorSpace.Gray;
        sample.BackgroundColor = MagickColors.White;
        sample.Alpha(AlphaOption.Remove);
        sample.Resize(new MagickGeometry(256, 256) { Greater = true });
        var pixels = sample.GetPixelsUnsafe().ToByteArray(PixelMapping.RGB) ?? [];
        var darkSamples = 0L;
        var sampleCount = pixels.LongLength / 3;
        for (var index = 0; index + 2 < pixels.Length; index += 3)
        {
            var luminance = (pixels[index] + pixels[index + 1] + pixels[index + 2]) / 3;
            if (luminance < 224) darkSamples++;
        }
        var inkPercent = sampleCount == 0 ? 100m : darkSamples * 100m / sampleCount;
        return inkPercent <= maximumInkPercent;
    }

    private static string? ReadSeparatorBarcode(IMagickImage<ushort> source)
    {
        using var sample = source.Clone();
        sample.BackgroundColor = MagickColors.White;
        sample.Alpha(AlphaOption.Remove);
        if (sample.Width > 1800 || sample.Height > 1800)
            sample.Resize(new MagickGeometry(1800, 1800) { Greater = true });
        var pixels = sample.GetPixelsUnsafe().ToByteArray(PixelMapping.RGBA) ?? [];
        var luminance = new RGBLuminanceSource(pixels, (int)sample.Width, (int)sample.Height,
            RGBLuminanceSource.BitmapFormat.RGBA32);
        var result = SeparatorReader.Decode(luminance);
        return result is not null && result.Text.Contains(CaptureBatchSplitter.SeparatorToken,
            StringComparison.OrdinalIgnoreCase) ? result.Text : null;
    }

    private static void ApplyEnhancements(
        IMagickImage<ushort> image,
        CaptureImageProcessingSettings settings)
    {
        image.BackgroundColor = MagickColors.White;
        if (settings.AutoDeskew) image.Deskew(new Percentage(40));
        if (settings.Despeckle) image.Despeckle();
        if (settings.AutoContrast) image.ContrastStretch(new Percentage(1), new Percentage(1));
        if (settings.AutoCrop)
        {
            image.ColorFuzz = new Percentage(8);
            image.Trim();
        }
    }
}
