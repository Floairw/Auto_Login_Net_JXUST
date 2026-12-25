using System.Net;
using System.Net.Sockets;
using AutoLoginNet.Hosts;
using AutoLoginNet.Network;
using AutoLoginNet.SniFix;

namespace AutoLoginNet.Configuration;

/// <summary>配置问题的严重程度。</summary>
public enum ConfigIssueSeverity
{
    /// <summary>不影响运行，但值得提醒用户（列表为空、条目重复等）。</summary>
    Warning = 0,

    /// <summary>会导致对应功能异常，需要修正。</summary>
    Error = 1,
}

/// <summary>一条配置问题。</summary>
/// <param name="FileName">出问题的配置文件（只含文件名）。</param>
/// <param name="Field">字段路径，例如 auth.port。</param>
/// <param name="Message">中文说明，可直接展示给用户。</param>
/// <param name="Severity">严重程度。</param>
public sealed record ConfigIssue(string FileName, string Field, string Message, ConfigIssueSeverity Severity);

/// <summary>配置体检结果。</summary>
public sealed class ConfigCheckReport
{
    /// <summary>没有任何问题的空结果。</summary>
    public static ConfigCheckReport Empty { get; } = new(Array.Empty<ConfigIssue>());

    public ConfigCheckReport(IReadOnlyList<ConfigIssue> issues)
        => Issues = issues ?? Array.Empty<ConfigIssue>();

    /// <summary>全部问题，按检查顺序排列。</summary>
    public IReadOnlyList<ConfigIssue> Issues { get; }

    /// <summary>是否存在任何问题。</summary>
    public bool HasIssues => Issues.Count > 0;

    /// <summary>错误数量。</summary>
    public int ErrorCount => Issues.Count(issue => issue.Severity == ConfigIssueSeverity.Error);

    /// <summary>警告数量。</summary>
    public int WarningCount => Issues.Count(issue => issue.Severity == ConfigIssueSeverity.Warning);

    /// <summary>给界面直接展示的一句话结论。</summary>
    public string Summary => Issues.Count == 0
        ? "配置检查通过，未发现问题"
        : $"配置检查发现 {ErrorCount} 个错误、{WarningCount} 个警告";
}

/// <summary>
/// 配置体检：只读地检查 AppOptions 的字段是否合法，不修改配置、不写文件。
/// 数值范围与 AppOptions.Normalize 保持一致，避免出现「体检说没问题、运行时却被夹取」的情况。
/// </summary>
public static class ConfigValidator
{
    private const string AuthFileName = "auth.yaml";
    private const string AppFileName = "app.yaml";
    private const string DnsFileName = "dns.yaml";
    private const string HostsFileName = "hosts.yaml";
    private const string SniFixFileName = "sni-fix.yaml";
    private const string ToolsFileName = "tools.yaml";

    private const int MaxHostNameLength = 253;
    private const int MaxLabelLength = 63;

    /// <summary>检查整份配置，返回全部问题。</summary>
    public static ConfigCheckReport Validate(AppOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var issues = new List<ConfigIssue>(8);

        CheckAuth(options.Auth ?? new AuthOptions(), issues);
        CheckProbes(options.Probes ?? new ProbeOptions(), issues);
        CheckDns(options.Dns?.Providers ?? new List<DnsProvider>(), issues);
        CheckHosts(options.Hosts?.Entries ?? new List<HostsEntry>(), issues);
        CheckSniFix(options.SniFix ?? new SniFixOptions(), issues);
        CheckTools(options.Tools ?? new ToolsOptions(), issues);
        CheckApp(
            options.Logging ?? new LoggingOptions(),
            options.Startup ?? new StartupOptions(),
            issues);

        return issues.Count == 0 ? ConfigCheckReport.Empty : new ConfigCheckReport(issues);
    }

