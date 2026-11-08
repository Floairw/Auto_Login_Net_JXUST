namespace AutoLoginNet.Hosts;

/// <summary>
/// hosts 文件里一个由程序维护的托管块（起始、结束哨兵注释）。
/// <para>
/// 一个块内只放同一功能的映射规则：校园网解析、游戏平台 SNI 修复各占一个块，
/// 互不干扰——关闭其中一个功能不会误删另一个功能的规则。
/// </para>
/// </summary>
public sealed record HostsBlock(string BeginMarker, string EndMarker);

/// <summary>程序维护的所有 hosts 托管块定义。</summary>
public static class HostsBlocks
{
    /// <summary>校园网域名解析块起始标记。</summary>
    public const string CampusBeginMarker = "# ==== AutoLoginNet 校园网域名解析（由程序维护，请勿手动修改） ====";

    /// <summary>校园网域名解析块结束标记。</summary>
    public const string CampusEndMarker = "# ==== AutoLoginNet 校园网域名解析结束 ====";

    /// <summary>游戏平台 SNI 修复块起始标记。</summary>
    public const string SniFixBeginMarker = "# ==== AutoLoginNet 游戏平台 SNI 修复（由程序维护，请勿手动修改） ====";

    /// <summary>游戏平台 SNI 修复块结束标记。</summary>
    public const string SniFixEndMarker = "# ==== AutoLoginNet 游戏平台 SNI 修复结束 ====";

    /// <summary>校园网域名解析托管块。</summary>
    public static HostsBlock Campus { get; } = new(CampusBeginMarker, CampusEndMarker);

    /// <summary>游戏平台 SNI 修复托管块。</summary>
    public static HostsBlock SniFix { get; } = new(SniFixBeginMarker, SniFixEndMarker);

    /// <summary>全部托管块，解析用户手写条目时都要跳过。</summary>
    public static IReadOnlyList<HostsBlock> All { get; } = new[] { Campus, SniFix };

    /// <summary>判断一行是否是任意托管块的起始标记。</summary>
    public static bool IsBeginMarker(string line)
        => line == CampusBeginMarker || line == SniFixBeginMarker;

    /// <summary>判断一行是否是任意托管块的结束标记。</summary>
    public static bool IsEndMarker(string line)
        => line == CampusEndMarker || line == SniFixEndMarker;
}
