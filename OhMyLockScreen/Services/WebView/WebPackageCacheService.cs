using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;

namespace OhMyLockScreen.Services.WebView;

public sealed record ExtractedWebResource(string FilePath, string ContentType, long FileLength);

/// <summary>管理本地 ZIP 网页包的元数据缓存与按需 SHA-512 临时文件解压缓存。</summary>
public sealed class WebPackageCacheService
{
    internal const string TemporaryExtractionPrefix = ".extract-";
    private const long MaxSingleEntryBytes = 256L * 1024 * 1024;

    private static readonly IReadOnlyDictionary<string, string> MimeTypes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".html"] = "text/html; charset=utf-8",
            [".htm"] = "text/html; charset=utf-8",
            [".css"] = "text/css; charset=utf-8",
            [".js"] = "text/javascript; charset=utf-8",
            [".mjs"] = "text/javascript; charset=utf-8",
            [".cjs"] = "text/javascript; charset=utf-8",
            [".json"] = "application/json; charset=utf-8",
            [".map"] = "application/json; charset=utf-8",
            [".xml"] = "application/xml; charset=utf-8",
            [".txt"] = "text/plain; charset=utf-8",
            [".csv"] = "text/csv; charset=utf-8",
            [".glsl"] = "text/plain; charset=utf-8",
            [".vert"] = "text/plain; charset=utf-8",
            [".frag"] = "text/plain; charset=utf-8",
            [".svg"] = "image/svg+xml",
            [".png"] = "image/png",
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".gif"] = "image/gif",
            [".webp"] = "image/webp",
            [".bmp"] = "image/bmp",
            [".ico"] = "image/x-icon",
            [".avif"] = "image/avif",
            [".woff"] = "font/woff",
            [".woff2"] = "font/woff2",
            [".ttf"] = "font/ttf",
            [".otf"] = "font/otf",
            [".eot"] = "application/vnd.ms-fontobject",
            [".wasm"] = "application/wasm",
            [".mp3"] = "audio/mpeg",
            [".wav"] = "audio/wav",
            [".ogg"] = "audio/ogg",
            [".flac"] = "audio/flac",
            [".m4a"] = "audio/mp4",
            [".aac"] = "audio/aac",
            [".mp4"] = "video/mp4",
            [".webm"] = "video/webm",
            [".ogv"] = "video/ogg",
            [".pdf"] = "application/pdf"
        };

    private readonly string _cacheDirectory;
    private readonly ConcurrentDictionary<string, WebPackageInspectionResult> _inspections = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<(string ZipBlobId, string EntryFullName), string> _extractedFiles = new();
    private readonly ConcurrentDictionary<(string ZipBlobId, string EntryFullName), SemaphoreSlim> _extractionGates = new();

    public WebPackageCacheService(string cacheDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);
        _cacheDirectory = Path.GetFullPath(cacheDirectory);
    }

    public string CacheDirectory => _cacheDirectory;

    public WebPackageInspectionResult GetOrInspect(string zipFilePath, string zipBlobId)
    {
        var key = NormalizeBlobKey(zipBlobId, zipFilePath);
        return _inspections.GetOrAdd(key, _ => WebPackageArchiveInspector.InspectFile(zipFilePath));
    }

    public async Task<ExtractedWebResource?> EnsureExtractedAsync(
        string zipFilePath,
        string zipBlobId,
        string requestRelativePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inspection = GetOrInspect(zipFilePath, zipBlobId);
        if (!inspection.TryResolveEntry(requestRelativePath, out var entryFullName, out var normalizedPath))
        {
            return null;
        }

        var blobKey = NormalizeBlobKey(zipBlobId, zipFilePath);
        var cacheKey = (blobKey, entryFullName);
        var contentType = GetContentType(normalizedPath);

        if (TryGetCachedResource(cacheKey, contentType, out var cached))
        {
            return cached;
        }

        var gate = _extractionGates.GetOrAdd(cacheKey, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (TryGetCachedResource(cacheKey, contentType, out cached))
            {
                return cached;
            }

            var extractedPath = await ExtractEntryBySha512Async(zipFilePath, entryFullName, cancellationToken).ConfigureAwait(false);
            if (extractedPath == null)
            {
                return null;
            }

            _extractedFiles[cacheKey] = extractedPath;
            var fileLength = new FileInfo(ToLongPathIfNeeded(extractedPath)).Length;
            return new ExtractedWebResource(extractedPath, contentType, fileLength);
        }
        finally
        {
            gate.Release();
        }
    }

    public static string GetContentType(string path)
    {
        var extension = Path.GetExtension(path);
        return !string.IsNullOrEmpty(extension) && MimeTypes.TryGetValue(extension, out var mime)
            ? mime
            : "application/octet-stream";
    }

    public static bool TryParseByteRange(string? rangeHeader, long fileLength, out long start, out long end)
    {
        start = 0;
        end = fileLength - 1;
        if (fileLength <= 0 || string.IsNullOrWhiteSpace(rangeHeader))
        {
            return false;
        }

        var trimmed = rangeHeader.Trim();
        if (!trimmed.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var spec = trimmed["bytes=".Length..].Trim();
        // 仅处理单个字节区间；多区间回退为 200 完整响应。
        if (spec.Contains(','))
        {
            return false;
        }

        var dash = spec.IndexOf('-');
        if (dash < 0)
        {
            return false;
        }

        var startText = spec[..dash].Trim();
        var endText = spec[(dash + 1)..].Trim();

        if (startText.Length == 0)
        {
            if (!long.TryParse(endText, out var suffixLength) || suffixLength <= 0)
            {
                return false;
            }

            start = Math.Max(0, fileLength - suffixLength);
            end = fileLength - 1;
            return true;
        }

        if (!long.TryParse(startText, out var parsedStart) || parsedStart < 0 || parsedStart >= fileLength)
        {
            return false;
        }

        if (endText.Length == 0)
        {
            start = parsedStart;
            end = fileLength - 1;
            return true;
        }

        if (!long.TryParse(endText, out var parsedEnd) || parsedEnd < parsedStart)
        {
            return false;
        }

        start = parsedStart;
        end = Math.Min(parsedEnd, fileLength - 1);
        return true;
    }

    private bool TryGetCachedResource(
        (string ZipBlobId, string EntryFullName) cacheKey,
        string contentType,
        out ExtractedWebResource resource)
    {
        resource = null!;
        if (!_extractedFiles.TryGetValue(cacheKey, out var cachedPath))
        {
            return false;
        }

        var longPath = ToLongPathIfNeeded(cachedPath);
        if (!File.Exists(longPath))
        {
            _extractedFiles.TryRemove(cacheKey, out _);
            return false;
        }

        try
        {
            EnsureNotLink(longPath);
            var info = new FileInfo(longPath);
            resource = new ExtractedWebResource(cachedPath, contentType, info.Length);
            return true;
        }
        catch (IOException)
        {
            _extractedFiles.TryRemove(cacheKey, out _);
            return false;
        }
    }

    private async Task<string?> ExtractEntryBySha512Async(
        string zipFilePath,
        string entryFullName,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_cacheDirectory);
        EnsureNotLink(_cacheDirectory);

        string? tempPath = null;
        try
        {
            await using var archiveStream = new FileStream(
                zipFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.Asynchronous | FileOptions.RandomAccess);
            using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read, leaveOpen: false);
            var entry = archive.GetEntry(entryFullName);
            if (entry == null)
            {
                return null;
            }

            tempPath = Path.Combine(_cacheDirectory, $"{TemporaryExtractionPrefix}{Guid.NewGuid():N}.tmp");
            string sha512Hex;
            using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA512))
            await using (var entryStream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false))
            await using (var tempStream = new FileStream(
                ToLongPathIfNeeded(tempPath),
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                FileOptions.Asynchronous))
            {
                var buffer = new byte[81920];
                long totalWritten = 0;
                int read;
                while ((read = await entryStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    totalWritten += read;
                    if (totalWritten > MaxSingleEntryBytes)
                    {
                        throw new InvalidDataException($"本地网页包中的文件体积超出限制：{entryFullName}");
                    }

                    hasher.AppendData(buffer, 0, read);
                    await tempStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }

                await tempStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                sha512Hex = Convert.ToHexStringLower(hasher.GetHashAndReset());
            }

            var targetPath = Path.Combine(_cacheDirectory, sha512Hex);
            var longTargetPath = ToLongPathIfNeeded(targetPath);
            var longTempPath = ToLongPathIfNeeded(tempPath);

            try
            {
                File.Move(longTempPath, longTargetPath);
                tempPath = null;
            }
            catch (IOException) when (File.Exists(longTargetPath))
            {
                // 同内容文件已被其他请求或进程发布，直接复用。
                EnsureNotLink(longTargetPath);
            }

            return targetPath;
        }
        finally
        {
            if (tempPath != null)
            {
                var longTempPath = ToLongPathIfNeeded(tempPath);
                if (File.Exists(longTempPath))
                {
                    try
                    {
                        File.Delete(longTempPath);
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }
        }
    }

    private static string NormalizeBlobKey(string zipBlobId, string zipFilePath) =>
        string.IsNullOrWhiteSpace(zipBlobId)
            ? zipFilePath
            : zipBlobId.Trim().ToLowerInvariant();

    internal static string ToLongPathIfNeeded(string path)
    {
        if (OperatingSystem.IsWindows() && path.Length >= 248 && !path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return path.StartsWith(@"\\", StringComparison.Ordinal)
                ? @"\\?\UNC\" + path[2..]
                : @"\\?\" + path;
        }

        return path;
    }

    private static void EnsureNotLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("缓存路径不能包含链接。");
            }
        }
        catch (FileNotFoundException)
        {
        }
        catch (DirectoryNotFoundException)
        {
        }
    }
}
