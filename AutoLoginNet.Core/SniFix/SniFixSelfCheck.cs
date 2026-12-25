using AutoLoginNet.Configuration;
using AutoLoginNet.Hosts;

namespace AutoLoginNet.SniFix;

/// <summary>自检项的状态。</summary>
public enum SniCheckStatus
{
    /// <summary>正常。</summary>
    Ok,

    /// <summary>可以继续使用，但配置或环境与预期不一致。</summary>
    Warning,

    /// <summary>功能当前不可用。</summary>
    Error,
}

/// <summary>一条自检结果。</summary>
/// <param name="Name">检查项名称。</param>
/// <param name="Status">结论。</param>
/// <param name="Detail">说明：正常时描述现状，异常时说明原因与影响。</param>
public sealed record SniCheckItem(string Name, SniCheckStatus Status, string Detail);

/// <summary>一次自检的完整报告。</summary>
/// <param name="Items">按固定顺序排列的检查项。</param>
public sealed record SniCheckReport(IReadOnlyList<SniCheckItem> Items)
{
    /// <summary>摘要，例如「4 项通过，1 项警告」；全部项都通过时只输出通过数。</summary>
    public string Summary
    {
        get
        {
            int ok = Items.Count(item => item.Status == SniCheckStatus.Ok);
            int warning = Items.Count(item => item.Status == SniCheckStatus.Warning);
            int error = Items.Count(item => item.Status == SniCheckStatus.Error);

            var parts = new List<string>(3);
            if (ok > 0)
            {
                parts.Add($"{ok} 项通过");
            }

            if (warning > 0)
            {
                parts.Add($"{warning} 项警告");
            }

            if (error > 0)
            {
                parts.Add($"{error} 项错误");
            }

            return parts.Count == 0 ? "无检查项" : string.Join("，", parts);
        }
    }
}

/// <summary>分片代理的运行时状态，由调用方通过委托提供。</summary>
/// <param name="IsRunning">是否正在监听。</param>
/// <param name="ListenAddress">监听地址。</param>
/// <param name="ListenPort">实际监听端口。</param>
public sealed record SniProxyStatus(
    bool IsRunning,
    string ListenAddress = SniFixTargets.ListenAddress,
    int ListenPort = SniFixTargets.ListenPort);

/// <summary>hosts 托管块的当前状态，由调用方通过委托提供。</summary>
/// <param name="State">块状态。</param>
/// <param name="EntryCount">块内实际条目数。</param>
public sealed record SniHostsBlockState(HostsState State, int EntryCount);

/// <summary>WinDivert 驱动的文件与服务状态，由调用方通过委托提供。</summary>
/// <param name="FileExists">程序目录下是否存在 WinDivert64.sys。</param>
/// <param name="ServiceInstalled">系统里是否注册了 WinDivert 服务。</param>
/// <param name="ServiceRunning">服务是否处于运行状态。</param>
/// <param name="Detail">查询失败时的简短原因，便于排障。</param>
public sealed record SniDriverStatus(
    bool FileExists,
    bool ServiceInstalled,
    bool ServiceRunning,
    string Detail = "");

/// <summary>
/// SNI 修复自检：只做判断，不启停代理、不写 hosts、不加载驱动、不调用 sc/netstat。
/// 外部状态全部由构造函数注入的委托提供，因此可以在没有驱动、没有管理员权限的环境里完整跑一遍。
/// 单项检查抛异常时该项记 Error，其余检查继续执行：自检本身不能因为某一项查不到而整体失败。
/// </summary>
public sealed class SniFixSelfCheck
{
    /// <summary>检查项：配置的分组与域名表。</summary>
    public const string ConfigCheckName = "分组与域名表";

    /// <summary>检查项：分片代理是否在运行。</summary>
    public const string ProxyCheckName = "分片代理";

    /// <summary>检查项：监听端口能否连上。</summary>
    public const string PortCheckName = "监听端口可达性";

    /// <summary>检查项：hosts 托管块。</summary>
    public const string HostsCheckName = "hosts 托管块";

    /// <summary>检查项：WinDivert 驱动服务。</summary>
    public const string DriverCheckName = "WinDivert 驱动";

    /// <summary>单个域名段的最大长度。</summary>
    private const int MaxLabelLength = 63;

