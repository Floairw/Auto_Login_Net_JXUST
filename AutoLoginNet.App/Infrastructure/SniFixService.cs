using AutoLoginNet.Configuration;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Hosts;
using AutoLoginNet.SniFix;

namespace AutoLoginNet.App.Infrastructure;

/// <summary>
/// 游戏平台 SNI 修复的本机服务：按开关维护「TLS 分片代理 + UU 协议伪装」的生命周期。
/// <para>
/// 职责边界：只负责「按启用分组启动/重启/停止本机代理」与读取设置；
/// hosts 托管块由调用方直接写入（应用清单为 requireAdministrator，进程始终以管理员身份运行）。
/// </para>
/// <para>
/// 两层是互补的：TLS 分片代理处理 443 上的 SNI 阻断；UU 协议伪装处理 8764/8080 等
/// 私有协议与 UDP 节点探测。后者依赖 WinDivert 驱动，可能被安全软件拦截，
/// 因此启动失败时降级为「仅 TLS 层」，不影响已可用的部分。
/// </para>
/// <para>
/// 两者都跟随应用进程运行：进程退出即消失，不注册计划任务、不残留后台进程与驱动。
/// </para>
/// </summary>
public sealed class SniFixService : IAsyncDisposable
{
    private readonly UiSettingsStore _settings;
    private readonly ILogService _log;
    private readonly bool _featureEnabled;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private SniFragmentProxy? _proxy;
    private UuProtocolDisguiser? _disguiser;
    private IReadOnlyList<SniFixGroup> _activeGroups = Array.Empty<SniFixGroup>();

    public SniFixService(AppOptions options, UiSettingsStore settings, ILogService log)
    {
        ArgumentNullException.ThrowIfNull(options);
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _log = log ?? throw new ArgumentNullException(nameof(log));

        _featureEnabled = options.Tools.EnableSniFixFeature;
        _activeGroups = ReadEnabledGroups();
    }

    /// <summary>配置项是否允许使用该功能（关闭时界面整块隐藏）。</summary>
    public bool FeatureEnabled => _featureEnabled;

    /// <summary>代理当前是否在监听。</summary>
    public bool IsRunning => _proxy?.IsRunning == true;

    /// <summary>已经过代理并做了分片的连接数（用于界面展示）。</summary>
    public long FragmentedConnections => _proxy?.FragmentedConnections ?? 0;

    /// <summary>已接受的客户端连接数（排障用：能区分「客户端没连过来」和「连了但没分片」）。</summary>
    public long AcceptedConnections => _proxy?.AcceptedConnections ?? 0;

    /// <summary>失败关闭的连接数（排障用）。</summary>
    public long FailedConnections => _proxy?.FailedConnections ?? 0;

    /// <summary>协议伪装层是否在拦截（WinDivert）。</summary>
    public bool IsDisguiseRunning => _disguiser?.IsRunning == true;

    /// <summary>被拆分首包的 UU 私有协议连接数。</summary>
    public long DisguisedTcpConnections => _disguiser?.TcpFragmentedConnections ?? 0;

    /// <summary>已伪装的 UDP 节点探测包数量。</summary>
    public long DisguisedUdpProbes => _disguiser?.UdpProbesOut ?? 0;

    /// <summary>已还原的 UDP 回包数量。</summary>
    public long DisguisedUdpReplies => _disguiser?.UdpRepliesIn ?? 0;

    /// <summary>协议伪装不可用的原因（正常时为 null）。</summary>
    public string? DisguiseError { get; private set; }

    /// <summary>设置里的分组开关。</summary>
    public SniFixSettings Settings => _settings.Current.SniFix;

    /// <summary>当前启用的分组（保持界面固定顺序）。</summary>
    public IReadOnlyList<SniFixGroup> EnabledGroups => ReadEnabledGroups();

    /// <summary>当前 hosts 托管块应包含的映射规则。</summary>
    public IReadOnlyList<HostsEntry> BuildEntries(IEnumerable<SniFixGroup> groups)
        => SniFixTargets.BuildHostsEntries(groups);

