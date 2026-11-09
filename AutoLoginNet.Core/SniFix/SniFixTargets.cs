using AutoLoginNet.Hosts;

namespace AutoLoginNet.SniFix;

/// <summary>
/// SNI 修复的功能分组。每组是一批需要同样处理的域名：
/// 它们会在 TLS 握手的 ClientHello 阶段被中间设备按 SNI 识别并阻断，
/// 修复手段都是「本机透明转发 + ClientHello 分片」。
/// </summary>
public enum SniFixGroup
{
    /// <summary>UU 远程（网易 GameViewer）相关接口。</summary>
    UuRemote = 1,

    /// <summary>UU 加速器相关接口。</summary>
    UuAccelerator = 2,

    /// <summary>腾讯 HTTPDNS（QQ / 微信等使用）的解析接口。</summary>
    TencentHttpDns = 3,
}

/// <summary>一条需要修复的域名，以及该域名的兜底上游地址。</summary>
/// <param name="Host">域名（也是 TLS SNI）。</param>
/// <param name="FallbackIp">
/// 兜底 IPv4 地址。域名解析失败时直接连这里；留空表示只能靠解析结果。
/// </param>
public sealed record SniFixDomain(string Host, string FallbackIp);

/// <summary>
/// 游戏平台 SNI 修复的域名表与分组定义。
/// <para>
/// 为什么用本机透明转发而不是改 DNS：阻断发生在 TLS 握手的 SNI 字段上，
/// 换解析结果没有用。把域名在 hosts 里指向本机监听地址，由代理把 ClientHello
/// 从域名正中间切成两条 TLS Record 再转发，中间设备就无法按完整 SNI 匹配，
/// 既不换证书也不做 MITM，浏览器与客户端的证书校验完全不受影响。
/// </para>
/// <para>
/// 监听地址统一用 127.0.0.2：127.0.0.1:443 经常被其它本机软件占用，
/// 而整个 127.0.0.0/8 都是回环网段，不需要额外配置网卡或防火墙。
/// </para>
/// </summary>
public static class SniFixTargets
{
    /// <summary>代理监听的地址（hosts 里所有域名都指向这里）。</summary>
    public const string ListenAddress = "127.0.0.2";

    /// <summary>代理监听的端口（与原始 HTTPS 一致，客户端不需要改端口）。</summary>
    public const int ListenPort = 443;

    /// <summary>hosts 规则的固定前缀地址，等价于 <see cref="ListenAddress"/>。</summary>
    public const string RedirectIp = ListenAddress;

    /// <summary>全部功能分组，界面按这个顺序展示。</summary>
    public static IReadOnlyList<SniFixGroup> AllGroups { get; } = new[]
    {
        SniFixGroup.UuRemote,
        SniFixGroup.UuAccelerator,
        SniFixGroup.TencentHttpDns,
    };

    /// <summary>取某个分组的域名表。</summary>
    public static IReadOnlyList<SniFixDomain> GetDomains(SniFixGroup group) => group switch
    {
        // UU 远程：网易 GameViewer 的 nrd 接口组、UGC 上传与 uuyc 接口。
        // 兜底地址取自参考实现（uu-remote-tls-fix-portable 的 FallbackHostIps）。
        SniFixGroup.UuRemote => new SniFixDomain[]
        {
            new("api.nrd.nie.163.com", "112.13.123.98"),
            new("api-dcdn.nrd.nie.163.com", "117.148.172.102"),
            new("api-event.nrd.nie.163.com", "117.147.201.23"),
            new("api-ipv4.nrd.nie.163.com", "112.13.123.98"),
            new("sig-3303-d.nrd.nie.163.com", "34.95.122.33"),
            new("relay-mg-3303-d.nrd.nie.163.com", "117.147.201.40"),
            new("uuyc.163.com", "59.111.44.89"),
            new("uuyc.webapp.163.com", "117.148.172.102"),
            new("nrd-ugc.fp.ps.netease.com", "111.3.79.64"),
        },

        // UU 加速器：登录、资源、日志与风控接口。
        // 域名与兜底地址取自正常网络下启动 UU 加速器的抓包（2026-11-09）：
        // win/log/service/pay/archive 五个域名同一个 CDN 边缘节点，uu.res 与 fp 域名走网宿/阿里云。
        // 解析失败时用兜底地址直连。
        // 域名表来源于两处实测：正常网络下启动 UU 加速器的抓包，以及校园网下逐个域名探测阻断。
        // 校园网按 SNI 精确封禁，实测被重置的 uu.163.com 系域名全部列在这里。
        // 注意：sdkgate.pushv3.netease.com 走 25003 端口，实测该端口连"不带 SNI"的连接都直接失败
        // （不是按 SNI 封的），分片修复对它无效，所以不接管——接管只会让客户端连到没人能转发的地方。
        SniFixGroup.UuAccelerator => new SniFixDomain[]
        {
            new("win.uu.163.com", "106.225.239.30"),
            new("log.uu.163.com", "106.225.239.30"),
            new("login.uu.163.com", "106.225.239.30"),
            new("service.uu.163.com", "106.225.239.30"),
            new("pay.uu.163.com", "106.225.239.30"),
            new("archive.uu.163.com", "106.225.239.30"),
            new("tglg.uu.163.com", "106.225.242.107"),
            new("sdk.uu.163.com", "42.186.160.238"),
            new("uu.163.com", "117.40.89.82"),
            new("dl.uu.163.com", "104.16.179.81"),
            new("update.uu.163.com", "60.188.233.15"),
            new("uu.res.netease.com", "117.21.231.90"),
            new("uu.fp.ps.netease.com", "59.63.238.82"),
            new("uum.fp.ps.netease.com", "117.21.231.92"),
        },

        // 腾讯 HTTPDNS：QQ / 微信在用 HTTPDNS 时先连这些接口做域名解析。
        SniFixGroup.TencentHttpDns => new SniFixDomain[]
        {
            new("dns.qq.com", "119.29.29.229"),
            new("dns.weixin.qq.com", "120.204.0.63"),
            new("dns.weixin.qq.com.cn", "120.204.0.63"),
            new("httpdns.kg.qq.com", "117.135.175.48"),
            new("dns.wechat.com", "43.152.112.101"),
        },

        _ => Array.Empty<SniFixDomain>(),
    };