    /// <summary>认证服务器地址、端口、登录路径与超时。</summary>
    private static void CheckAuth(AuthOptions auth, List<ConfigIssue> issues)
    {
        string host = Trim(auth.Host);
        if (!IsIpLiteral(host) && !IsHostName(host))
        {
            issues.Add(new ConfigIssue(
                AuthFileName,
                "auth.host",
                $"认证服务器地址「{host}」既不是 IP 也不是合法主机名",
                ConfigIssueSeverity.Error));
        }

        CheckRange(issues, AuthFileName, "auth.port", auth.Port, 1, 65535, "认证服务器端口");
        CheckRange(issues, AuthFileName, "auth.httpTimeoutSeconds", auth.HttpTimeoutSeconds, 1, 120, "HTTP 超时（秒）");

        // 空路径是允许的：运行时 BuildLoginUri 会回落到默认登录路径；
        // 缺前导 / 也只是写法问题（BuildLoginUri 会自动补上），因此记 Warning 而不是 Error
        string loginPath = Trim(auth.LoginPath);
        if (loginPath.Length > 0 && !loginPath.StartsWith('/'))
        {
            issues.Add(new ConfigIssue(
                AuthFileName,
                "auth.loginPath",
                $"登录路径「{loginPath}」建议以 / 开头（运行时会自动补上）",
                ConfigIssueSeverity.Warning));
        }
    }

    /// <summary>校园网探测地址与外网探测目标。</summary>
    private static void CheckProbes(ProbeOptions probes, List<ConfigIssue> issues)
    {
        if (!IsHttpUrl(probes.CampusProbeUrl))
        {
            issues.Add(new ConfigIssue(
                AuthFileName,
                "probes.campusProbeUrl",
                $"校园网探测地址「{Trim(probes.CampusProbeUrl)}」不是合法的 http/https 地址",
                ConfigIssueSeverity.Error));
        }

        string externalHost = Trim(probes.ExternalProbeHost);
        if (!IsIpLiteral(externalHost) && !IsHostName(externalHost))
        {
            issues.Add(new ConfigIssue(
                AuthFileName,
                "probes.externalProbeHost",
                $"外网探测主机「{externalHost}」既不是 IP 也不是合法主机名",
                ConfigIssueSeverity.Error));
        }

        CheckRange(issues, AuthFileName, "probes.campusProbeTimeoutMs", probes.CampusProbeTimeoutMs, 200, 30000, "校园网探测超时（毫秒）");
        CheckRange(issues, AuthFileName, "probes.externalProbeTimeoutMs", probes.ExternalProbeTimeoutMs, 200, 30000, "外网探测超时（毫秒）");
        CheckRange(issues, AuthFileName, "probes.externalFallbackTcpPort", probes.ExternalFallbackTcpPort, 1, 65535, "回退 TCP 探测端口");
    }

