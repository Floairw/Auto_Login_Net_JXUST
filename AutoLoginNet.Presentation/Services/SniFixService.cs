using AutoLoginNet.Configuration;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Hosts;
using AutoLoginNet.SniFix;

namespace AutoLoginNet.Presentation.Services;

/// <summary>
/// 网络 SNI 修复的本机服务：按开关维护「TLS 分片代理 + UU 协议伪装 + Qoder CN 入口重定向」的生命周期。
/// <para>
/// 职责边界：按分组启动/重启/停止本机代理，并在需要时把 hosts 托管块与代理状态一起改写；
/// 写入走调用方传入的 IHostsFileService（应用清单为 requireAdministrator，进程始终以管理员身份运行）。
/// </para>
/// <para>
/// 各层是互补的：TLS 分片代理处理 443 上的 SNI 阻断；UU 协议伪装处理 8764/8080 等
/// 私有协议与 UDP 节点探测；Qoder CN 入口重定向处理 TCP SYN 即被丢弃、且客户端自行固定 IP 的入口阻断。
/// 后两层依赖 WinDivert 驱动，可能被安全软件拦截，启动失败时记录原因并降级，不影响已可用的部分。
/// </para>
/// <para>
/// 两者都跟随应用进程运行：进程退出即消失，不注册计划任务、不残留后台进程与驱动。
/// </para>
/// </summary>
public sealed class SniFixService : IAsyncDisposable
{
    /// <summary>退出路径等待 hosts 清理的上限：ProcessExit 的时间预算有限，超时就放弃本次移除。</summary>
    private static readonly TimeSpan ExitCleanupTimeout = TimeSpan.FromSeconds(2);

    private readonly AppOptions _options;
    private readonly ILogService _log;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private SniFragmentProxy? _proxy;
    private UuProtocolDisguiser? _disguiser;
    private QoderCnRedirector? _qoderRedirector;
    private IReadOnlyList<SniFixGroup> _activeGroups = Array.Empty<SniFixGroup>();
    private bool _shuttingDown;

    public SniFixService(AppOptions options, ILogService log)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _log = log ?? throw new ArgumentNullException(nameof(log));