    /// <summary>分组的界面名称。</summary>
    public static string GetDisplayName(SniFixGroup group) => group switch
    {
        SniFixGroup.UuRemote => "UU 远程",
        SniFixGroup.UuAccelerator => "UU 加速器",
        SniFixGroup.TencentHttpDns => "腾讯 HTTPDNS",
        _ => group.ToString(),
    };

    /// <summary>分组的界面说明（一句话讲清它在修什么）。</summary>
    public static string GetDescription(SniFixGroup group) => group switch
    {
        SniFixGroup.UuRemote => "UU 远程连接、信令与中继接口被 SNI 阻断时的修复。",
        SniFixGroup.UuAccelerator => "UU 加速器登录与日志接口被 SNI 阻断时的修复。",
        SniFixGroup.TencentHttpDns => "QQ、微信等腾讯系应用用 HTTPDNS 解析域名时的阻断修复。",
        _ => string.Empty,
    };

    /// <summary>命令行与配置文件里使用的稳定键名。</summary>
    public static string ToKey(SniFixGroup group) => group switch
    {
        SniFixGroup.UuRemote => "uu-remote",
        SniFixGroup.UuAccelerator => "uu-accelerator",
        SniFixGroup.TencentHttpDns => "tencent-httpdns",
        _ => string.Empty,
    };

    /// <summary>把键名解析为分组；无法识别时返回 null。</summary>
    public static SniFixGroup? TryParseKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        string trimmed = key.Trim();
        foreach (SniFixGroup group in AllGroups)
        {
            if (string.Equals(ToKey(group), trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return group;
            }
        }

        return null;
    }

    /// <summary>解析逗号分隔的分组键名（提权子命令用）；忽略未知项与重复项。</summary>
    public static IReadOnlyList<SniFixGroup> ParseGroups(string? value)
    {
        var result = new List<SniFixGroup>();
        if (string.IsNullOrWhiteSpace(value))
        {
            return result;
        }

        foreach (string part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            SniFixGroup? group = TryParseKey(part);
            if (group is { } parsed && !result.Contains(parsed))
            {
                result.Add(parsed);
            }
        }

        return result;
    }

    /// <summary>把分组集合格式化为逗号分隔的键名（提权子命令用）。</summary>
    public static string FormatGroups(IEnumerable<SniFixGroup> groups)
        => string.Join(',', groups.Select(ToKey).Where(k => k.Length > 0));

    /// <summary>合并多个分组的域名（按出现顺序去重）。</summary>
    public static IReadOnlyList<SniFixDomain> GetDomains(IEnumerable<SniFixGroup> groups)
    {
        var result = new List<SniFixDomain>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (SniFixGroup group in groups)
        {
            foreach (SniFixDomain domain in GetDomains(group))
            {
                if (seen.Add(domain.Host))
                {
                    result.Add(domain);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// 生成要注入 hosts 的映射：所有启用的域名都指向本机监听地址。
    /// 关闭全部分组时返回空集合（调用方据此移除整个托管块）。
    /// </summary>
    public static IReadOnlyList<HostsEntry> BuildHostsEntries(IEnumerable<SniFixGroup> groups)
    {
        var entries = new List<HostsEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (SniFixGroup group in groups)
        {
            string comment = GetDisplayName(group) + " SNI 修复";
            foreach (SniFixDomain domain in GetDomains(group))
            {
                if (seen.Add(domain.Host))
                {
                    entries.Add(new HostsEntry(RedirectIp, domain.Host, comment));
                }
            }
        }

        return entries;
    }
}