    /// <summary>DNS 提供商列表：地址必须是 IP，空列表与重复地址只给警告。</summary>
    private static void CheckDns(List<DnsProvider> providers, List<ConfigIssue> issues)
    {
        if (providers.Count == 0)
        {
            issues.Add(new ConfigIssue(
                DnsFileName,
                "dns.providers",
                "没有配置任何 DNS 提供商，运行时会回落到内置列表",
                ConfigIssueSeverity.Warning));
            return;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (DnsProvider? provider in providers)
        {
            if (provider is null)
            {
                issues.Add(new ConfigIssue(DnsFileName, "dns.providers", "提供商列表里有空条目", ConfigIssueSeverity.Warning));
                continue;
            }

            string name = Trim(provider.Name);
            string label = name.Length == 0 ? "未命名提供商" : name;
            string primary = Trim(provider.Primary);

            if (!IsIpLiteral(primary))
            {
                issues.Add(new ConfigIssue(
                    DnsFileName,
                    "dns.providers.primary",
                    $"{label} 的首选地址「{primary}」不是合法 IP",
                    ConfigIssueSeverity.Error));
            }
            else if (!seen.Add(primary))
            {
                issues.Add(new ConfigIssue(
                    DnsFileName,
                    "dns.providers.primary",
                    $"{label} 的首选地址 {primary} 重复出现",
                    ConfigIssueSeverity.Warning));
            }

            string backup = Trim(provider.Backup);
            if (backup.Length > 0 && !IsIpLiteral(backup))
            {
                issues.Add(new ConfigIssue(
                    DnsFileName,
                    "dns.providers.backup",
                    $"{label} 的备选地址「{backup}」不是合法 IP",
                    ConfigIssueSeverity.Error));
            }
        }
    }

    /// <summary>hosts 映射：地址必须是 IP，域名必须合法，重复域名只给警告。</summary>
    private static void CheckHosts(List<HostsEntry> entries, List<ConfigIssue> issues)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (HostsEntry? entry in entries)
        {
            if (entry is null)
            {
                issues.Add(new ConfigIssue(HostsFileName, "hosts.entries", "映射列表里有空条目", ConfigIssueSeverity.Warning));
                continue;
            }

            string ip = Trim(entry.IpAddress);
            string hostName = Trim(entry.HostName);

            bool ipValid = IsIpLiteral(ip);
            if (!ipValid)
            {
                issues.Add(new ConfigIssue(
                    HostsFileName,
                    "hosts.entries.ipAddress",
                    $"条目「{hostName}」的地址「{ip}」不是合法 IP",
                    ConfigIssueSeverity.Error));
            }

            if (!IsHostName(hostName))
            {
                issues.Add(new ConfigIssue(
                    HostsFileName,
                    "hosts.entries.hostName",
                    $"条目「{hostName}」的域名不合法",
                    ConfigIssueSeverity.Error));
            }
            else if (ipValid)
            {
                // hosts 允许同一域名分别配置 IPv4 与 IPv6（A / AAAA 各一条），只有同族重复才提示
                IPAddress.TryParse(ip, out IPAddress? address);
                if (!seen.Add($"{hostName}|{address?.AddressFamily}"))
                {
                    issues.Add(new ConfigIssue(
                        HostsFileName,
                        "hosts.entries.hostName",
                        $"域名 {hostName} 重复出现，后面的条目会覆盖前面的",
                        ConfigIssueSeverity.Warning));
                }
            }
        }
    }

    /// <summary>SNI 修复：分组域名、UDP 伪装参数与 UDP DNS 参数。</summary>
    private static void CheckSniFix(SniFixOptions sniFix, List<ConfigIssue> issues)
    {
        CheckSniGroups(sniFix.Groups, issues);

        SniFixUuOptions uu = sniFix.Uu ?? new SniFixUuOptions();
        CheckRange(issues, SniFixFileName, "sni-fix.uu.tcpChunkSize", uu.TcpChunkSize, 1, 1460, "TCP 首包拆分粒度（字节）");
        CheckRange(issues, SniFixFileName, "sni-fix.uu.tcpChunkDelayMs", uu.TcpChunkDelayMs, 0, 1000, "TCP 分段等待（毫秒）");
        CheckRange(issues, SniFixFileName, "sni-fix.uu.udpProbePort", uu.UdpProbePort, 1, 65535, "UDP 节点探测端口");

        foreach (int port in uu.TcpPorts ?? new List<int>())
        {
            if (port is < 1 or > 65535)
            {
                issues.Add(new ConfigIssue(
                    SniFixFileName,
                    "sni-fix.uu.tcpPorts",
                    $"需要拆分的 TCP 端口 {port} 超出 1-65535",
                    ConfigIssueSeverity.Error));
            }
        }

        foreach (string? ip in uu.HostIps ?? new List<string>())
        {
            if (!IsIpLiteral(ip))
            {
                issues.Add(new ConfigIssue(
                    SniFixFileName,
                    "sni-fix.uu.hostIps",
                    $"UU 服务器地址「{Trim(ip)}」不是合法 IP",
                    ConfigIssueSeverity.Error));
            }
        }

        SniFixUdpDnsOptions udpDns = sniFix.UdpDns ?? new SniFixUdpDnsOptions();
        foreach (string? server in udpDns.Servers ?? new List<string>())
        {
            if (!IsIpLiteral(server))
            {
                issues.Add(new ConfigIssue(
                    SniFixFileName,
                    "sni-fix.udpDns.servers",
                    $"UDP DNS 服务器地址「{Trim(server)}」不是合法 IP",
                    ConfigIssueSeverity.Error));
            }
        }

        CheckRange(issues, SniFixFileName, "sni-fix.udpDns.timeoutMs", udpDns.TimeoutMs, 100, 10000, "单台服务器查询超时（毫秒）");
        CheckRange(issues, SniFixFileName, "sni-fix.udpDns.cacheSeconds", udpDns.CacheSeconds, 0, 3600, "DNS 缓存时长（秒）");
    }

