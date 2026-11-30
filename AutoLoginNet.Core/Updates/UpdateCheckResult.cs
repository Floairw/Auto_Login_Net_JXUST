namespace AutoLoginNet.Updates;

/// <summary>一次更新检查的结果。</summary>
/// <param name="Succeeded">检查是否成功完成（网络、HTTP、数据解析都正常）。</param>
/// <param name="HasUpdate">是否发现比当前版本更新的正式版本。</param>
/// <param name="LatestVersion">GitHub 上的最新版本号（检查成功时非空）。</param>
/// <param name="Message">给界面直接显示的中文结论。</param>
public sealed record UpdateCheckResult(bool Succeeded, bool HasUpdate, string? LatestVersion, string Message)
{
    /// <summary>检查成功且已是最新版本。</summary>
    public static UpdateCheckResult UpToDate(string latestVersion, string currentVersion)
        => new(true, false, latestVersion, $"已是最新版本（{currentVersion}）。");

    /// <summary>检查成功且发现新版本。</summary>
    public static UpdateCheckResult Available(string latestVersion, string currentVersion)
        => new(true, true, latestVersion, $"发现新版本 {latestVersion}（当前 {currentVersion}）。");

    /// <summary>检查失败；<paramref name="message"/> 是给用户看的原因。</summary>
    public static UpdateCheckResult Failed(string message)
        => new(false, false, null, $"检查更新失败：{message}");
}