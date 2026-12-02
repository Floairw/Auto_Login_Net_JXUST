using AutoLoginNet.Diagnostics;
using System.Net;
using System.Text.Json;

namespace AutoLoginNet.Updates;

/// <summary>从 GitHub Releases 检查本程序是否有新版本。</summary>
public interface IUpdateChecker
{
    /// <summary>
    /// 检查更新；失败以 <see cref="UpdateCheckResult.Succeeded"/> 为 false 返回，不抛异常；
    /// 取消时抛出 <see cref="OperationCanceledException"/>。
    /// </summary>
    Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// 基于 GitHub Releases API 的更新检查。
/// <para>
/// Stable 通道请求 <c>releases/latest</c>（只返回最新正式版，天然排除预发布与草稿）；
/// Beta 通道请求发布列表，跳过草稿后取版本号最高的发布（允许预发布）。
/// 网络类失败最多重试 2 次；只读取版本号并做纯数字比较，不下载、不解压任何安装包。
/// </para>
/// </summary>
public sealed class GitHubUpdateChecker : IUpdateChecker
{
    /// <summary>查询最新正式发布的 GitHub API 地址。</summary>
    public const string LatestReleaseApiUrl =
        "https://api.github.com/repos/Floairw/Auto_Login_Net_JXUST/releases/latest";

    /// <summary>查询发布列表（含预发布、草稿）的 GitHub API 地址。</summary>
    public const string ReleasesApiUrl =
        "https://api.github.com/repos/Floairw/Auto_Login_Net_JXUST/releases?per_page=30";

    /// <summary>GitHub Releases 页面（浏览器打开用）。</summary>
    public const string ReleasesPageUrl =
        "https://github.com/Floairw/Auto_Login_Net_JXUST/releases/latest";

    /// <summary>失败后的最大重试次数（不含首次请求）。</summary>
    public const int MaxRetryCount = 2;

    /// <summary>每次重试前的等待时间，按重试序号递增。</summary>
    private static readonly TimeSpan[] RetryDelays =
    {
        TimeSpan.FromMilliseconds(500),
        TimeSpan.FromMilliseconds(1500),
    };

    private readonly HttpClient _http;
    private readonly ILogService _log;
    private readonly string _currentVersion;
    private readonly UpdateChannel _channel;