    /// <summary>SNI 修复的分组域名表。</summary>
    private static void CheckSniGroups(Dictionary<string, SniFixGroupOptions>? groups, List<ConfigIssue> issues)
    {
        if (groups is null)
        {
            return;
        }

        foreach ((string key, SniFixGroupOptions group) in groups)
        {
            string groupKey = Trim(key);
            if (SniFixTargets.TryParseKey(groupKey) is null)
            {
                issues.Add(new ConfigIssue(
                    SniFixFileName,
                    "sni-fix.groups",
                    $"未知的分组键名「{groupKey}」，该分组不会生效",
                    ConfigIssueSeverity.Warning));
            }

            if (group?.Domains is null)
            {
                continue;
            }

            string domainsField = $"sni-fix.groups.{groupKey}.domains";
            foreach (SniFixDomain? domain in group.Domains)
            {
                if (domain is null)
                {
                    issues.Add(new ConfigIssue(SniFixFileName, domainsField, $"分组 {groupKey} 的域名列表里有空条目", ConfigIssueSeverity.Warning));
                    continue;
                }

                string host = Trim(domain.Host);
                if (!IsHostName(host) || !host.Contains('.', StringComparison.Ordinal))
                {
                    issues.Add(new ConfigIssue(
                        SniFixFileName,
                        domainsField,
                        $"分组 {groupKey} 的域名「{host}」不合法（应为含点的域名）",
                        ConfigIssueSeverity.Error));
                }

                string fallback = Trim(domain.FallbackIp);
                if (fallback.Length > 0 && !IsIpLiteral(fallback))
                {
                    issues.Add(new ConfigIssue(
                        SniFixFileName,
                        $"sni-fix.groups.{groupKey}.fallbackIp",
                        $"域名 {host} 的兜底地址「{fallback}」不是合法 IP",
                        ConfigIssueSeverity.Error));
                }

                if (domain.PreferFallbackIp && fallback.Length == 0)
                {
                    issues.Add(new ConfigIssue(
                        SniFixFileName,
                        $"sni-fix.groups.{groupKey}.preferFallbackIp",
                        $"域名 {host} 设置了 preferFallbackIp，但没有填写 fallbackIp",
                        ConfigIssueSeverity.Error));
                }
            }
        }
    }

    /// <summary>工具页外链与诊断目标。</summary>
    private static void CheckTools(ToolsOptions tools, List<ConfigIssue> issues)
    {
        if (!IsHttpUrl(tools.CampusSpeedTestUrl))
        {
            issues.Add(new ConfigIssue(
                ToolsFileName,
                "tools.campusSpeedTestUrl",
                $"校内测速地址「{Trim(tools.CampusSpeedTestUrl)}」不是合法的 http/https 地址",
                ConfigIssueSeverity.Error));
        }

        if (!IsHttpUrl(tools.InternetSpeedTestUrl))
        {
            issues.Add(new ConfigIssue(
                ToolsFileName,
                "tools.internetSpeedTestUrl",
                $"外网测速地址「{Trim(tools.InternetSpeedTestUrl)}」不是合法的 http/https 地址",
                ConfigIssueSeverity.Error));
        }

        foreach (string? target in tools.PingTargets ?? new List<string>())
        {
            if (!IsIpLiteral(target) && !IsHostName(target))
            {
                issues.Add(new ConfigIssue(
                    ToolsFileName,
                    "tools.pingTargets",
                    $"诊断目标「{Trim(target)}」既不是 IP 也不是合法主机名",
                    ConfigIssueSeverity.Error));
            }
        }
    }

