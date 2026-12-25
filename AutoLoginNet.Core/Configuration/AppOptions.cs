using AutoLoginNet.Updates;

namespace AutoLoginNet.Configuration;

/// <summary>
/// 应用配置根对象。由 6 个 YAML 文件聚合而成：
/// auth.yaml（认证 + 探测）、app.yaml（日志 + 启动）、dns.yaml（DNS 优选）、
/// hosts.yaml（校内域名解析）、sni-fix.yaml（游戏平台 SNI 修复）、tools.yaml（工具）。
/// </summary>
public sealed class AppOptions
{
    public AuthOptions Auth { get; set; } = new();

    public ProbeOptions Probes { get; set; } = new();

    public LoggingOptions Logging { get; set; } = new();

    public StartupOptions Startup { get; set; } = new();

    /// <summary>更新检查（app.yaml 的 update 段）。</summary>
    public UpdateOptions Update { get; set; } = new();

    public ToolsOptions Tools { get; set; } = new();

    /// <summary>DNS 优选的提供商列表。</summary>
    public DnsOptions Dns { get; set; } = new();

    /// <summary>校内域名解析（hosts 注入）。</summary>
    public HostsOptions Hosts { get; set; } = new();

    /// <summary>游戏平台 SNI 修复（分组开关 + 域名表）。</summary>
    public SniFixOptions SniFix { get; set; } = new();

    /// <summary>
    /// 创建一份独立的深拷贝：嵌套对象、列表、字典与条目都不与当前实例共享引用。
    /// <para>保存设置前在副本上编辑，保存失败时不会污染正在运行的配置。</para>
    /// </summary>
    public AppOptions Clone() => AppOptionsCopier.Clone(this);

    /// <summary>
    /// 用另一份配置覆盖当前实例的全部内容，同时保留当前实例及其嵌套配置对象的引用，
    /// 让已经持有它们的服务立即读到新值。列表整体替换而不是原地修改。
    /// </summary>
    /// <param name="source">来源配置。</param>
    public void CopyFrom(AppOptions source) => AppOptionsCopier.CopyInto(source, this);

    /// <summary>
    /// 登录接口的绝对地址（不含查询串）。
    /// </summary>
    public Uri BuildLoginUri()
    {
        string path = Auth.LoginPath.Trim();
        if (string.IsNullOrEmpty(path))
        {
            path = "/eportal/portal/login";
        }
        if (!path.StartsWith('/'))
        {
            path = "/" + path;
        }

        var builder = new UriBuilder(Uri.UriSchemeHttp, Auth.Host, Auth.Port, path);
        return builder.Uri;
    }

