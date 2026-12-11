using System.Text;

namespace Contentverse.Capture.Agent;

internal static class BoundedLocalTextFile
{
    public static string Read(string path, int maximumBytes)
    {
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            16_384, FileOptions.SequentialScan);
        if (source.Length > maximumBytes)
            throw new InvalidDataException("The local capture-agent data file exceeds its size limit.");
        using var output = new MemoryStream(checked((int)source.Length));
        var buffer = new byte[Math.Min(maximumBytes, 16_383) + 1];
        while (true)
        {
            var remaining = maximumBytes - checked((int)output.Length);
            var readLength = remaining >= buffer.Length ? buffer.Length : remaining + 1;
            var read = source.Read(buffer, 0, readLength);
            if (read == 0) return Encoding.UTF8.GetString(output.GetBuffer(), 0, checked((int)output.Length));
            if (read > remaining)
                throw new InvalidDataException("The local capture-agent data file exceeds its size limit.");
            output.Write(buffer, 0, read);
        }
    }
}
