namespace Contentverse.Contracts.Storage;

public interface IObjectStorage
{
    ValueTask<Stream> OpenReadAsync(
        string objectKey,
        CancellationToken cancellationToken = default);

    ValueTask<string> SaveAsync(
        string objectKey,
        Stream content,
        string contentType,
        CancellationToken cancellationToken = default);
}
