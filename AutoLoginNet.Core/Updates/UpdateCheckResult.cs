namespace AutoLoginNet.Updates;

/// <summary>一次更新检查的结果。</summary>
/// <param name="Succeeded">检查是否成功完成（网络、HTTP、数据解析都正常）。</param>
/// <param name="HasUpdate">是否发现比当前版本更新的发布版本。</param>
/// <param name="LatestVersion">GitHub 上的最新版本号（检查成功时非空）。</param>
/// <param name="Message">给界面直接显示的中文结论。</param>
/// <param name="DownloadUrl">可下载的安装包地址；没有可用安装包时为空。</param>
/// <param name="DownloadFileName">安装包文件名（下载后的本地文件名）。</param>
/// <param name="DownloadSizeBytes">安装包字节数（用于下载后校验）。</param>
/// <param name="DownloadDigest">安装包 SHA256 摘要（格式 sha256:...，可能为空）。</param>
public sealed record UpdateCheckResult(
    bool Succeeded,
    bool HasUpdate,
    string? LatestVersion,
    string Message,
    string? DownloadUrl = null,
    string? DownloadFileName = null,
    long DownloadSizeBytes = 0,
    string? DownloadDigest = null)
{
    /// <summary>检查成功且已是最新版本。</summary>
    public static UpdateCheckResult UpToDate(string latestVersion, string currentVersion)
        => new(true, false, latestVersion, $"已是最新版本（{currentVersion}）。");

    /// <summary>检查成功且发现新版本（可选附带安装包信息）。</summary>
    public static UpdateCheckResult Available(
        string latestVersion,
        string currentVersion,
        string? downloadUrl = null,
        string? downloadFileName = null,
        long downloadSizeBytes = 0,
        string? downloadDigest = null)
        => new(
            true,
            true,
            latestVersion,
            $"发现新版本 {latestVersion}（当前 {currentVersion}）。",
            downloadUrl,
            downloadFileName,
            downloadSizeBytes,
            downloadDigest);

    /// <summary>检查失败；<paramref name="message"/> 是给用户看的原因。</summary>
    public static UpdateCheckResult Failed(string message)
        => new(false, false, null, $"检查更新失败：{message}");
}
