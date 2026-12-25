namespace AutoLoginNet.Configuration.Yaml;

/// <summary>auth.yaml 的根结构。</summary>
/// <remarks>
/// YAML 反序列化目标：普通可变类（YamlDotNet 不支持 record 主构造器）。
/// 这些类型只在配置读写层使用，运行时统一映射回 Configuration 下的领域类型。
/// </remarks>
internal sealed class AuthFileModel
{
    public AuthOptions? Auth { get; set; }

    public ProbeOptions? Probes { get; set; }
}

/// <summary>app.yaml 的根结构。</summary>
internal sealed class AppFileModel
{
    public LoggingOptions? Logging { get; set; }

    public StartupOptions? Startup { get; set; }

    public UpdateFileModel? Update { get; set; }
}

/// <summary>app.yaml 的 update 段；通道以字符串保存，便于非法值回退 stable。</summary>
internal sealed class UpdateFileModel
{
    public string? Channel { get; set; }
}

/// <summary>dns.yaml 的根结构。</summary>
internal sealed class DnsFileModel
{
    public List<DnsProviderFileModel>? Providers { get; set; } = new();
}

/// <summary>dns.yaml 中的一条 DNS 提供商。</summary>
internal sealed class DnsProviderFileModel
{
    public string Name { get; set; } = string.Empty;

    public string Primary { get; set; } = string.Empty;

    public string Backup { get; set; } = string.Empty;
}

/// <summary>hosts.yaml 的根结构。</summary>
internal sealed class HostsFileModel
{
    public bool? Enabled { get; set; }

    public List<HostsEntryFileModel>? Entries { get; set; } = new();
}

/// <summary>hosts.yaml 中的一条域名映射。</summary>
internal sealed class HostsEntryFileModel
{
    public string IpAddress { get; set; } = string.Empty;

    public string HostName { get; set; } = string.Empty;

    public string Comment { get; set; } = string.Empty;
}

/// <summary>sni-fix.yaml 的根结构。</summary>
internal sealed class SniFixFileModel
{
    public bool? Enabled { get; set; }

    public SniFixUuFileModel? Uu { get; set; }

    public SniFixUdpDnsFileModel? UdpDns { get; set; }

    public Dictionary<string, SniFixGroupFileModel>? Groups { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>sni-fix.yaml 中 UU 协议伪装的调优参数（旧配置没有该节点时为 null）。</summary>
internal sealed class SniFixUuFileModel
{
    public int? TcpChunkSize { get; set; }

    public int? TcpChunkDelayMs { get; set; }

    public int? UdpProbePort { get; set; }

    public List<int>? TcpPorts { get; set; }

    public List<string>? HostIps { get; set; }
}

/// <summary>sni-fix.yaml 中 UDP DNS 解析参数（旧配置没有该节点时为 null）。</summary>
internal sealed class SniFixUdpDnsFileModel
{
    public List<string>? Servers { get; set; }

    public int? TimeoutMs { get; set; }

    public int? CacheSeconds { get; set; }
}

/// <summary>sni-fix.yaml 中一个分组的配置。</summary>
internal sealed class SniFixGroupFileModel
{
    public bool Enabled { get; set; }

    public List<SniFixDomainFileModel>? Domains { get; set; } = new();
}

/// <summary>sni-fix.yaml 中一个需要接管的域名。</summary>
internal sealed class SniFixDomainFileModel
{
    public string Host { get; set; } = string.Empty;

    public string FallbackIp { get; set; } = string.Empty;

    /// <summary>固定使用 FallbackIp；未写时保持域名解析优先的旧行为。</summary>
    public bool? PreferFallbackIp { get; set; }
}

/// <summary>tools.yaml 的根结构。</summary>
internal sealed class ToolsFileModel
{
    public string? CampusSpeedTestUrl { get; set; }

    public string? InternetSpeedTestUrl { get; set; }

    public List<string>? PingTargets { get; set; } = new();
}
