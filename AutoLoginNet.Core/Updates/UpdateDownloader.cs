using AutoLoginNet.Diagnostics;
using System.Security.Cryptography;

namespace AutoLoginNet.Updates;

/// <summary>一次安装包下载的结果。</summary>
/// <param name="Succeeded">下载与校验是否全部通过。</param>
/// <param name="FilePath">下载成功后的本地文件路径。</param>
/// <param name="Message">给界面直接显示的中文结论。</param>
public sealed record UpdateDownloadResult(bool Succeeded, string? FilePath, string Message);

/// <summary>下载发布附带的安装包。</summary>
public interface IUpdateDownloader
{
    /// <summary>
    /// 下载安装包到 <paramref name="targetDirectory"/>，并校验大小与 SHA256（摘要为空时跳过摘要校验）。
    /// 失败以 <see cref="UpdateDownloadResult.Succeeded"/> 为 false 返回，不抛异常。
    /// </summary>
    Task<UpdateDownloadResult> DownloadAsync(
        string url,
        string fileName,
        string targetDirectory,
        long expectedSizeBytes,
        string? sha256Digest,
        IProgress<double>? progress,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 流式下载安装包：先写 <c>.part</c> 临时文件，校验通过后再改名为正式文件。
/// <para>
/// 校验两项：字节数与 GitHub 发布资产声明的大小一致；提供了 <c>sha256:</c> 摘要时比对文件哈希。
/// 失败时删除半截文件，不留下可被误装的残缺包。
/// </para>
/// </summary>
public sealed class UpdateDownloader : IUpdateDownloader
{
    private const int BufferSize = 81920;

    private readonly HttpClient _http;
    private readonly ILogService _log;

    public UpdateDownloader(HttpClient http, ILogService log)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<UpdateDownloadResult> DownloadAsync(
        string url,
        string fileName,
        string targetDirectory,
        long expectedSizeBytes,
        string? sha256Digest,
        IProgress<double>? progress,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return new UpdateDownloadResult(false, null, "下载失败：安装包地址为空。");
        }

        if (string.IsNullOrWhiteSpace(fileName))
        {
            return new UpdateDownloadResult(false, null, "下载失败：安装包文件名为空。");
        }

        // 只取文件名，防止发布资产名里带路径分隔符把文件写到目录之外
        string safeName = Path.GetFileName(fileName);
        string targetPath = Path.Combine(targetDirectory, safeName);
        string tempPath = targetPath + ".part";

        try
        {
            Directory.CreateDirectory(targetDirectory);

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("AutoLoginNet/updater");

            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                string message = $"下载失败：HTTP {(int)response.StatusCode}（{response.ReasonPhrase}）";
                _log.Warn(message, "更新");
                return new UpdateDownloadResult(false, null, message);
            }

            long totalBytes = response.Content.Headers.ContentLength ?? expectedSizeBytes;
            await using (Stream source = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false))
            await using (var target = new FileStream(
                tempPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                BufferSize,
                useAsync: true))
            {
                byte[] buffer = new byte[BufferSize];
                long received = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    received += read;
                    if (progress is not null && totalBytes > 0)
                    {
                        progress.Report((double)received / totalBytes);
                    }
                }
            }

            long actualSize = new FileInfo(tempPath).Length;
            if (expectedSizeBytes > 0 && actualSize != expectedSizeBytes)
            {
                string message = $"下载失败：安装包大小校验不通过（期望 {expectedSizeBytes} 字节，实际 {actualSize} 字节）。";
                TryDelete(tempPath);
                _log.Warn(message, "更新");
                return new UpdateDownloadResult(false, null, message);
            }

            if (!string.IsNullOrWhiteSpace(sha256Digest))
            {
                string expected = sha256Digest.Trim();
                const string prefix = "sha256:";
                if (expected.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    expected = expected[prefix.Length..];
                }

                string actual = await ComputeSha256Async(tempPath, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                {
                    string message = "下载失败：安装包 SHA256 校验不通过，文件可能被篡改或不完整。";
                    TryDelete(tempPath);
                    _log.Warn(message, "更新");
                    return new UpdateDownloadResult(false, null, message);
                }
            }

            File.Move(tempPath, targetPath, overwrite: true);
            _log.Info($"安装包已下载：{targetPath}（{actualSize} 字节）", "更新");
            return new UpdateDownloadResult(true, targetPath, "安装包下载完成。");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryDelete(tempPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDelete(tempPath);
            _log.Warn($"下载安装包失败：{ex.Message}", "更新");
            return new UpdateDownloadResult(false, null, $"下载失败：{ex.Message}");
        }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 删除失败不影响结果：残留的 .part 文件不会被当作安装包使用
        }
    }
}
