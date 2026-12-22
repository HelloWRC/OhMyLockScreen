// SPDX-License-Identifier: LGPL-3.0-only
// Adapted from ClassIsland PluginMarketService (upstream GPL-3.0, adapted with permission).
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace OhMyLockScreen.Core.Plugins.Market;

public sealed class PluginMarketClient(HttpClient http, string cacheDirectory, ILogger? logger = null)
{
    private const int IndexSizeLimit = 16 * 1024 * 1024;
    private const int ReadmeSizeLimit = 1024 * 1024;
    private const int PackageSizeLimit = 512 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static bool IsWebAddress(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
        && string.IsNullOrEmpty(uri.UserInfo) && !string.IsNullOrEmpty(uri.Host);

    public async Task<PluginMarketIndex> LoadAsync(IReadOnlyList<PluginSource> sources, bool refresh,
        IProgress<double>? progress = null, CancellationToken token = default)
    {
        var result = new PluginMarketIndex();
        var operation = refresh ? "刷新插件源" : "从缓存加载插件源";
        logger?.LogInformation("开始{Operation}，配置 {Count} 个源", operation, sources.Count);
        for (var i = 0; i < sources.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var source = sources[i];
            if (source == null || string.IsNullOrWhiteSpace(source.Url)) continue;
            if (!IsWebAddress(source.Url))
            {
                logger?.LogWarning("跳过第 {SourceIndex} 个插件源，地址无效", i + 1);
                result.Errors.Add($"第 {i + 1} 个插件源的地址无效。");
                continue;
            }

            var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source.Url)));
            var cache = Path.Combine(cacheDirectory, key + ".json");
            var sourceIndex = i + 1;
            var host = new Uri(source.Url).Host;
            if (refresh)
            {
                var stage = "下载索引";
                logger?.LogDebug("开始刷新插件源 {SourceIndex}（{SourceHost}）", sourceIndex, host);
                try
                {
                    var url = source.Url.Replace("{time}", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());
                    using var buffer = new MemoryStream();
                    await ReceiveAsync(new Uri(url), buffer, IndexSizeLimit, null, token).ConfigureAwait(false);
                    stage = "解压索引";
                    var data = await ExtractIndexAsync(buffer, token).ConfigureAwait(false);
                    stage = "解析索引";
                    if (TryMergeIndex(result, source, sourceIndex, data))
                    {
                        stage = "写入缓存";
                        await WriteCacheAsync(cache, data, token).ConfigureAwait(false);
                        logger?.LogDebug("插件源 {SourceIndex} 缓存已更新，{Size} 字节", sourceIndex, data.Length);
                    }
                }
                catch (Exception error) when (!token.IsCancellationRequested)
                {
                    logger?.LogWarning("插件源 {SourceIndex}（{SourceHost}）{Stage}失败，{Reason}",
                        sourceIndex, host, stage, FailureReason(error));
                    result.Errors.Add($"第 {sourceIndex} 个插件源加载失败。{error.Message}");
                }
            }

            if (!refresh || !result.Mirrors.ContainsKey(source))
            {
                try
                {
                    logger?.LogDebug("正在读取插件源 {SourceIndex}（{SourceHost}）的缓存", sourceIndex, host);
                    if (await ReadCacheAsync(result, source, sourceIndex, cache, token).ConfigureAwait(false) && refresh)
                    {
                        logger?.LogInformation("插件源 {SourceIndex} 已回退到上次可用缓存", sourceIndex);
                    }
                }
                catch (Exception error) when (!token.IsCancellationRequested)
                {
                    logger?.LogWarning("插件源 {SourceIndex} 缓存不可用，{Reason}", sourceIndex, FailureReason(error));
                    result.Errors.Add($"第 {sourceIndex} 个插件源的缓存不可用。");
                }
            }