    /// <summary>
    /// 登录请求的查询串（不含前导 <c>?</c>），已对账号与密码做 URL 编码。
    /// <para>
    /// 实测结论：本校园网 ePortal 的 <c>/eportal/portal/login</c> <b>只从查询串读取账号</b>，
    /// 完全不解析 POST body（把账号放在 body 里会得到「无法获取用户认证账号！」）。
    /// 密码同样需要出现在查询串中，否则返回「无法获取用户认证密码！」。
    /// 因此这里把两者都编码进查询串——这是服务器端的既有约定，客户端没有别的选择。
    /// </para>
    /// <para>
    /// 由此带来的风险由其他层收敛：日志写入前会把 <c>user_password</c> 脱敏，
    /// 且该请求仅发往校园网内网的明文 HTTP 门户。
    /// </para>
    /// </summary>
    public string BuildLoginQuery(string account, string password)
    {
        var pairs = new List<KeyValuePair<string, string>>(6)
        {
            new("callback", Auth.LoginCallback),
            new("login_method", "1"),
            new("user_account", account),
            new("user_password", password),
            new("jsVersion", Auth.JsVersion),
            new("terminal_type", "1"),
        };

        return string.Join(
            '&',
            pairs.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
    }

    /// <summary>修正越界或非法的配置值，保证运行时不会因配置写错而崩溃。</summary>
    public void Normalize()
    {
        Auth ??= new AuthOptions();
        Probes ??= new ProbeOptions();
        Logging ??= new LoggingOptions();
        Startup ??= new StartupOptions();
        Update ??= new UpdateOptions();
        Tools ??= new ToolsOptions();
        Dns ??= new DnsOptions();
        Hosts ??= new HostsOptions();
        SniFix ??= new SniFixOptions();

        Auth.Host = string.IsNullOrWhiteSpace(Auth.Host) ? "10.17.8.18" : Auth.Host.Trim();
        Auth.Port = Math.Clamp(Auth.Port, 1, 65535);
        Auth.LoginPath = string.IsNullOrWhiteSpace(Auth.LoginPath) ? "/eportal/portal/login" : Auth.LoginPath.Trim();
        Auth.LoginCallback = string.IsNullOrWhiteSpace(Auth.LoginCallback) ? "dr1003" : Auth.LoginCallback.Trim();
        Auth.JsVersion = string.IsNullOrWhiteSpace(Auth.JsVersion) ? "4.1.3" : Auth.JsVersion.Trim();
        Auth.HttpTimeoutSeconds = Math.Clamp(Auth.HttpTimeoutSeconds, 1, 120);

        Probes.CampusProbeUrl = string.IsNullOrWhiteSpace(Probes.CampusProbeUrl)
            ? $"http://{Auth.Host}/"
            : Probes.CampusProbeUrl.Trim();
        Probes.CampusProbeTimeoutMs = Math.Clamp(Probes.CampusProbeTimeoutMs, 200, 30000);
        Probes.ExternalProbeHost = string.IsNullOrWhiteSpace(Probes.ExternalProbeHost)
            ? "baidu.com"
            : Probes.ExternalProbeHost.Trim();
        Probes.ExternalProbeTimeoutMs = Math.Clamp(Probes.ExternalProbeTimeoutMs, 200, 30000);
        Probes.ExternalFallbackTcpPort = Math.Clamp(Probes.ExternalFallbackTcpPort, 1, 65535);

        Logging.MaxFileSizeMb = Math.Clamp(Logging.MaxFileSizeMb, 1, 512);
        Logging.RetainedFileCount = Math.Clamp(Logging.RetainedFileCount, 1, 50);
        Logging.InMemoryCapacity = Math.Clamp(Logging.InMemoryCapacity, 100, 10000);

        Startup.NetworkReadyMaxRetries = Math.Clamp(Startup.NetworkReadyMaxRetries, 1, 300);
        Startup.NetworkReadyRetryDelayMs = Math.Clamp(Startup.NetworkReadyRetryDelayMs, 100, 60000);
        Startup.HealthCheckIntervalMinutes = Math.Clamp(Startup.HealthCheckIntervalMinutes, 0, 240);
        Startup.LoginRetryCount = Math.Clamp(Startup.LoginRetryCount, 0, 10);
        Startup.LoginRetryDelaySeconds = Math.Clamp(Startup.LoginRetryDelaySeconds, 1, 300);

        if (Update.Channel is not (UpdateChannel.Stable or UpdateChannel.Beta))
        {
            Update.Channel = UpdateChannel.Stable;
        }

        Tools.InternetSpeedTestUrl = string.IsNullOrWhiteSpace(Tools.InternetSpeedTestUrl)
            ? "http://wangsuceshi.bmcx.com"
            : Tools.InternetSpeedTestUrl.Trim();
        Tools.CampusSpeedTestUrl = string.IsNullOrWhiteSpace(Tools.CampusSpeedTestUrl)
            ? "http://speedtest.jxust.edu.cn"
            : Tools.CampusSpeedTestUrl.Trim();
        Tools.PingTargets = (Tools.PingTargets ?? new List<string>())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (Tools.PingTargets.Count == 0)
        {
            Tools.PingTargets = ToolsOptions.CreateDefaultPingTargets();
        }

        // DNS 提供商需剔除缺失地址的条目，避免界面出现空行
        Dns.Providers = (Dns.Providers ?? new List<Network.DnsProvider>())
            .Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Primary))
            .Select(p => new Network.DnsProvider(
                p.Name?.Trim() ?? string.Empty,
                p.Primary.Trim(),
                p.Backup?.Trim() ?? string.Empty))
            .DistinctBy(p => p.Primary, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (Dns.Providers.Count == 0)
        {
            Dns.Providers = DnsOptions.CreateDefaultProviders();
        }

        // hosts 规则需剔除非法 IP 与空域名，避免写入无效行
        Hosts.Entries = (Hosts.Entries ?? new List<Hosts.HostsEntry>())
            .Where(e => e is { IsValidIp: true } && !string.IsNullOrWhiteSpace(e.HostName))
            .Select(e => e with { HostName = e.HostName.Trim(), Comment = e.Comment?.Trim() ?? string.Empty })
            .ToList();

        if (Hosts.Entries.Count == 0)
        {
            Hosts.Entries = HostsOptions.CreateDefaultEntries();
        }

        // 内置规则在版本升级后可能新增。已保存的 hosts.yaml 会整组覆盖默认值，
        // 于是新增的内置规则在老用户机器上永远不出现。这里把「用户配置里没有的内置规则」补进来：
        //   * 用户在界面里改过注释或地址的内置规则不会被覆盖（判重按 IP+域名，不看注释）；
        //   * 用户自己加的规则一律保留（即便域名同样以 jxust.edu.cn 结尾）；
        //   * 完全自定义过的用户不会被塞进一堆内置规则——只有新增的内置规则会被补上。
        var builtIn = HostsOptions.CreateDefaultEntries();
        var existing = new HashSet<string>(
            Hosts.Entries.Select(e => $"{e.IpAddress}|{e.HostName}"),
            StringComparer.OrdinalIgnoreCase);
        var missing = builtIn
            .Where(e => existing.Add($"{e.IpAddress}|{e.HostName}"))
            .ToList();

        if (missing.Count > 0)
        {
            // 复制后整体替换，不原地 AddRange：后台（hosts 托管块）可能正在枚举
            // 同一份列表，原地增删会让那次枚举抛「集合已修改」。
            var merged = new List<Hosts.HostsEntry>(Hosts.Entries);
            merged.AddRange(missing);
            Hosts.Entries = merged;
        }

        // SNI 修复：补齐缺失分组、过滤非法域名、补进版本升级后新增的内置域名
        SniFix.Normalize();
    }
}

/// <summary>更新检查选项（app.yaml 的 update 段）。</summary>
public sealed class UpdateOptions
{
    /// <summary>更新通道：stable 只检查正式版，beta 包含预发布。</summary>
    public UpdateChannel Channel { get; set; } = UpdateChannel.Stable;
}
