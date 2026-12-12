namespace OhMyLockScreen.Shared.Abstractions.Services.Scene;

public interface ISceneBlobStorageService
{
    Uri? GetBlobUri(Guid sceneId, string? blobId);

    Uri? GetPreviewImageUri(Guid sceneId, string? customBlobId) => GetBlobUri(sceneId, customBlobId);

    string? GetBlobFilePath(Guid sceneId, string? blobId) => null;

    Task<string> ImportAsync(Guid sceneId, Stream source, CancellationToken cancellationToken = default);
}
