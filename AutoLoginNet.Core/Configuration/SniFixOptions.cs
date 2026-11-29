using AutoLoginNet.SniFix;

namespace AutoLoginNet.Configuration;

/// <summary>游戏平台 SNI 修复配置（sni-fix.yaml）。</summary>
public sealed class SniFixOptions
{
    /// <summary>配置项是否允许使用该功能（关闭时界面整块隐藏）。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>按分组稳定键名（uu-remote / uu-accelerator / tencent-httpdns）保存的分组配置。</summary>
    public Dictionary<string, SniFixGroupOptions> Groups { get; set; } = CreateDefaultGroups();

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
    };

    /// <summary>
    /// 收敛配置：过滤非法域名、补齐缺失分组、补进版本升级后新增的内置域名。
    /// </summary>
    internal void Normalize()
    {
        Groups ??= CreateDefaultGroups();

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

                domains.Add(new SniFixDomain(host, domain.FallbackIp?.Trim() ?? string.Empty));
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