    /// <summary>启动时调用：有启用的分组就把代理拉起来；失败只记日志，不影响应用启动。</summary>
    public void StartInBackground()
    {
        if (!_featureEnabled || EnabledGroups.Count == 0)
        {
            return;
        }

        _ = StartIfEnabledAsync();
    }

    /// <summary>按设置启动代理（失败只记日志）。</summary>
    public async Task StartIfEnabledAsync()
    {
        try
        {
            await EnsureProxyAsync(EnabledGroups).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Error($"SNI 修复代理启动失败：{ex.Message}", "SNI修复");
        }
    }

    /// <summary>
    /// 让代理按给定分组运行：分组集合不变且已在运行则什么都不做，
    /// 否则先停旧的再按新目标启动。启动失败会向上抛，由界面提示用户。
    /// </summary>
    public async Task EnsureProxyAsync(IReadOnlyList<SniFixGroup> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_proxy is { IsRunning: true } && SameGroups(groups, _activeGroups))
            {
                return;
            }

            await StopProxyCoreAsync().ConfigureAwait(false);

            _activeGroups = groups.ToArray();
            if (_featureEnabled && groups.Count > 0)
            {
                IReadOnlyList<SniFixDomain> targets = SniFixTargets.GetDomains(groups);
                if (targets.Count > 0)
                {
                    var proxy = new SniFragmentProxy(targets, _log);
                    await proxy.StartAsync().ConfigureAwait(false);
                    _proxy = proxy;
                    _log.Info($"SNI 修复代理已启动（{groups.Count} 组，{targets.Count} 个域名）", "SNI修复");
                }

                // UU 的私有协议与节点探测需要内核级拦截；只有在启用 UU 分组时才需要
                if (groups.Contains(SniFixGroup.UuAccelerator))
                {
                    await StartDisguiserCoreAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>停止代理（界面关闭全部分组或退出应用时调用）。</summary>
    public async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _activeGroups = Array.Empty<SniFixGroup>();
            await StopProxyCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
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

        try
        {
            IReadOnlyList<SniFixGroup> groups = EnabledGroups;
            if (groups.Count == 0)
            {
                await hosts.RemoveBlockAsync(HostsBlocks.SniFix).ConfigureAwait(false);
                return;
            }

            // 顺序不能反：先把代理拉起来，再让域名指向它
            await EnsureProxyAsync(groups).ConfigureAwait(false);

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
            HostsApplyResult result = await hosts.RemoveBlockAsync(HostsBlocks.SniFix).ConfigureAwait(false);
            if (!result.Success)
            {
                _log.Warn($"退出时移除 hosts 托管块失败：{result.Message}", "SNI修复");
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"退出时移除 hosts 托管块异常：{ex.Message}", "SNI修复");
        }
    }

    /// <summary>
    /// <see cref="RemoveHostsBlockAsync"/> 的同步兜底：只给 ProcessExit 这类无法 await 的收尾用。
    /// </summary>
    public void RemoveHostsBlockOnExit(IHostsFileService hosts)
        => RemoveHostsBlockAsync(hosts).GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    private async Task StopProxyCoreAsync()
    {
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
            _disguiser ??= new UuProtocolDisguiser(_log);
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

    private IReadOnlyList<SniFixGroup> ReadEnabledGroups()
    {
        SniFixSettings settings = _settings.Current.SniFix;
        var groups = new List<SniFixGroup>();

        // 界面上 UU 加速器与 UU 远程是同一个开关：两个标志任一为真就同时启用两组，
        // 这样老配置里只开了一个的，行为与合并后的开关一致。
        if (settings.UuRemote || settings.UuAccelerator)
        {
            groups.Add(SniFixGroup.UuRemote);
            groups.Add(SniFixGroup.UuAccelerator);
        }

        if (settings.TencentHttpDns)
        {
            groups.Add(SniFixGroup.TencentHttpDns);
        }

        return groups;
    }

    private static bool SameGroups(IReadOnlyList<SniFixGroup> left, IReadOnlyList<SniFixGroup> right)
        => left.Count == right.Count && left.Order().SequenceEqual(right.Order());
}