    /// <summary>app.yaml：日志滚动与启动策略的数值范围。</summary>
    private static void CheckApp(LoggingOptions logging, StartupOptions startup, List<ConfigIssue> issues)
    {
        CheckRange(issues, AppFileName, "logging.maxFileSizeMb", logging.MaxFileSizeMb, 1, 512, "单个日志文件上限（MB）");
        CheckRange(issues, AppFileName, "logging.retainedFileCount", logging.RetainedFileCount, 1, 50, "保留的日志份数");
        CheckRange(issues, AppFileName, "logging.inMemoryCapacity", logging.InMemoryCapacity, 100, 10000, "内存日志条数");

        CheckRange(issues, AppFileName, "startup.networkReadyMaxRetries", startup.NetworkReadyMaxRetries, 1, 300, "网络就绪重试次数");
        CheckRange(issues, AppFileName, "startup.networkReadyRetryDelayMs", startup.NetworkReadyRetryDelayMs, 100, 60000, "网络就绪重试间隔（毫秒）");
        CheckRange(issues, AppFileName, "startup.healthCheckIntervalMinutes", startup.HealthCheckIntervalMinutes, 0, 240, "后台巡检间隔（分钟）");
        CheckRange(issues, AppFileName, "startup.loginRetryCount", startup.LoginRetryCount, 0, 10, "登录重试次数");
        CheckRange(issues, AppFileName, "startup.loginRetryDelaySeconds", startup.LoginRetryDelaySeconds, 1, 300, "登录重试间隔（秒）");
    }

    /// <summary>数值越界检查：严重程度固定为错误。</summary>
    private static void CheckRange(
        List<ConfigIssue> issues,
        string fileName,
        string field,
        int value,
        int min,
        int max,
        string description)
    {
        if (value < min || value > max)
        {
            issues.Add(new ConfigIssue(
                fileName,
                field,
                $"{description}应在 {min}-{max} 之间，当前为 {value}",
                ConfigIssueSeverity.Error));
        }
    }

    /// <summary>只接受完整的 IP 字面量（IPAddress.TryParse 会把 10.1 这类简写也解析成 IPv4，这里一并排除）。</summary>
    private static bool IsIpLiteral(string? value)
    {
        string text = Trim(value);
        if (text.Length == 0 || !IPAddress.TryParse(text, out IPAddress? address))
        {
            return false;
        }

        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => text.Count(c => c == '.') == 3,
            AddressFamily.InterNetworkV6 => text.Contains(':'),
            _ => false,
        };
    }

    /// <summary>主机名 / 域名：只允许 ASCII 字母、数字、连字符与点，逐段校验长度。</summary>
    private static bool IsHostName(string? value)
    {
        string host = Trim(value);
        if (host.Length == 0 || host.Length > MaxHostNameLength)
        {
            return false;
        }

        if (host.StartsWith('.') || host.EndsWith('.'))
        {
            return false;
        }

        // 全由数字和点组成的是 IP 写法：解析不成合法 IP 时不能当成主机名放行
        if (host.All(c => char.IsAsciiDigit(c) || c == '.'))
        {
            return false;
        }

        foreach (string label in host.Split('.'))
        {
            if (label.Length == 0 || label.Length > MaxLabelLength)
            {
                return false;
            }

            if (label.StartsWith('-') || label.EndsWith('-'))
            {
                return false;
            }

            foreach (char c in label)
            {
                if (!char.IsAsciiLetterOrDigit(c) && c != '-')
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>http / https 绝对地址。</summary>
    private static bool IsHttpUrl(string? value)
    {
        string text = Trim(value);
        if (text.Length == 0 || !Uri.TryCreate(text, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        return (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && !string.IsNullOrEmpty(uri.Host);
    }

    private static string Trim(string? value) => value?.Trim() ?? string.Empty;
}
