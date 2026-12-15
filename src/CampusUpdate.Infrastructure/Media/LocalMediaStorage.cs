using Microsoft.Extensions.Options;

namespace CampusUpdate.Infrastructure.Media;

/// <summary>Development-only filesystem storage. It is selected explicitly by Storage:Provider=Local.</summary>
public sealed class LocalMediaStorage(IOptions<LocalStorageOptions> options) : IMediaStorage
{
    private string Root => Path.GetFullPath(options.Value.LocalPath);

    public async Task<StoredMedia> UploadAsync(Stream content, string objectKey, string contentType, long sizeBytes, CancellationToken cancellationToken)
    {
        var path = Resolve(objectKey);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        await content.CopyToAsync(output, cancellationToken);
        return new StoredMedia(objectKey, contentType, sizeBytes);
    }

    public Task<string> CreateDownloadUrlAsync(string objectKey, TimeSpan lifetime, CancellationToken cancellationToken) =>
        Task.FromResult($"/api/v1/media/local?key={Uri.EscapeDataString(objectKey)}");

    public Task DeleteAsync(string objectKey, CancellationToken cancellationToken)
    {
        var path = Resolve(objectKey);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    public string ResolveForRead(string objectKey) => Resolve(objectKey);

    private string Resolve(string objectKey)
    {
        var relative = objectKey.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        var root = Path.GetFullPath(Root + Path.DirectorySeparatorChar);
        var path = Path.GetFullPath(Path.Combine(root, relative));
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Invalid media object key.");
        return path;
    }
}
