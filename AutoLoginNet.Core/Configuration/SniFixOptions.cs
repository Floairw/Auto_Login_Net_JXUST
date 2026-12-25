using AutoLoginNet.SniFix;

namespace AutoLoginNet.Configuration;

/// <summary>网络 SNI 修复配置（sni-fix.yaml）。</summary>
public sealed class SniFixOptions
{
    /// <summary>配置项是否允许使用该功能（关闭时界面整块隐藏）。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>按分组稳定键名（uu-remote / uu-accelerator / tencent-httpdns / qoder-cn）保存的分组配置。</summary>
    public Dictionary<string, SniFixGroupOptions> Groups { get; set; } = CreateDefaultGroups();

    /// <summary>UU 协议伪装参数（TCP 首包拆分与 UDP 节点探测）。</summary>
    public SniFixUuOptions Uu { get; set; } = new();

    /// <summary>UDP DNS 解析参数（代理给接管的域名解析上游地址）。</summary>
    public SniFixUdpDnsOptions UdpDns { get; set; } = new();

    /// <summary>取某个分组的配置；配置里没有该分组时返回 null。</summary>
    public SniFixGroupOptions? Find(SniFixGroup group)
    {
        string key = SniFixTargets.ToKey(group);
        if (Groups.TryGetValue(key, out SniFixGroupOptions? options))
        {
            return options;
        }

        // 键名是稳定小写英文，但用户手写 YAML 时可能改了大小写，回退做一次忽略大小写的查找
        foreach ((string candidate, SniFixGroupOptions value) in Groups)
        {
            if (string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>分组开关是否开启。</summary>
    public bool IsGroupEnabled(SniFixGroup group) => Find(group)?.Enabled == true;

    /// <summary>设置分组开关。</summary>
    public void SetGroupEnabled(SniFixGroup group, bool enabled)
    {
        SniFixGroupOptions options = EnsureGroup(group);
        options.Enabled = enabled;
    }

    /// <summary>当前启用的分组（按界面固定顺序）。</summary>
    public IReadOnlyList<SniFixGroup> GetEnabledGroups()
        => SniFixTargets.AllGroups.Where(IsGroupEnabled).ToList();

    /// <summary>某个分组要接管的域名。</summary>
    public IReadOnlyList<SniFixDomain> GetDomains(SniFixGroup group)
        => Find(group)?.Domains is { } domains ? domains : Array.Empty<SniFixDomain>();

    /// <summary>合并多个分组的域名（按出现顺序去重）。</summary>
    public IReadOnlyList<SniFixDomain> GetDomains(IEnumerable<SniFixGroup> groups)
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

    /// <summary>内置的分组与域名表（默认值，同时用于迁移与版本升级补齐）。</summary>
    public static Dictionary<string, SniFixGroupOptions> CreateDefaultGroups() => new(StringComparer.OrdinalIgnoreCase)
    {
        // UU 远程：网易 GameViewer 的 nrd 接口组。
        // 只放实测在本网被 SNI 重置的域名：uuyc.163.com / uuyc.webapp.163.com /
        // nrd-ugc.fp.ps.netease.com 实测直连正常（200/404），接管反而会让它们握手失败，故不接管。
        [SniFixTargets.ToKey(SniFixGroup.UuRemote)] = new()
        {
            Domains = new List<SniFixDomain>
            {
                new("api.nrd.nie.163.com", "112.13.123.98"),
                new("api-dcdn.nrd.nie.163.com", "117.148.172.102"),
                new("api-event.nrd.nie.163.com", "117.147.201.23"),
                new("api-ipv4.nrd.nie.163.com", "112.13.123.98"),
                new("relay-mg-3303-d.nrd.nie.163.com", "117.147.201.40"),
                new("uu.163.com", "117.40.89.82"),
            },
        },

        // UU 加速器：登录、资源、日志与风控接口。
        // 域名与兜底地址取自正常网络下启动 UU 加速器的抓包（2026-11-09）：
        // win/log/service/pay/archive 五个域名同一个 CDN 边缘节点，uu.res 与 fp 域名走网宿/阿里云。
        // 只收录「实测确实用它做过 TLS SNI」的域名，login/sdk/dl/update 从没发过 ClientHello。
        // baike.uu.163.com（UU 百科，CNAME 到 stars.uu.163.com）2026-11-29 实测同样按 SNI 精确重置：
        // 直连带 SNI 全部 Connection was reset；同一 IP 去掉 SNI 或换无关 SNI 都能正常握手（404）。
        [SniFixTargets.ToKey(SniFixGroup.UuAccelerator)] = new()
        {
            Domains = new List<SniFixDomain>
            {
                new("win.uu.163.com", "106.225.239.30"),
                new("log.uu.163.com", "106.225.239.30"),
                new("service.uu.163.com", "106.225.239.30"),
                new("pay.uu.163.com", "106.225.239.30"),
                new("archive.uu.163.com", "106.225.239.30"),
                new("tglg.uu.163.com", "106.225.242.107"),
                new("uu.163.com", "117.40.89.82"),
                new("baike.uu.163.com", "59.111.45.66"),
                new("uu.res.netease.com", "117.21.231.90"),
                new("uu.fp.ps.netease.com", "59.63.238.82"),
                new("uum.fp.ps.netease.com", "117.21.231.92"),
                new("uu.gdl.netease.com", "182.106.195.147"),
            },
        },

        // 腾讯 HTTPDNS：QQ / 微信在用 HTTPDNS 时先连这些接口做域名解析。
        [SniFixTargets.ToKey(SniFixGroup.TencentHttpDns)] = new()
        {
            Domains = new List<SniFixDomain>
            {
                new("dns.qq.com", "119.29.29.229"),
                new("dns.weixin.qq.com", "120.204.0.63"),
                new("dns.weixin.qq.com.cn", "120.204.0.63"),
                new("httpdns.kg.qq.com", "117.135.175.48"),
                new("dns.wechat.com", "43.152.112.101"),
            },
        },

        // Qoder CN：客户端网关、开放接口、官网与移动页。
        // 2026-12-25 实测本机 DNS 经 Aliyun GA CNAME 返回的 47.116.142.188、8.153.206.47 在 TCP SYN 阶段无应答；
        // 同实例其他地域 GA 入口（120.24.46.217）证书匹配且接口可用，因此固定走可达入口，不再使用本机 DNS 结果。
        // static/download/mcp/docs 等域名走可达 CDN，不在此列；一旦接管反而会把正常连接指向不可用上游。
        [SniFixTargets.ToKey(SniFixGroup.QoderCn)] = new()
        {
            Domains = new List<SniFixDomain>
            {
                new("gateway.qoder.com.cn", "120.24.46.217", PreferFallbackIp: true),
                new("openapi.qoder.com.cn", "120.24.46.217", PreferFallbackIp: true),
                new("api.qoder.com.cn", "120.24.46.217", PreferFallbackIp: true),
                new("qoder.com.cn", "120.24.46.217", PreferFallbackIp: true),
                new("www.qoder.com.cn", "120.24.46.217", PreferFallbackIp: true),
                new("qoder.cn", "120.24.46.217", PreferFallbackIp: true),
                new("www.qoder.cn", "120.24.46.217", PreferFallbackIp: true),
                new("mobile.qoder.cn", "120.24.46.217", PreferFallbackIp: true),
            },
        },
    };

    /// <summary>
    /// 收敛配置：过滤非法域名、补齐缺失分组、补进版本升级后新增的内置域名。
    /// </summary>
    internal void Normalize()
    {
        Groups ??= CreateDefaultGroups();
        Uu ??= new SniFixUuOptions();
        UdpDns ??= new SniFixUdpDnsOptions();

        // 伪装参数与 UDP DNS 参数就地收敛，不参与分组域名表的合并
        Uu.Normalize();
        UdpDns.Normalize();

        var normalized = new Dictionary<string, SniFixGroupOptions>(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, SniFixGroupOptions defaultGroup) in CreateDefaultGroups())
        {
            SniFixGroupOptions? configured = FindGroupByKey(key);
            var domains = new List<SniFixDomain>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (SniFixDomain domain in configured?.Domains ?? new List<SniFixDomain>())
            {
                if (domain is null || string.IsNullOrWhiteSpace(domain.Host))
                {
                    continue;
                }

                string host = domain.Host.Trim();
                if (!seen.Add(host))
                {
                    continue;
                }

                domains.Add(new SniFixDomain(host, domain.FallbackIp?.Trim() ?? string.Empty, domain.PreferFallbackIp));
            }

            // 与 hosts 内置规则一致：版本升级后新增的内置域名自动补进已有配置，用户改过的条目按 host 判重保留
            foreach (SniFixDomain domain in defaultGroup.Domains)
            {
                if (seen.Add(domain.Host))
                {
                    domains.Add(domain);
                }
            }

            normalized[key] = new SniFixGroupOptions
            {
                Enabled = configured?.Enabled ?? false,
                Domains = domains,
            };
        }

        Groups = normalized;
    }

    private SniFixGroupOptions EnsureGroup(SniFixGroup group)
    {
        string key = SniFixTargets.ToKey(group);
        if (Groups.TryGetValue(key, out SniFixGroupOptions? options))
        {
            return options;
        }

        options = new SniFixGroupOptions();
        Groups[key] = options;
        return options;
    }

    private SniFixGroupOptions? FindGroupByKey(string key)
    {
        if (Groups.TryGetValue(key, out SniFixGroupOptions? options))
        {
            return options;
        }

        foreach ((string candidate, SniFixGroupOptions value) in Groups)
        {
            if (string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return null;
    }
}

/// <summary>单个 SNI 修复分组的配置。</summary>
public sealed class SniFixGroupOptions
{
    /// <summary>该分组的开关。</summary>
    public bool Enabled { get; set; }

    /// <summary>该分组要接管的域名。</summary>
    public List<SniFixDomain> Domains { get; set; } = new();
}

/// <summary>UU 协议伪装的调优参数（sni-fix.yaml 的 uu 节点）。</summary>
public sealed class SniFixUuOptions
{
    /// <summary>与协议伪装层共用的默认值，避免配置缺省和运行时缺省各写一份而走偏。</summary>
    private static readonly UuDisguiseOptions Defaults = new();

    /// <summary>拆分的最大粒度：超过一个以太网 MSS 就没有拆分意义。</summary>
    private const int MaxTcpChunkSize = 1460;

    /// <summary>分段等待上限：再长会明显拖慢首包发送。</summary>
    private const int MaxTcpChunkDelayMs = 1000;

    /// <summary>端口列表条数上限，避免配置写错生成超长的 WinDivert 过滤器。</summary>
    private const int MaxTcpPortCount = 32;

    /// <summary>服务器 IP 列表条数上限。</summary>
    private const int MaxHostIpCount = 64;

    /// <summary>TCP 首包拆分粒度（字节）。实测 10 字节能绕过内容匹配，100 字节不能。</summary>
    public int TcpChunkSize { get; set; } = Defaults.TcpChunkSize;

    /// <summary>每个 TCP 分段之间的等待（毫秒）。设为 0 会让系统把几段合并成一个 TCP 段，失去拆分意义。</summary>
    public int TcpChunkDelayMs { get; set; } = Defaults.TcpChunkDelayMs;

    /// <summary>UU 节点探测使用的 UDP 目标端口。</summary>
    public int UdpProbePort { get; set; } = Defaults.UdpProbePort;

    /// <summary>需要拆分的 TCP 目标端口（UU 私有协议）。</summary>
    public List<int> TcpPorts { get; set; } = Defaults.TcpPorts.ToList();

    /// <summary>这些 IP 的 443 端口跑的是 UU 私有协议而不是 TLS，同样需要拆分。</summary>
    public List<string> HostIps { get; set; } = Defaults.HostIps.ToList();

    /// <summary>转换为协议伪装层使用的运行时参数。</summary>
    public UuDisguiseOptions ToDisguiseOptions() => new()
    {
        TcpChunkSize = TcpChunkSize,
        TcpChunkDelayMs = TcpChunkDelayMs,
        UdpProbePort = UdpProbePort,
        TcpPorts = TcpPorts.ToArray(),
        HostIps = HostIps.ToArray(),
    };

    /// <summary>收敛越界值：分片 1..1460 字节、延迟 0..1000 毫秒、端口 1..65535，列表去空、去重并限制条数。</summary>
    internal void Normalize()
    {
        TcpChunkSize = Math.Clamp(TcpChunkSize, 1, MaxTcpChunkSize);
        TcpChunkDelayMs = Math.Clamp(TcpChunkDelayMs, 0, MaxTcpChunkDelayMs);
        UdpProbePort = Math.Clamp(UdpProbePort, 1, 65535);

        TcpPorts = (TcpPorts ?? new List<int>())
            .Where(port => port is >= 1 and <= 65535)
            .Distinct()
            .Take(MaxTcpPortCount)
            .ToList();

        // 一个端口都不剩时过滤器会变成非法表达式，回落到内置端口
        if (TcpPorts.Count == 0)
        {
            TcpPorts = Defaults.TcpPorts.ToList();
        }

        HostIps = (HostIps ?? new List<string>())
            .Where(ip => !string.IsNullOrWhiteSpace(ip))
            .Select(ip => ip.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxHostIpCount)
            .ToList();

        if (HostIps.Count == 0)
        {
            HostIps = Defaults.HostIps.ToList();
        }
    }
}

/// <summary>UDP DNS 解析参数（sni-fix.yaml 的 udpDns 节点）。</summary>
public sealed class SniFixUdpDnsOptions
{
    /// <summary>单台服务器超时下限：再短基本等不到跨网 DNS 应答。</summary>
    private const int MinTimeoutMs = 100;

    /// <summary>单台服务器超时上限：避免配置写错时单次解析长时间卡住。</summary>
    private const int MaxTimeoutMs = 10000;

    /// <summary>缓存时长上限。</summary>
    private const int MaxCacheSeconds = 3600;

    /// <summary>服务器条数上限：按顺序依次查询，条数越多解析总耗时随超时线性增长。</summary>
    private const int MaxServerCount = 16;

    /// <summary>DNS 服务器地址列表；为空时回落到内置的 223.5.5.5 与 114.114.114.114。</summary>
    public List<string> Servers { get; set; } = UdpAddressResolver.DefaultServers.ToList();

    /// <summary>单台服务器查询超时（毫秒）。</summary>
    public int TimeoutMs { get; set; } = UdpAddressResolver.DefaultTimeoutMs;

    /// <summary>缓存最长保留秒数；与实际应答 TTL 取小值。</summary>
    public int CacheSeconds { get; set; } = UdpAddressResolver.DefaultCacheSeconds;

    /// <summary>收敛越界值：超时 100..10000 毫秒、缓存 0..3600 秒，服务器列表去空、去重并限制条数。</summary>
    internal void Normalize()
    {
        TimeoutMs = Math.Clamp(TimeoutMs, MinTimeoutMs, MaxTimeoutMs);
        CacheSeconds = Math.Clamp(CacheSeconds, 0, MaxCacheSeconds);

        Servers = (Servers ?? new List<string>())
            .Where(server => !string.IsNullOrWhiteSpace(server))
            .Select(server => server.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxServerCount)
            .ToList();

        if (Servers.Count == 0)
        {
            Servers = UdpAddressResolver.DefaultServers.ToList();
        }
    }
}
