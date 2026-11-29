namespace AutoLoginNet.Configuration;

/// <summary>工具页的外链与诊断目标（tools.yaml）。</summary>
public sealed class ToolsOptions
{
    /// <summary>校园内网测速页地址（JXUST 校内测速站点）。</summary>
    public string CampusSpeedTestUrl { get; set; } = "http://speedtest.jxust.edu.cn";

    /// <summary>外网测速页地址。</summary>
    public string InternetSpeedTestUrl { get; set; } = "http://wangsuceshi.bmcx.com";

    /// <summary>网络诊断页预置的探测目标。</summary>
    public List<string> PingTargets { get; set; } = CreateDefaultPingTargets();

    /// <summary>内置的探测目标列表。</summary>
    public static List<string> CreateDefaultPingTargets() => new()
    {
        "10.17.8.18",
        "baidu.com",
        "223.5.5.5",
        "www.jxust.edu.cn",
    };
}