            progress?.Report((i + 1.0) / sources.Count);
        }

        logger?.LogInformation("{Operation}完成，可用源 {SourceCount} 个，合并后 {PluginCount} 个插件，{ErrorCount} 条诊断",
            operation, result.Mirrors.Count, result.Plugins.Count, result.Errors.Count);
        return result;
    }

    private static async Task<byte[]> ExtractIndexAsync(MemoryStream buffer, CancellationToken token)
    {
        buffer.Position = 0;
        using var zip = new ZipArchive(buffer, ZipArchiveMode.Read, leaveOpen: true);
        var index = zip.GetEntry("index.v2.json");
        if (index is null || index.Length is <= 0 or > IndexSizeLimit)
        {
            throw new InvalidDataException("索引包缺少有效的 index.v2.json。");
        }

        await using var stream = index.Open();
        var data = new byte[index.Length];
        await stream.ReadExactlyAsync(data, token).ConfigureAwait(false);
        return data;
    }

    private async Task WriteCacheAsync(string cache, byte[] data, CancellationToken token)
    {
        Directory.CreateDirectory(cacheDirectory);
        var temp = cache + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, data, token).ConfigureAwait(false);
            File.Move(temp, cache, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private async Task<bool> ReadCacheAsync(PluginMarketIndex result, PluginSource source, int sourceIndex,
        string cache, CancellationToken token)
    {
        if (!File.Exists(cache))
        {
            logger?.LogDebug("插件源 {SourceIndex} 尚无缓存", sourceIndex);
            return false;
        }
        if (new FileInfo(cache).Length > IndexSizeLimit)
        {
            logger?.LogWarning("跳过插件源 {SourceIndex} 的超大缓存", sourceIndex);
            return false;
        }
        var bytes = await File.ReadAllBytesAsync(cache, token).ConfigureAwait(false);
        return TryMergeIndex(result, source, sourceIndex, bytes);
    }

    private bool TryMergeIndex(PluginMarketIndex index, PluginSource source, int sourceIndex, byte[] bytes)
    {
        var document = JsonSerializer.Deserialize<PluginIndexDocument>(
            bytes.AsSpan(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0), Options);
        if (document == null || document.Plugins.ValueKind != JsonValueKind.Array || document.DownloadMirrors == null)
        {
            throw new InvalidDataException("插件索引格式无效。");
        }

        var mirrors = document.DownloadMirrors;
        var root = mirrors.GetValueOrDefault(source.Mirror ?? "") ?? mirrors.Values.FirstOrDefault();
        logger?.LogDebug("插件源 {SourceIndex} 有 {MirrorCount} 个镜像，当前镜像主机 {MirrorHost}",
            sourceIndex, mirrors.Count, IsWebAddress(root) ? new Uri(root!).Host : "未使用");
        var entries = new List<MarketPlugin>();
        var invalidId = 0;
        var missingApi = 0;
        var incompatibleApi = 0;
        // 逐项反序列化，避免一个字段的类型错误使整个插件源无法加载。
        foreach (var (position, element) in document.Plugins.EnumerateArray().Index())
        {
            PluginIndexItem? item = null;
            var stage = "解析清单";
            try
            {
                item = element.Deserialize<PluginIndexItem>(Options);
                if (item?.Manifest == null) throw new InvalidDataException("缺少插件清单。");
                var manifest = item.Manifest;
                stage = "校验清单";
                manifest.ValidateMetadata();
                stage = "校验下载摘要";
                var checksum = string.IsNullOrWhiteSpace(item.DownloadSha256) ? item.DownloadMd5 : item.DownloadSha256;
                if (checksum == null || checksum.Length != (string.IsNullOrWhiteSpace(item.DownloadSha256) ? 32 : 64) ||
                    !checksum.All(char.IsAsciiHexDigit))
                {
                    throw new InvalidDataException("下载校验值无效。");
                }

                stage = "解析下载地址";
                var url = Resolve(item.DownloadUrl) ?? throw new InvalidDataException("下载地址或镜像无效。");
                var icon = Resolve(string.IsNullOrWhiteSpace(item.RealIconPath) ? manifest.Icon : item.RealIconPath);
                if (manifest.GetApiIncompatibilityReason() is { } reason)
                {
                    incompatibleApi++;
                    logger?.LogDebug("插件源 {SourceIndex} 的插件 {PluginId} 仅供浏览。{Reason}", sourceIndex, manifest.Id, reason);
                }
                entries.Add(new MarketPlugin(manifest, source, url, checksum, icon, Resolve(manifest.Readme),
                    item.DownloadCount, item.StarsCount));
            }
            catch (JsonException error)
            {
                if (string.Equals(error.Path, "$.Manifest.Id", StringComparison.OrdinalIgnoreCase)) invalidId++;
                logger?.LogDebug("插件源 {SourceIndex} 跳过第 {Position} 项，字段类型错误 {Field}",
                    sourceIndex, position + 1, error.Path);
                index.Errors.Add($"已跳过第 {position + 1} 个插件，字段 {error.Path} 的格式无效。");
            }
            catch (InvalidDataException error)
            {
                if (item?.Manifest is { } manifest)
                {
                    if (!PluginManifest.IsValidId(manifest.Id))
                    {
                        invalidId++;
                        stage = "插件 ID 无效";
                    }
                    else if (!Version.TryParse(manifest.ApiVersion, out _))
                    {
                        missingApi++;
                        stage = "API 版本缺失或无效";
                    }
                }
                logger?.LogDebug("插件源 {SourceIndex} 跳过第 {Position} 项，插件 {PluginId}，{Reason}",
                    sourceIndex, position + 1, PluginManifest.LogId(item?.Manifest?.Id), stage);
                index.Errors.Add($"{item?.Manifest?.Name ?? "未知插件"}：{error.Message}");
            }
        }

        var total = document.Plugins.GetArrayLength();
        var skipped = total - entries.Count;
        logger?.Log(skipped == 0 ? LogLevel.Information : LogLevel.Warning,
            "插件源 {SourceIndex}（{SourceHost}）共 {Total} 项，展示 {Visible} 项（API 兼容 {Compatible}，API 不兼容 {IncompatibleApi}）。" +
            "跳过 {Skipped} 项（ID 无效 {InvalidId}，API 版本缺失或无效 {MissingApi}，其他 {Other}）。宿主 API {HostApi}",
            sourceIndex, new Uri(source.Url).Host, total, entries.Count, entries.Count - incompatibleApi, incompatibleApi,
            skipped, invalidId, missingApi, skipped - invalidId - missingApi, PluginManifest.CurrentApiVersion);
        if (entries.Count == 0 && total != 0)
        {
            index.Errors.Add($"第 {sourceIndex} 个插件源的索引中没有有效的插件。");
            return false;
        }

        var before = index.Plugins.Count;
        index.Merge(source, mirrors, entries);
        var duplicates = entries.Count - (index.Plugins.Count - before);
        if (duplicates > 0)
        {
            logger?.LogDebug("插件源 {SourceIndex} 有 {DuplicateCount} 项 ID 重复，保留先出现的插件", sourceIndex, duplicates);
        }
        return true;

        Uri? Resolve(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || (path.Contains("{root}") && string.IsNullOrWhiteSpace(root)))
            {
                return null;
            }

            var address = path.Replace("{root}", root);
            return IsWebAddress(address) ? new Uri(address) : null;
        }
    }

    public async Task DownloadAsync(MarketPlugin plugin, Stream destination, IProgress<double>? progress = null,
        CancellationToken token = default)
    {
        plugin.Manifest.Validate();
        var id = PluginManifest.LogId(plugin.Manifest.Id);
        var stage = "下载";
        logger?.LogInformation("开始下载插件 {PluginId}，下载主机 {Host}", id, plugin.DownloadUrl.Host);
        try
        {
            destination.SetLength(0);
            destination.Position = 0;
            await ReceiveAsync(plugin.DownloadUrl, destination, PackageSizeLimit, progress, token).ConfigureAwait(false);
            stage = "校验下载摘要";
            await VerifyChecksumAsync(plugin, destination, token).ConfigureAwait(false);
            stage = "核对插件包清单";
            VerifyManifest(plugin, destination);
            logger?.LogInformation("插件 {PluginId} 下载完成，摘要和清单校验通过，{Size} 字节", id, destination.Length);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            logger?.LogDebug("已取消下载插件 {PluginId}", id);
            throw;
        }
        catch (Exception error)
        {
            logger?.LogError("插件 {PluginId} {Stage}失败，{Reason}", id, stage, FailureReason(error));
            throw;
        }
    }

    private static async Task VerifyChecksumAsync(MarketPlugin plugin, Stream destination, CancellationToken token)
    {
        destination.Position = 0;
        var actual = plugin.Checksum.Length == 64
            ? await SHA256.HashDataAsync(destination, token).ConfigureAwait(false)
            : await MD5.HashDataAsync(destination, token).ConfigureAwait(false);
        if (!Convert.ToHexString(actual).Equals(plugin.Checksum, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"{plugin.Manifest.Name} 的下载校验失败。");
        }
    }

    private static void VerifyManifest(MarketPlugin plugin, Stream destination)
    {
        destination.Position = 0;
        var manifest = PluginCatalog.InspectPackage(destination);
        if (manifest.Id != plugin.Manifest.Id || manifest.Version != plugin.Manifest.Version ||
            manifest.Name != plugin.Manifest.Name || manifest.Author != plugin.Manifest.Author ||
            manifest.ApiVersion != plugin.Manifest.ApiVersion || manifest.EntranceAssembly != plugin.Manifest.EntranceAssembly ||
            manifest.FutarinoAssemblyEntrance != plugin.Manifest.FutarinoAssemblyEntrance ||
            !manifest.Dependencies.Select(d => (d.Id, d.Version, d.IsRequired)).ToHashSet()
                .SetEquals(plugin.Manifest.Dependencies.Select(d => (d.Id, d.Version, d.IsRequired))))
        {
            throw new InvalidDataException($"{plugin.Manifest.Name} 的插件包与索引不符。");
        }

        destination.Position = 0;
    }

    public async Task<string> LoadReadmeAsync(Uri uri, CancellationToken token)
    {
        using var stream = new MemoryStream();
        try
        {
            await ReceiveAsync(uri, stream, ReadmeSizeLimit, null, token).ConfigureAwait(false);
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            logger?.LogWarning("读取插件说明失败，主机 {Host}，{Reason}", uri.Host, FailureReason(error));
            throw;
        }
        return Encoding.UTF8.GetString(stream.ToArray()).TrimStart('\uFEFF');
    }

    // HTTP 异常可能包含附带下载凭据的完整 URL。
    private static string FailureReason(Exception error) => error switch
    {
        HttpRequestException { StatusCode: { } status } => $"HTTP {(int)status}",
        HttpRequestException httpError => httpError.HttpRequestError.ToString(),
        OperationCanceledException => "请求超时",
        _ => error.GetType().Name
    };

    private async Task ReceiveAsync(Uri uri, Stream destination, int limit, IProgress<double>? progress,
        CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var length = response.Content.Headers.ContentLength;
        if (length > limit) throw new InvalidDataException("下载的文件过大。");

        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var buffer = new byte[81920];
        var total = 0;
        var percent = 0;
        int count;
        while ((count = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
        {
            total += count;
            if (total > limit) throw new InvalidDataException("下载的文件过大。");
            await destination.WriteAsync(buffer.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
            if (length is > 0 && 100L * total / length > percent)
            {
                percent = (int)(100L * total / length.Value);
                progress?.Report(percent / 100.0);
            }
        }

        progress?.Report(1);
    }
}
