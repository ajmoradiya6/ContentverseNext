using System.Text;

namespace Contentverse.Api;

internal static class BoundedRequestBodyReader
{
    public static async ValueTask<byte[]?> ReadAsync(
        HttpRequest request,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (maximumBytes < 1) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        if (request.ContentLength is long declaredLength && declaredLength > maximumBytes) return null;

        using var output = new MemoryStream(
            request.ContentLength is > 0 and <= int.MaxValue
                ? checked((int)request.ContentLength.Value)
                : Math.Min(maximumBytes, 16_384));
        var buffer = new byte[Math.Min(maximumBytes, 16_383) + 1];
        while (true)
        {
            var remaining = maximumBytes - checked((int)output.Length);
            var readLength = remaining >= buffer.Length ? buffer.Length : remaining + 1;
            var read = await request.Body.ReadAsync(
                buffer.AsMemory(0, readLength), cancellationToken);
            if (read == 0) return output.ToArray();
            if (read > remaining) return null;
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }

    public static async ValueTask<string?> ReadUtf8Async(
        HttpRequest request,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        var bytes = await ReadAsync(request, maximumBytes, cancellationToken);
        if (bytes is null) return null;
        return Encoding.UTF8.GetString(bytes);
    }
}
