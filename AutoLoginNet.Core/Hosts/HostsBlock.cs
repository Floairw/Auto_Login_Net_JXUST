namespace AutoLoginNet.Hosts;

/// <summary>
/// hosts 文件里一个由程序维护的托管块（起始、结束哨兵注释）。
/// <para>
/// 一个块内只放同一功能的映射规则：校园网解析、游戏平台 SNI 修复各占一个块，
/// 互不干扰——关闭其中一个功能不会误删另一个功能的规则。
/// </para>
/// <para>
/// 标记必须全 ASCII：hosts 可能是 ANSI/GBK 等非 UTF-8 编码，写回时按读取编码做字节保真，
/// 非 ASCII 字符在 Latin1 下会被 best-fit 成别的 ASCII 字符，导致程序认不出自己写的块。
/// 旧版中文标记仅用于识别并迁移已有托管块，新写入一律使用 ASCII 标记。
/// </para>
/// </summary>
/// <param name="BeginMarker">当前使用的起始标记（全 ASCII）。</param>
/// <param name="EndMarker">当前使用的结束标记（全 ASCII）。</param>
/// <param name="LegacyBeginMarker">旧版起始标记，仅用于兼容识别已有托管块。</param>
/// <param name="LegacyEndMarker">旧版结束标记，仅用于兼容识别已有托管块。</param>
public sealed record HostsBlock(
    string BeginMarker,
    string EndMarker,
    string? LegacyBeginMarker = null,
    string? LegacyEndMarker = null)
{
    /// <summary>判断一行是否是本块的起始标记（新旧标记都算）。</summary>
    public bool IsBeginMarker(string line)
        => line == BeginMarker || (LegacyBeginMarker is not null && line == LegacyBeginMarker);

    /// <summary>判断一行是否是本块的结束标记（新旧标记都算）。</summary>
    public bool IsEndMarker(string line)
        => line == EndMarker || (LegacyEndMarker is not null && line == LegacyEndMarker);
}

/// <summary>程序维护的所有 hosts 托管块定义。</summary>
public static class HostsBlocks
{
    /// <summary>校园网域名解析块起始标记（全 ASCII，见 <see cref="HostsBlock"/> 的说明）。</summary>
    public const string CampusBeginMarker = "# ==== AutoLoginNet Campus Hosts (managed by app, do not edit) ====";

    /// <summary>校园网域名解析块结束标记（全 ASCII）。</summary>
    public const string CampusEndMarker = "# ==== AutoLoginNet Campus Hosts end ====";

    /// <summary>游戏平台 SNI 修复块起始标记（全 ASCII）。</summary>
    public const string SniFixBeginMarker = "# ==== AutoLoginNet SniFix Hosts (managed by app, do not edit) ====";

    /// <summary>游戏平台 SNI 修复块结束标记（全 ASCII）。</summary>
    public const string SniFixEndMarker = "# ==== AutoLoginNet SniFix Hosts end ====";

    /// <summary>旧版（中文）校园网块起始标记，仅用于识别并迁移已有托管块。</summary>
    public const string LegacyCampusBeginMarker = "# ==== AutoLoginNet 校园网域名解析（由程序维护，请勿手动修改） ====";

    /// <summary>旧版（中文）校园网块结束标记，仅用于识别并迁移已有托管块。</summary>
    public const string LegacyCampusEndMarker = "# ==== AutoLoginNet 校园网域名解析结束 ====";

    /// <summary>旧版（中文）SNI 修复块起始标记，仅用于识别并迁移已有托管块。</summary>
    public const string LegacySniFixBeginMarker = "# ==== AutoLoginNet 游戏平台 SNI 修复（由程序维护，请勿手动修改） ====";

    /// <summary>旧版（中文）SNI 修复块结束标记，仅用于识别并迁移已有托管块。</summary>
    public const string LegacySniFixEndMarker = "# ==== AutoLoginNet 游戏平台 SNI 修复结束 ====";

    /// <summary>校园网域名解析托管块。</summary>
    public static HostsBlock Campus { get; } = new(
        CampusBeginMarker,
        CampusEndMarker,
        LegacyCampusBeginMarker,
        LegacyCampusEndMarker);

    /// <summary>游戏平台 SNI 修复托管块。</summary>
    public static HostsBlock SniFix { get; } = new(
        SniFixBeginMarker,
        SniFixEndMarker,
        LegacySniFixBeginMarker,
        LegacySniFixEndMarker);

    /// <summary>全部托管块，解析用户手写条目时都要跳过。</summary>
    public static IReadOnlyList<HostsBlock> All { get; } = new[] { Campus, SniFix };

    /// <summary>判断一行是否是任意托管块的起始标记（含旧版中文标记）。</summary>
    public static bool IsBeginMarker(string line)
        => line == CampusBeginMarker || line == SniFixBeginMarker
            || line == LegacyCampusBeginMarker || line == LegacySniFixBeginMarker;

    /// <summary>判断一行是否是任意托管块的结束标记（含旧版中文标记）。</summary>
    public static bool IsEndMarker(string line)
        => line == CampusEndMarker || line == SniFixEndMarker
            || line == LegacyCampusEndMarker || line == LegacySniFixEndMarker;
}