    public GitHubUpdateChecker(
        HttpClient http,
        ILogService log,
        string currentVersion,
        UpdateChannel channel = UpdateChannel.Stable)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _currentVersion = currentVersion ?? throw new ArgumentNullException(nameof(currentVersion));
        _channel = channel;
    }

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        for (int attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                using HttpRequestMessage request = CreateRequest();

                using HttpResponseMessage response = await _http
                    .SendAsync(request, cancellationToken)
                    .ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    string message = $"GitHub 返回 HTTP {(int)response.StatusCode}（{response.ReasonPhrase}）";
                    if (IsRetryable(response.StatusCode) && attempt < MaxRetryCount)
                    {
                        await DelayBeforeRetryAsync(attempt, message, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    _log.Warn($"检查更新失败：{message}", "更新");
                    return UpdateCheckResult.Failed(message);
                }

                string json = await response.Content
                    .ReadAsStringAsync(cancellationToken)
                    .ConfigureAwait(false);

                return Parse(json);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (TaskCanceledException)
            {
                // HttpClient 超时（与调用方取消区分：后者已在上面按原样抛出）
                if (attempt < MaxRetryCount)
                {
                    await DelayBeforeRetryAsync(attempt, "请求超时", cancellationToken).ConfigureAwait(false);
                    continue;
                }

                _log.Warn("检查更新超时", "更新");
                return UpdateCheckResult.Failed("请求超时，请检查网络后重试");
            }
            catch (HttpRequestException ex)
            {
                if (attempt < MaxRetryCount)
                {
                    await DelayBeforeRetryAsync(attempt, ex.Message, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                _log.Warn($"检查更新失败：{ex.Message}", "更新");
                return UpdateCheckResult.Failed(ex.Message);
            }
            catch (Exception ex)
            {
                _log.Warn($"检查更新失败：{ex.Message}", "更新");
                return UpdateCheckResult.Failed(ex.Message);
            }
        }
    }

    /// <summary>按通道创建请求；请求对象不可复用，重试时重新创建。</summary>
    private HttpRequestMessage CreateRequest()
    {
        var request = new HttpRequestMessage(
            HttpMethod.Get,
            _channel == UpdateChannel.Beta ? ReleasesApiUrl : LatestReleaseApiUrl);
        // GitHub API 要求带 User-Agent，否则直接返回 403
        request.Headers.UserAgent.ParseAdd($"AutoLoginNet/{_currentVersion}");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        return request;
    }

    /// <summary>5xx、408 与 429 视为可重试；其余 4xx 不重试。</summary>
    private static bool IsRetryable(HttpStatusCode statusCode)
        => (int)statusCode is >= 500 and <= 599
            || statusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests;

    private async Task DelayBeforeRetryAsync(int attempt, string reason, CancellationToken cancellationToken)
    {
        TimeSpan delay = RetryDelays[Math.Min(attempt, RetryDelays.Length - 1)];
        _log.Warn(
            $"检查更新失败（{reason}），{delay.TotalMilliseconds:0} 毫秒后第 {attempt + 1} 次重试",
            "更新");
        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
    }

    private UpdateCheckResult Parse(string json)
        => _channel == UpdateChannel.Beta ? ParseReleaseList(json) : ParseLatestRelease(json);

    /// <summary>Stable 通道：单一发布对象。</summary>
    private UpdateCheckResult ParseLatestRelease(string json)
    {
        GitHubRelease? release = JsonSerializer.Deserialize(json, AppJsonContext.Default.GitHubRelease);
        if (release is null || string.IsNullOrWhiteSpace(release.TagName))
        {
            _log.Warn("检查更新失败：GitHub 返回的发布信息缺少版本号", "更新");
            return UpdateCheckResult.Failed("GitHub 返回的发布信息不完整");
        }

        return Evaluate(release, release.TagName.Trim());
    }

    /// <summary>Beta 通道：发布数组，跳过草稿与无法解析的标签，取版本号最高的一项。</summary>
    private UpdateCheckResult ParseReleaseList(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            _log.Warn("检查更新失败：GitHub 返回的发布列表格式不正确", "更新");
            return UpdateCheckResult.Failed("GitHub 返回的发布列表格式不正确");
        }

        GitHubRelease? best = null;
        string? bestVersion = null;

        foreach (JsonElement element in document.RootElement.EnumerateArray())
        {
            GitHubRelease? release = element.Deserialize(AppJsonContext.Default.GitHubRelease);
            if (release is null || release.Draft || string.IsNullOrWhiteSpace(release.TagName))
            {
                continue;
            }

            string version = release.TagName.Trim();
            if (!VersionComparer.IsValid(version))
            {
                continue;
            }

            if (bestVersion is null || VersionComparer.Compare(bestVersion, version) > 0)
            {
                best = release;
                bestVersion = version;
            }
        }

        if (best is null || bestVersion is null)
        {
            _log.Warn("检查更新失败：GitHub 未返回任何可用的发布版本", "更新");
            return UpdateCheckResult.Failed("GitHub 未返回任何可用的发布版本（列表为空或全部为草稿）");
        }

        return Evaluate(best, bestVersion);
    }

    /// <summary>把选中的发布与当前版本比较，生成检查结果。</summary>
    private UpdateCheckResult Evaluate(GitHubRelease release, string latest)
    {
        int? comparison = VersionComparer.Compare(_currentVersion, latest);
        if (comparison is null)
        {
            string message = $"无法比较版本号（当前 {_currentVersion}，最新 {latest}）";
            _log.Warn(message, "更新");
            return UpdateCheckResult.Failed(message);
        }

        if (comparison > 0)
        {
            _log.Info($"发现新版本 {latest}（当前 {_currentVersion}）", "更新");
            GitHubAsset? installer = SelectInstaller(release);
            if (installer is null)
            {
                // 有新版本但没有可识别的一键安装包（例如发布里只有 zip）：仍提示更新，界面只提供「打开下载页」
                return UpdateCheckResult.Available(latest, _currentVersion);
            }

            return UpdateCheckResult.Available(
                latest,
                _currentVersion,
                installer.BrowserDownloadUrl!.Trim(),
                installer.Name!.Trim(),
                installer.Size,
                installer.Digest?.Trim());
        }

        _log.Info($"已是最新版本（{_currentVersion}）", "更新");
        return UpdateCheckResult.UpToDate(latest, _currentVersion);
    }

    /// <summary>
    /// 从发布资产中挑选一键安装包：优先全内置版（<c>-was-fd-x64.msi</c>，目标机无需运行时），
    /// 其次框架依赖版（<c>-x64.msi</c>）；只有普通 x64 包匹配时要排除 was-fd，避免重复命中。
    /// </summary>
    private static GitHubAsset? SelectInstaller(GitHubRelease release)
    {
        if (release.Assets is null)
        {
            return null;
        }

        return FirstBySuffix(release.Assets, "-was-fd-x64.msi")
            ?? FirstBySuffix(release.Assets, "-x64.msi", "-was-fd-x64.msi");
    }

    private static GitHubAsset? FirstBySuffix(
        List<GitHubAsset> assets,
        string suffix,
        string? excludedSuffix = null)
        => assets.FirstOrDefault(asset =>
            !string.IsNullOrWhiteSpace(asset.Name)
            && !string.IsNullOrWhiteSpace(asset.BrowserDownloadUrl)
            && asset.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            && (excludedSuffix is null
                || !asset.Name.EndsWith(excludedSuffix, StringComparison.OrdinalIgnoreCase)));
}
