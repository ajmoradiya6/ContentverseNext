using System.Text;

namespace Contentverse.Worker.BatchScanning;

internal static class BoundedProcessOutput
{
    public static async Task<string> ReadUtf8Async(
        Stream source,
        int maximumBytes,
        string operation,
        Action onOverflow,
        CancellationToken cancellationToken)
    {
        if (maximumBytes < 1) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        using var output = new MemoryStream(Math.Min(maximumBytes, 16_384));
        var buffer = new byte[Math.Min(maximumBytes, 16_383) + 1];
        while (true)
        {
            var remaining = maximumBytes - checked((int)output.Length);
            var readLength = remaining >= buffer.Length ? buffer.Length : remaining + 1;
            var read = await source.ReadAsync(buffer.AsMemory(0, readLength), cancellationToken);
            if (read == 0) return Encoding.UTF8.GetString(output.GetBuffer(), 0, checked((int)output.Length));
            if (read > remaining)
            {
                onOverflow();
                throw new InvalidDataException($"{operation} output exceeded the configured size limit.");
            }
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }
}
