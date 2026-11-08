namespace AutoLoginNet.App.Infrastructure;

/// <summary>
/// 游戏平台 SNI 修复的分组开关。
/// <para>
/// 与 <see cref="UiSettings"/> 分文件存放：这些开关只在网络工具页使用，
/// 单独成类便于后续增删分组而不影响主设置。
/// </para>
/// </summary>
public sealed class SniFixSettings
{
    /// <summary>修复 UU 远程的 SNI 阻断。</summary>
    public bool UuRemote { get; set; }

    /// <summary>修复 UU 加速器的 SNI 阻断。</summary>
    public bool UuAccelerator { get; set; }

    /// <summary>修复腾讯 HTTPDNS 的 SNI 阻断。</summary>
    public bool TencentHttpDns { get; set; }
}
