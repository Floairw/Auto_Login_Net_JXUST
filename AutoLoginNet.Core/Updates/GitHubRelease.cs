using System.Text.Json.Serialization;

namespace AutoLoginNet.Updates;

/// <summary>
/// GitHub Releases API 中本程序用到的字段。
/// 只取「最新发布」需要的几项，避免为整个响应建模型。
/// </summary>
public sealed class GitHubRelease
{
    /// <summary>发布标签，例如 <c>v2.2.0.5</c>。</summary>
    [JsonPropertyName("tag_name")]
    public string? TagName { get; set; }

    /// <summary>发布页面地址（保留供界面展示；当前固定跳转到 releases/latest）。</summary>
    [JsonPropertyName("html_url")]
    public string? HtmlUrl { get; set; }

    /// <summary>是否为预发布（latest 接口通常不返回预发布，这里做防御）。</summary>
    [JsonPropertyName("prerelease")]
    public bool Prerelease { get; set; }

    /// <summary>是否为草稿。</summary>
    [JsonPropertyName("draft")]
    public bool Draft { get; set; }

    /// <summary>本次发布附带的下载文件（安装包等）。</summary>
    [JsonPropertyName("assets")]
    public List<GitHubAsset>? Assets { get; set; }
}

/// <summary>GitHub 发布附件中本程序用到的字段。</summary>
public sealed class GitHubAsset
{
    /// <summary>文件名，例如 <c>AutoLoginNet-2.2.0.5-was-fd-x64.msi</c>。</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>下载地址（HTTPS）。</summary>
    [JsonPropertyName("browser_download_url")]
    public string? BrowserDownloadUrl { get; set; }

    /// <summary>文件字节数。</summary>
    [JsonPropertyName("size")]
    public long Size { get; set; }

    /// <summary>文件摘要，格式为 <c>sha256:...</c>；旧资产可能为空。</summary>
    [JsonPropertyName("digest")]
    public string? Digest { get; set; }
}