        _activeGroups = EnabledGroups;
    }

    /// <summary>配置项是否允许使用该功能（关闭时界面整块隐藏）。</summary>
    public bool FeatureEnabled => _options.SniFix.Enabled;

    /// <summary>代理当前是否在监听。</summary>
    public bool IsRunning => _proxy?.IsRunning == true;

    /// <summary>代理实际监听端口；未运行时为 0（自检用）。</summary>
    public int ListenPort => _proxy?.BoundPort ?? 0;

    /// <summary>代理监听地址（固定为回环地址）。</summary>
    public string ListenAddress => SniFixTargets.ListenAddress;

    /// <summary>已经过代理并做了分片的连接数（用于界面展示）。</summary>
    public long FragmentedConnections => _proxy?.FragmentedConnections ?? 0;

    /// <summary>已接受的客户端连接数（排障用：能区分「客户端没连过来」和「连了但没分片」）。</summary>
    public long AcceptedConnections => _proxy?.AcceptedConnections ?? 0;

    /// <summary>失败关闭的连接数（排障用）。</summary>
    public long FailedConnections => _proxy?.FailedConnections ?? 0;

    /// <summary>协议伪装层是否在拦截（WinDivert）。</summary>
    public bool IsDisguiseRunning => _disguiser?.IsRunning == true;

    /// <summary>WinDivert 驱动文件与服务的实时状态（自检用，每次读取都现查）。</summary>
    public SniDriverStatus DriverStatus => WinDivertDriverLoader.QueryDriverStatus();

    /// <summary>被拆分首包的 UU 私有协议连接数。</summary>
    public long DisguisedTcpConnections => _disguiser?.TcpFragmentedConnections ?? 0;

    /// <summary>已伪装的 UDP 节点探测包数量。</summary>
    public long DisguisedUdpProbes => _disguiser?.UdpProbesOut ?? 0;

    /// <summary>已还原的 UDP 回包数量。</summary>
    public long DisguisedUdpReplies => _disguiser?.UdpRepliesIn ?? 0;

    /// <summary>协议伪装不可用的原因（正常时为 null）。</summary>
    public string? DisguiseError { get; private set; }

    /// <summary>Qoder CN 入口重定向层是否在运行（WinDivert）。</summary>
    public bool IsQoderRedirectRunning => _qoderRedirector?.IsRunning == true;

    /// <summary>Qoder CN 入口重定向已改写的出站报文数。</summary>
    public long QoderRedirectedOutboundPackets => _qoderRedirector?.RewrittenOutboundPackets ?? 0;

    /// <summary>Qoder CN 入口重定向不可用的原因（正常时为 null）。</summary>
    public string? QoderRedirectError { get; private set; }

    /// <summary>设置里的分组开关。</summary>
    public SniFixOptions Settings => _options.SniFix;

    /// <summary>
    /// 当前启用的分组（保持界面固定顺序）。
    /// <para>
    /// 总开关关闭时一律视为没有启用分组：此时代理不会启动，
    /// 若仍按分组开关去写 hosts，域名会被指向没人监听的本机端口，表现为连不上服务器。
    /// </para>
    /// </summary>
    public IReadOnlyList<SniFixGroup> EnabledGroups
        => _options.SniFix.Enabled ? _options.SniFix.GetEnabledGroups() : Array.Empty<SniFixGroup>();

    /// <summary>当前 hosts 托管块应包含的映射规则。</summary>
    public IReadOnlyList<HostsEntry> BuildEntries(IEnumerable<SniFixGroup> groups)
        => SniFixTargets.BuildHostsEntries(_options.SniFix, groups);

    private async Task EnsureProxyCoreAsync(IReadOnlyList<SniFixGroup> groups)
    {
        if (_proxy is { IsRunning: true } && SameGroups(groups, _activeGroups))
        {
            return;
        }

        await StopProxyCoreAsync().ConfigureAwait(false);

        _activeGroups = groups.ToArray();
        if (_options.SniFix.Enabled && groups.Count > 0)
        {
            IReadOnlyList<SniFixDomain> targets = _options.SniFix.GetDomains(groups);
            if (targets.Count > 0)
            {
                // 接管后 hosts 把这些域名指向本机，系统解析器会返回回环地址，只能自带 UDP DNS 查询
                SniFixUdpDnsOptions udpDns = _options.SniFix.UdpDns;
                var proxy = new SniFragmentProxy(
                    targets,
                    _log,
                    dnsServers: udpDns.Servers,
                    dnsTimeoutMs: udpDns.TimeoutMs,
                    dnsCacheSeconds: udpDns.CacheSeconds);
                await proxy.StartAsync().ConfigureAwait(false);
                _proxy = proxy;
                _log.Info($"SNI 修复代理已启动（{groups.Count} 组，{targets.Count} 个域名）", "SNI修复");
            }

            // UU 的私有协议与节点探测需要内核级拦截；只有在启用 UU 分组时才需要
            if (groups.Contains(SniFixGroup.UuAccelerator))
            {
                await StartDisguiserCoreAsync().ConfigureAwait(false);
            }

            // Qoder CN 的解析器直接按被阻断的公网 IP 建连，不经过系统 hosts；用 WinDivert 在网络层改写到可达入口
            if (groups.Contains(SniFixGroup.QoderCn))
            {
                await StartQoderRedirectorCoreAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>停止代理（界面关闭全部分组或退出应用时调用）。</summary>
    public async Task StopAsync()
    {
        await RunExclusiveAsync(async () =>
        {
            _shuttingDown = true;
            _activeGroups = Array.Empty<SniFixGroup>();
            await StopProxyCoreAsync().ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// 按分组一次性完成「启停代理 + 写入/移除 hosts 托管块」，供界面开关与校园网守卫共用。
    /// <para>
    /// 两步必须落在同一把闸内：分步执行时界面与守卫会交错，出现「代理已停、hosts 块还在」的
    /// 中间态，这些域名会指向没人监听的端口。顺序也不能反——先拉起代理，再让域名指向它；
    /// 代理启动失败会直接抛出，此时 hosts 保持原样，由调用方提示用户。
    /// </para>
    /// </summary>
    /// <param name="hosts">hosts 文件服务。</param>
    /// <param name="groups">本次要接管的分组；为空表示停止代理并移除托管块。</param>
    /// <returns>托管块的写入/移除结果。</returns>
    public async Task<HostsApplyResult> ApplyGroupsAsync(IHostsFileService hosts, IReadOnlyList<SniFixGroup> groups)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        ArgumentNullException.ThrowIfNull(groups);

        // 总开关关闭时按「没有分组」处理：此时代理不会启动，写 hosts 只会把域名指向空端口
        IReadOnlyList<SniFixGroup> effective = FeatureEnabled ? groups : Array.Empty<SniFixGroup>();

        return await RunExclusiveAsync(async () =>
        {
            if (_shuttingDown)
            {
                return HostsApplyResult.Failure("程序正在退出，SNI 修复已停止");
            }

            if (effective.Count == 0)
            {
                _activeGroups = Array.Empty<SniFixGroup>();
                await StopProxyCoreAsync().ConfigureAwait(false);
                return await hosts.RemoveBlockAsync(HostsBlocks.SniFix).ConfigureAwait(false);
            }

            await EnsureProxyCoreAsync(effective).ConfigureAwait(false);
            return await hosts.ApplyBlockAsync(HostsBlocks.SniFix, BuildEntries(effective)).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// 启动时把 hosts 托管块与当前分组设置对齐。
    /// <para>
    /// 退出时会移除托管块（代理跟着进程活，进程没了代理就没了），所以每次启动都必须
    /// 按启用的分组把它补回来；否则「关了客户端再打开」之后分组开关看着还是开着的，
    /// hosts 却已经没了，客户端照样连不上。
    /// </para>
    /// </summary>
    public async Task ReconcileHostsAsync(IHostsFileService hosts)
    {
        ArgumentNullException.ThrowIfNull(hosts);

        // 与界面开关共用一把闸：启动对齐还在写 hosts 时用户点开关，两边会各按自己的分组覆盖对方
        await RunExclusiveAsync(() => ReconcileHostsCoreAsync(hosts)).ConfigureAwait(false);
    }

    private async Task ReconcileHostsCoreAsync(IHostsFileService hosts)
    {
        try
        {
            // 退出清理已持闸并置位后，排队中的启动对齐不能再把 hosts 与代理拉回来
            if (_shuttingDown)
            {
                return;
            }

            IReadOnlyList<SniFixGroup> groups = EnabledGroups;
            if (groups.Count == 0)
            {
                await hosts.RemoveBlockAsync(HostsBlocks.SniFix).ConfigureAwait(false);
                return;
            }

            // 顺序不能反：先把代理拉起来，再让域名指向它
            await EnsureProxyCoreAsync(groups).ConfigureAwait(false);

            IReadOnlyList<HostsEntry> entries = BuildEntries(groups);
            HostsApplyResult result = await hosts.ApplyBlockAsync(HostsBlocks.SniFix, entries).ConfigureAwait(false);
            if (!result.Success)
            {
                _log.Warn($"启动时写入 hosts 托管块失败：{result.Message}", "SNI修复");
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"启动时对齐 hosts 托管块失败：{ex.Message}", "SNI修复");
        }
    }

    /// <summary>
    /// 退出前移除 hosts 托管块（可等待版本）。
    /// <para>
    /// 代理跟着本进程活着，进程一退代理就没了；hosts 还指向 127.0.0.2 会让这些域名
    /// 连到没人监听的端口，客户端表现为「连不上服务器」。正常退出路径必须 await 本方法，
    /// 不能把清理只挂在 ProcessExit 上（强杀、崩溃或退出超时都会残留托管块）。
    /// </para>
    /// </summary>
    public async Task RemoveHostsBlockAsync(IHostsFileService hosts)
    {
        ArgumentNullException.ThrowIfNull(hosts);

        try
        {
            await RunExclusiveAsync(async () =>
            {
                // 与启动对齐、界面开关共用一把闸：先置退出标志，再删块，排队中的对齐只会直接返回。
                _shuttingDown = true;
                _activeGroups = Array.Empty<SniFixGroup>();
                HostsApplyResult result = await hosts.RemoveBlockAsync(HostsBlocks.SniFix).ConfigureAwait(false);
                if (!result.Success)
                {
                    _log.Warn($"退出时移除 hosts 托管块失败：{result.Message}", "SNI修复");
                }

                // hosts 块先删除，避免停止 WinDivert 线程耗时导致块残留；代理随后释放，进程退出即消失。
                await StopProxyCoreAsync().ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn($"退出时移除 hosts 托管块异常：{ex.Message}", "SNI修复");
        }
    }

    /// <summary>
    /// <see cref="RemoveHostsBlockAsync"/> 的同步有界兜底：只给 ProcessExit 这类无法 await 的收尾用。
    /// <para>
    /// 底层移除要排队等 hosts 写锁，锁被占着时没有超时；同步阻塞在这里会把进程卡死在退出阶段。
    /// 因此把移除交给线程池执行，最多等 2 秒：超时只写一条 Warn 就返回，残留的托管块
    /// 由下次启动的 <see cref="ReconcileHostsAsync"/> 重新对齐。
    /// </para>
    /// </summary>
    /// <param name="hosts">hosts 文件服务。</param>
    public void RemoveHostsBlockOnExit(IHostsFileService hosts)
    {
        ArgumentNullException.ThrowIfNull(hosts);

        Task removal;
        try
        {
            removal = Task.Run(() => RemoveHostsBlockAsync(hosts));
        }
        catch (Exception ex)
        {
            _log.Warn($"退出时无法启动 hosts 托管块移除：{ex.Message}", "SNI修复");
            return;
        }

        try
        {
            if (!removal.Wait(ExitCleanupTimeout))
            {
                _log.Warn("退出时等待 hosts 托管块移除超过 2 秒，已放弃本次移除；下次启动会重新对齐托管块", "SNI修复");
            }
        }
        catch (Exception ex)
        {
            // 超时或异常都不该让退出流程再抛出去
            _log.Warn($"退出时移除 hosts 托管块未完成：{ex.Message}", "SNI修复");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);

        // 刻意不释放闸：启动时 fire-and-forget 的 ReconcileHostsAsync 或排队中的开关
        // 可能还挂在 WaitAsync 上，SemaphoreSlim 一旦 Dispose，它们会抛 ObjectDisposedException
        // 并因为无人观察而变成静默失败。这里只走 WaitAsync、从不碰 AvailableWaitHandle，
        // 没有非托管句柄需要回收，随进程结束由 GC 接管即可。
    }

    /// <summary>代理生命周期与 hosts 对齐共用一把闸：同一时刻只允许一个改动在跑。</summary>
    private async Task RunExclusiveAsync(Func<Task> action)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await action().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>带返回值的版本：门面方法要把 hosts 结果交回调用方。</summary>
    private async Task<T> RunExclusiveAsync<T>(Func<Task<T>> action)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task StopProxyCoreAsync()
    {
        await StopQoderRedirectorCoreAsync().ConfigureAwait(false);

        // 先停协议伪装：它依赖驱动，异常退出时也不该拖累 TLS 代理的停止流程
        await StopDisguiserCoreAsync().ConfigureAwait(false);

        SniFragmentProxy? proxy = _proxy;
        _proxy = null;
        if (proxy is null)
        {
            return;
        }

        try
        {
            await proxy.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn($"停止 SNI 修复代理失败：{ex.Message}", "SNI修复");
        }
    }

    /// <summary>
    /// 启动协议伪装。失败只降级、不抛出：TLS 层已经能解决登录问题，
    /// 驱动被安全软件拦截时不应该让整个功能不可用。
    /// </summary>
    private async Task StartDisguiserCoreAsync()
    {
        DisguiseError = null;

        try
        {
            _disguiser ??= new UuProtocolDisguiser(_log, _options.SniFix.Uu.ToDisguiseOptions());
            await _disguiser.StartAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            DisguiseError = ex.Message;
            _log.Warn($"UU 协议伪装不可用，仅保留 TLS 分片：{ex.Message}", "SNI修复");
        }
    }

    private async Task StopDisguiserCoreAsync()
    {
        UuProtocolDisguiser? disguiser = _disguiser;
        _disguiser = null;
        if (disguiser is null)
        {
            return;
        }

        try
        {
            await disguiser.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn($"停止 UU 协议伪装失败：{ex.Message}", "SNI修复");
        }
    }

    /// <summary>
    /// 启动 Qoder CN 入口重定向。失败只降级并记录原因，不阻断已有代理与 hosts 流程。
    /// </summary>
    private async Task StartQoderRedirectorCoreAsync()
    {
        QoderRedirectError = null;

        try
        {
            string? configuredTarget = _options.SniFix.GetDomains(SniFixGroup.QoderCn)
                .FirstOrDefault(d => string.Equals(d.Host, "gateway.qoder.com.cn", StringComparison.OrdinalIgnoreCase))?.FallbackIp;
            string targetIp = string.IsNullOrWhiteSpace(configuredTarget)
                ? QoderCnRedirector.DefaultTargetAddress
                : configuredTarget.Trim();
            _qoderRedirector ??= new QoderCnRedirector(_log, targetIp);
            await _qoderRedirector.StartAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            QoderRedirectError = ex.Message;
            _log.Warn($"Qoder CN 入口重定向不可用：{ex.Message}", "SNI修复");
        }
    }

    private async Task StopQoderRedirectorCoreAsync()
    {
        QoderCnRedirector? redirector = _qoderRedirector;
        _qoderRedirector = null;
        if (redirector is null)
        {
            return;
        }

        try
        {
            await redirector.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn($"停止 Qoder CN 入口重定向失败：{ex.Message}", "SNI修复");
        }
    }

    private static bool SameGroups(IReadOnlyList<SniFixGroup> left, IReadOnlyList<SniFixGroup> right)
        => left.Count == right.Count && left.Order().SequenceEqual(right.Order());
}
