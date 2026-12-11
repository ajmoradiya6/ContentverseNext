using System.Text;

namespace Contentverse.Modules.Configuration;

public static class ExternalHttpContentReader
{
    public const int MetadataBodyLimitBytes = 262_144;
    public const int OAuthBodyLimitBytes = 262_144;
    public const int ReferenceBodyLimitBytes = 4_194_304;

    public static async ValueTask<string?> ReadAsStringAsync(
        HttpContent content,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        var bytes = await ReadAsByteArrayAsync(content, maximumBytes, cancellationToken);
        if (bytes is null) return null;
        var encoding = ResolveEncoding(content.Headers.ContentType?.CharSet);
        if (encoding is null) return null;
        using var buffer = new MemoryStream(bytes, writable: false);
        using var reader = new StreamReader(buffer, encoding,
            detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    public static async ValueTask<byte[]?> ReadAsByteArrayAsync(
        HttpContent content,
        long maximumBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumBytes);
        if (maximumBytes > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        if (content.Headers.ContentLength is long declaredLength && declaredLength > maximumBytes)
            return null;

        await using var source = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream(
            content.Headers.ContentLength is long length && length <= maximumBytes
                ? (int)length
                : (int)Math.Min(maximumBytes, 16_384));
        var chunk = new byte[(int)Math.Min(maximumBytes, 16_384)];
        while (true)
        {
            var read = await source.ReadAsync(chunk, cancellationToken);
            if (read == 0) break;
            if (buffer.Length + read > maximumBytes) return null;
            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }
        return buffer.ToArray();
    }

    private static Encoding? ResolveEncoding(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset)) return Encoding.UTF8;
        try
        {
            return Encoding.GetEncoding(charset.Trim().Trim('"'));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
