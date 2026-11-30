using AutoLoginNet.Diagnostics;
using System.Text.Json;

namespace AutoLoginNet.Updates;

/// <summary>从 GitHub Releases 检查本程序是否有新版本。</summary>
public interface IUpdateChecker
{
    /// <summary>检查更新；失败以 <see cref="UpdateCheckResult.Succeeded"/> 为 false 返回，不抛异常。</summary>
    Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// 基于 GitHub Releases API 的更新检查。
/// <para>
/// 匿名请求 <c>releases/latest</c>（只返回最新正式版，天然排除预发布与草稿）；
/// 只读取版本号并做纯数字比较，不下载、不解压任何安装包。
/// </para>
/// </summary>
public sealed class GitHubUpdateChecker : IUpdateChecker
{
    /// <summary>查询最新正式发布的 GitHub API 地址。</summary>
    public const string LatestReleaseApiUrl =
        "https://api.github.com/repos/Floairw/Auto_Login_Net_JXUST/releases/latest";

    /// <summary>GitHub Releases 页面（浏览器打开用）。</summary>
    public const string ReleasesPageUrl =
        "https://github.com/Floairw/Auto_Login_Net_JXUST/releases/latest";

    private readonly HttpClient _http;
    private readonly ILogService _log;
    private readonly string _currentVersion;

    public GitHubUpdateChecker(HttpClient http, ILogService log, string currentVersion)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _currentVersion = currentVersion ?? throw new ArgumentNullException(nameof(currentVersion));
    }

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            // GitHub API 要求带 User-Agent，否则直接返回 403
            request.Headers.UserAgent.ParseAdd($"AutoLoginNet/{_currentVersion}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");

            using HttpResponseMessage response = await _http
                .SendAsync(request, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                string message = $"GitHub 返回 HTTP {(int)response.StatusCode}（{response.ReasonPhrase}）";
                _log.Warn($"检查更新失败：{message}", "更新");
                return UpdateCheckResult.Failed(message);
            }

            string json = await response.Content
                .ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);

            GitHubRelease? release = JsonSerializer.Deserialize(json, AppJsonContext.Default.GitHubRelease);
            if (release is null || string.IsNullOrWhiteSpace(release.TagName))
            {
                _log.Warn("检查更新失败：GitHub 返回的发布信息缺少版本号", "更新");
                return UpdateCheckResult.Failed("GitHub 返回的发布信息不完整");
            }

            string latest = release.TagName.Trim();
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
                return UpdateCheckResult.Available(latest, _currentVersion);
            }

            _log.Info($"已是最新版本（{_currentVersion}）", "更新");
            return UpdateCheckResult.UpToDate(latest, _currentVersion);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException)
        {
            // HttpClient 超时（与调用方取消区分：后者是 OperationCanceledException 且 token 已取消）
            _log.Warn("检查更新超时", "更新");
            return UpdateCheckResult.Failed("请求超时，请检查网络后重试");
        }
        catch (Exception ex)
        {
            _log.Warn($"检查更新失败：{ex.Message}", "更新");
            return UpdateCheckResult.Failed(ex.Message);
        }
    }
}