    /// <summary>完整域名的最大长度。</summary>
    private const int MaxDomainLength = 253;

    /// <summary>报错时最多列出的域名个数，避免说明过长。</summary>
    private const int MaxReportedDomains = 3;

    private readonly SniFixOptions _options;
    private readonly Func<SniProxyStatus> _queryProxyStatus;
    private readonly Func<string, int, CancellationToken, Task<bool>> _probePortAsync;
    private readonly Func<SniHostsBlockState> _queryHostsBlock;
    private readonly Func<SniDriverStatus> _queryDriverStatus;

    /// <summary>注入配置与各状态查询委托，构造自检器。</summary>
    /// <param name="options">SNI 修复配置。</param>
    /// <param name="queryProxyStatus">查询分片代理状态（是否运行、监听地址与端口）。</param>
    /// <param name="probePortAsync">对监听地址与端口做一次 TCP 连接探测，能连上返回 true。</param>
    /// <param name="queryHostsBlock">查询 hosts 托管块的状态与条目数。</param>
    /// <param name="queryDriverStatus">查询 WinDivert 驱动文件与服务的状态。</param>
    public SniFixSelfCheck(
        SniFixOptions options,
        Func<SniProxyStatus> queryProxyStatus,
        Func<string, int, CancellationToken, Task<bool>> probePortAsync,
        Func<SniHostsBlockState> queryHostsBlock,
        Func<SniDriverStatus> queryDriverStatus)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _queryProxyStatus = queryProxyStatus ?? throw new ArgumentNullException(nameof(queryProxyStatus));
        _probePortAsync = probePortAsync ?? throw new ArgumentNullException(nameof(probePortAsync));
        _queryHostsBlock = queryHostsBlock ?? throw new ArgumentNullException(nameof(queryHostsBlock));
        _queryDriverStatus = queryDriverStatus ?? throw new ArgumentNullException(nameof(queryDriverStatus));
    }

    /// <summary>依次执行全部检查项并返回报告；单项异常不影响其余检查。</summary>
    /// <param name="cancellationToken">取消令牌；取消时抛出 <see cref="OperationCanceledException"/>。</param>
    public async Task<SniCheckReport> RunAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<SniFixGroup> groups = GetEnabledGroups();

        var checks = new List<(string Name, Func<Task<SniCheckItem>> Body)>
        {
            (ConfigCheckName, () => Task.FromResult(CheckConfig(groups))),
            (ProxyCheckName, () => Task.FromResult(CheckProxy(groups))),
            (PortCheckName, () => CheckPortAsync(cancellationToken)),
            (HostsCheckName, () => Task.FromResult(CheckHosts(groups))),
            (DriverCheckName, () => Task.FromResult(CheckDriver(groups))),
        };

        var items = new List<SniCheckItem>(checks.Count);
        foreach ((string name, Func<Task<SniCheckItem>> body) in checks)
        {
            items.Add(await GuardAsync(name, body, cancellationToken).ConfigureAwait(false));
        }

        return new SniCheckReport(items);
    }

    /// <summary>启用分组；总开关关闭时视为没有启用分组，与 SniFixService 的判定保持一致。</summary>
    private IReadOnlyList<SniFixGroup> GetEnabledGroups()
        => _options.Enabled ? _options.GetEnabledGroups() : Array.Empty<SniFixGroup>();

    /// <summary>执行单项检查：异常收敛为该项的 Error，取消除外。</summary>
    private static async Task<SniCheckItem> GuardAsync(
        string name,
        Func<Task<SniCheckItem>> body,
        CancellationToken cancellationToken)
    {
        try
        {
            return await body().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SniCheckItem(name, SniCheckStatus.Error, $"检查失败：{ex.Message}");
        }
    }

    private SniCheckItem CheckConfig(IReadOnlyList<SniFixGroup> groups)
    {
        // 未启用是用户的正常选择，不是配置问题：只说明现状，不给出警告
        if (!_options.Enabled)
        {
            return new SniCheckItem(ConfigCheckName, SniCheckStatus.Ok,
                "SNI 修复总开关已关闭，功能未启用（属正常）");
        }

        if (groups.Count == 0)
        {
            return new SniCheckItem(ConfigCheckName, SniCheckStatus.Ok,
                "未启用任何分组，SNI 修复不会生效（属正常）");
        }

        string groupText = string.Join("、", groups.Select(SniFixTargets.GetDisplayName));
        IReadOnlyList<SniFixDomain> domains = _options.GetDomains(groups);
        if (domains.Count == 0)
        {
            return new SniCheckItem(ConfigCheckName, SniCheckStatus.Error,
                $"已启用分组（{groupText}），但域名表为空，代理不会启动");
        }

        string[] invalid = domains
            .Where(domain => !IsValidDomainName(domain.Host))
            .Select(domain => string.IsNullOrWhiteSpace(domain.Host) ? "(空)" : domain.Host)
            .ToArray();
        if (invalid.Length > 0)
        {
            return new SniCheckItem(ConfigCheckName, SniCheckStatus.Error,
                $"域名表中有 {invalid.Length} 个非法域名：{DescribeDomains(invalid)}");
        }

        string[] emptyGroups = groups
            .Where(group => _options.GetDomains(group).Count == 0)
            .Select(SniFixTargets.GetDisplayName)
            .ToArray();
        if (emptyGroups.Length > 0)
        {
            return new SniCheckItem(ConfigCheckName, SniCheckStatus.Warning,
                $"分组 {string.Join("、", emptyGroups)} 已启用，但域名表为空");
        }

        return new SniCheckItem(ConfigCheckName, SniCheckStatus.Ok,
            $"启用 {groups.Count} 个分组（{groupText}），共 {domains.Count} 个域名");
    }

    private SniCheckItem CheckProxy(IReadOnlyList<SniFixGroup> groups)
    {
        SniProxyStatus status = _queryProxyStatus();

        if (!status.IsRunning)
        {
            return groups.Count > 0
                ? new SniCheckItem(ProxyCheckName, SniCheckStatus.Error,
                    $"配置要求开启（{groups.Count} 个分组），但分片代理未运行，域名会指向没人监听的本机端口")
                : new SniCheckItem(ProxyCheckName, SniCheckStatus.Ok,
                    "分片代理未运行（未启用分组，属正常）");
        }

        if (groups.Count == 0)
        {
            return new SniCheckItem(ProxyCheckName, SniCheckStatus.Warning,
                $"分片代理在 {status.ListenAddress}:{status.ListenPort} 运行，但未启用任何分组");
        }

        return new SniCheckItem(ProxyCheckName, SniCheckStatus.Ok,
            $"正在监听 {status.ListenAddress}:{status.ListenPort}");
    }

    private async Task<SniCheckItem> CheckPortAsync(CancellationToken cancellationToken)
    {
        SniProxyStatus status = _queryProxyStatus();
        if (!status.IsRunning)
        {
            return new SniCheckItem(PortCheckName, SniCheckStatus.Ok, "代理未运行，跳过端口探测");
        }

        string endpoint = $"{status.ListenAddress}:{status.ListenPort}";
        bool reachable = await _probePortAsync(status.ListenAddress, status.ListenPort, cancellationToken)
            .ConfigureAwait(false);

        return reachable
            ? new SniCheckItem(PortCheckName, SniCheckStatus.Ok, $"{endpoint} 可以连接")
            : new SniCheckItem(PortCheckName, SniCheckStatus.Error,
                $"{endpoint} 无法连接：代理声称在运行，但端口探测失败（检查端口占用或代理是否已异常退出）");
    }

    private SniCheckItem CheckHosts(IReadOnlyList<SniFixGroup> groups)
    {
        SniHostsBlockState block = _queryHostsBlock();

        if (groups.Count == 0)
        {
            // 未启用时只对「确有残留块」告警：读不到 hosts（Unknown）与功能无关，不应算问题
            return block.State is HostsState.Applied or HostsState.Outdated
                ? new SniCheckItem(HostsCheckName, SniCheckStatus.Warning,
                    $"未启用分组，但 hosts 托管块仍有残留（{block.EntryCount} 条），应移除")
                : new SniCheckItem(HostsCheckName, SniCheckStatus.Ok, "未启用分组，未接管 hosts（属正常）");
        }

        if (block.State == HostsState.NotApplied)
        {
            return new SniCheckItem(HostsCheckName, SniCheckStatus.Warning,
                "已启用分组，但 hosts 托管块不存在，域名不会指向本机代理");
        }

        if (block.State == HostsState.Unknown)
        {
            return new SniCheckItem(HostsCheckName, SniCheckStatus.Warning,
                "无法读取 hosts 文件，托管块状态未知");
        }

        int expected = SniFixTargets.BuildHostsEntries(_options, groups).Count;
        if (block.EntryCount != expected)
        {
            return new SniCheckItem(HostsCheckName, SniCheckStatus.Warning,
                $"托管块有 {block.EntryCount} 条映射，期望 {expected} 条（重新启用功能可自动对齐）");
        }

        return block.State == HostsState.Outdated
            ? new SniCheckItem(HostsCheckName, SniCheckStatus.Warning, "托管块存在但内容已被改动")
            : new SniCheckItem(HostsCheckName, SniCheckStatus.Ok, $"托管块已写入 {block.EntryCount} 条映射");
    }

    private SniCheckItem CheckDriver(IReadOnlyList<SniFixGroup> groups)
    {
        // WinDivert 同时承载 UU 协议伪装与 Qoder CN 入口重定向，只在对应分组启用时检查
        bool uuEnabled = groups.Contains(SniFixGroup.UuAccelerator);
        bool qoderEnabled = groups.Contains(SniFixGroup.QoderCn);
        if (!uuEnabled && !qoderEnabled)
        {
            return new SniCheckItem(DriverCheckName, SniCheckStatus.Ok, "未启用 UU 加速器或 Qoder CN 分组，跳过驱动检查");
        }

        string feature = (uuEnabled, qoderEnabled) switch
        {
            (true, true) => "UU 协议伪装与 Qoder CN 入口重定向",
            (true, false) => "UU 加速器分组的协议伪装",
            _ => "Qoder CN 入口重定向",
        };

        SniDriverStatus status = _queryDriverStatus();

        // 只看文件不够：安全软件常允许文件落地却拦住服务安装或驱动加载，文件在而服务起不来时伪装层必然失败
        if (!status.FileExists)
        {
            return new SniCheckItem(DriverCheckName, SniCheckStatus.Error,
                $"程序目录下缺少 WinDivert64.sys，可能被安全软件删除或隔离，{feature}无法启动");
        }

        if (!status.ServiceInstalled)
        {
            return new SniCheckItem(DriverCheckName, SniCheckStatus.Error,
                $"驱动服务未安装，可能被安全软件拦截，{feature}无法启动" + DescribeDriverDetail(status));
        }

        if (!status.ServiceRunning)
        {
            return new SniCheckItem(DriverCheckName, SniCheckStatus.Error,
                $"驱动服务未运行，可能被安全软件拦截或启动失败，{feature}无法启动" + DescribeDriverDetail(status));
        }

        return new SniCheckItem(DriverCheckName, SniCheckStatus.Ok,
            $"驱动 {WinDivertDriverLoader.ServiceName} 已安装并正在运行");
    }

    /// <summary>把驱动查询的简短原因拼到说明之后；没有原因时返回空串。</summary>
    private static string DescribeDriverDetail(SniDriverStatus status)
        => string.IsNullOrWhiteSpace(status.Detail) ? string.Empty : $"（{status.Detail}）";

    /// <summary>完整域名（至少两段），每段 1..63 个字母数字或连字符，且不以连字符开头结尾。</summary>
    private static bool IsValidDomainName(string host)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Length > MaxDomainLength)
        {
            return false;
        }

        string[] labels = host.Split('.');
        if (labels.Length < 2)
        {
            return false;
        }

        foreach (string label in labels)
        {
            if (label.Length == 0 || label.Length > MaxLabelLength)
            {
                return false;
            }

            if (label[0] == '-' || label[^1] == '-')
            {
                return false;
            }

            foreach (char c in label)
            {
                bool allowed = c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-';
                if (!allowed)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>拼接受限个数的域名，超出部分用「等」省略。</summary>
    private static string DescribeDomains(IReadOnlyList<string> domains)
    {
        int take = Math.Min(domains.Count, MaxReportedDomains);
        string joined = string.Join("、", domains.Take(take));
        return domains.Count > take ? joined + " 等" : joined;
    }
}
