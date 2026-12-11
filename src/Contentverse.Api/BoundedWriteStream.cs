namespace Contentverse.Api;

internal sealed class BoundedWriteStream(Stream destination, long maximumBytes, bool leaveOpen = false) : Stream
{
    private long _written;

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => destination.CanWrite;
    public override long Length => _written;
    public override long Position
    {
        get => _written;
        set => throw new NotSupportedException();
    }

    public override void Flush() => destination.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => destination.FlushAsync(cancellationToken);
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count)
    {
        EnsureCapacity(count);
        destination.Write(buffer, offset, count);
        _written += count;
    }

    public override async Task WriteAsync(
        byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        EnsureCapacity(count);
        await destination.WriteAsync(buffer.AsMemory(offset, count), cancellationToken);
        _written += count;
    }

    public override async ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        EnsureCapacity(buffer.Length);
        await destination.WriteAsync(buffer, cancellationToken);
        _written += buffer.Length;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !leaveOpen) destination.Dispose();
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (!leaveOpen) await destination.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    private void EnsureCapacity(int count)
    {
        if (maximumBytes < 1) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        if (count < 0 || _written > maximumBytes - count)
            throw new InvalidDataException("Stream content exceeded the configured size limit.");
    }
}
