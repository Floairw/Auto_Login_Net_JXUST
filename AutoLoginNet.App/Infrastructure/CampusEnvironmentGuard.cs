using System.ComponentModel;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Hosts;
using AutoLoginNet.Network;
using AutoLoginNet.Presentation.Preferences;
using AutoLoginNet.Presentation.Services;
using AutoLoginNet.Presentation.ViewModels;
using AutoLoginNet.SniFix;

namespace AutoLoginNet.App.Infrastructure;

/// <summary>
/// 校园网环境守卫：检测到不在校园网时暂停「校内域名解析」与「游戏平台 SNI 修复」，
/// 回到校园网后按用户最近一次选择恢复（未记录时回退到离开前的开关状态）。
/// <para>
/// 判定只看「外网可达 + 认证服务器不可达」：这是唯一能确定不在校园网的组合。
/// 两边都不可达通常是断网，不能据此关闭功能；认证服务器可达则说明仍在校园网内（无论是否需要认证）。
/// </para>
/// <para>
/// 只改运行状态，不改配置文件：SNI 分组开关代表用户意图，恢复时按当前配置重新拉起；
/// 校内域名解析没有配置开关，恢复时优先按用户最近一次手动选择（UiSettings）。
/// </para>
/// </summary>
internal sealed class CampusEnvironmentGuard : IDisposable
{
    private readonly ConnectivityViewModel _connectivity;
    private readonly INetworkDetector _detector;
    private readonly IHostsFileService _hosts;
    private readonly SniFixService _sniFix;
    private readonly UiSettingsStore _uiSettings;
    private readonly ILogService _log;
    private readonly NetworkWriteGate _writeGate;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>守卫生命周期取消源；只取消不释放，避免与在飞探测的令牌注册竞争，随进程结束回收。</summary>
    private readonly CancellationTokenSource _lifetimeCts = new();

    /// <summary>暂停前的确认延迟：单次校园探针超时不能直接停掉 hosts 与代理。</summary>
    private static readonly TimeSpan SuspendConfirmDelay = TimeSpan.FromSeconds(2);

    /// <summary>退出前等待在飞切换收尾的上限；超时就不再等，退出不能被卡住。</summary>
    private static readonly TimeSpan QuiesceTimeout = TimeSpan.FromSeconds(2);

    /// <summary>托盘常驻时独立探测网络环境的周期；界面快照可能长期不刷新，不能只靠它的事件。</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    private int _suspendVersion;
    private volatile bool _suspended;
    private bool _campusWasApplied;
    private bool _disposed;

    public CampusEnvironmentGuard(
        ConnectivityViewModel connectivity,
        INetworkDetector detector,
        IHostsFileService hosts,
        SniFixService sniFix,
        UiSettingsStore uiSettings,
        ILogService log,
        NetworkWriteGate? writeGate = null)
    {
        _connectivity = connectivity ?? throw new ArgumentNullException(nameof(connectivity));
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        _hosts = hosts ?? throw new ArgumentNullException(nameof(hosts));
        _sniFix = sniFix ?? throw new ArgumentNullException(nameof(sniFix));
        _uiSettings = uiSettings ?? throw new ArgumentNullException(nameof(uiSettings));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _writeGate = writeGate ?? NetworkWriteGate.Shared;

        _connectivity.PropertyChanged += OnConnectivityChanged;
        _ = PollEnvironmentAsync(_lifetimeCts.Token);
    }

    private void OnConnectivityChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed || e.PropertyName != nameof(ConnectivityViewModel.Snapshot))
        {
            return;
        }

        NetworkSnapshot? snapshot = _connectivity.Snapshot;
        if (snapshot is not null)
        {
            HandleSnapshot(snapshot);
        }
    }

    /// <summary>按一次网络判定安排暂停或恢复；界面通知与周期探测共用。</summary>
    private void HandleSnapshot(NetworkSnapshot snapshot)
    {
        if (_disposed)
        {
            return;
        }

        if (snapshot.IsOutsideCampus)
        {
            // 单次探测可能只是校园探针超时：延迟后再直接探测一次，确认仍在校外才暂停
            if (!_suspended)
            {
                ScheduleSuspend();
            }
        }
        else if (snapshot.Campus.Reachable)
        {
            CancelPendingSuspend();
            _ = RunAsync(ResumeAsync);
        }
    }

    /// <summary>
    /// 周期探测：程序收在托盘或切到别的页面时，Connectivity 快照不会更新，
    /// 由守卫自己定期探测并在离校/回校时执行暂停与恢复。
    /// </summary>
    private async Task PollEnvironmentAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
                if (_disposed)
                {
                    return;
                }

                NetworkSnapshot snapshot;
                try
                {
                    snapshot = await _detector.DetectAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _log.Warn($"校园网环境周期探测失败，下个周期重试：{ex.Message}", "网络");
                    continue;
                }

                HandleSnapshot(snapshot);
            }
        }
        catch (OperationCanceledException)
        {
            // 程序退出：停止周期探测
        }
        catch (Exception ex)
        {
            _log.Warn($"校园网环境周期探测意外退出：{ex.Message}", "网络");
        }
    }

    /// <summary>安排一次延迟确认；重复触发时递增版本，旧的那次自动作废。</summary>
    private void ScheduleSuspend()
    {
        int version = Interlocked.Increment(ref _suspendVersion);
        _ = ConfirmSuspendAsync(version);
    }

    /// <summary>作废尚未执行的延迟确认（已回到校园网或程序退出）。</summary>
    private void CancelPendingSuspend() => Interlocked.Increment(ref _suspendVersion);

    /// <summary>
    /// 延迟后直接探测一次网络环境，确认仍在校外才暂停。
    /// <para>
    /// 不复用 <see cref="ConnectivityViewModel.RefreshAsync"/>：它会写回快照并广播界面事件，
    /// 后台线程上的界面刷新容易引发重入；这里只需要一个判定结果。
    /// </para>
    /// </summary>
    private async Task ConfirmSuspendAsync(int version)
    {
        try
        {
            await Task.Delay(SuspendConfirmDelay, _lifetimeCts.Token).ConfigureAwait(false);

            if (_disposed || version != Volatile.Read(ref _suspendVersion))
            {
                return;
            }

            NetworkSnapshot snapshot = await _detector.DetectAsync(_lifetimeCts.Token).ConfigureAwait(false);
            if (_disposed || version != Volatile.Read(ref _suspendVersion) || !snapshot.IsOutsideCampus)
            {
                return;
            }

            // 等锁期间可能已经回到校园网：进锁后再确认一次，避免刚恢复又被暂停
            await RunAsync(() => ConfirmSuspendCoreAsync(version)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 程序退出：不再暂停
        }
        catch (Exception ex)
        {
            _log.Warn($"校园网环境确认失败，暂不暂停：{ex.Message}", "网络");
        }
    }

    /// <summary>已持有切换锁：再次核对版本后才真正暂停。</summary>
    private async Task ConfirmSuspendCoreAsync(int version)
    {
        if (_disposed || version != Volatile.Read(ref _suspendVersion))
        {
            return;
        }

        await SuspendAsync().ConfigureAwait(false);
    }

    private async Task RunAsync(Func<Task> action)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            await _writeGate.RunAsync(
                async () =>
                {
                    if (_disposed)
                    {
                        return;
                    }

                    await action().ConfigureAwait(false);
                },
                message => _log.Warn(message, "网络")).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn($"校园网环境切换处理失败：{ex.Message}", "网络");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>离开校园网：记录原状态，停代理并移除两个托管块。</summary>
    private async Task SuspendAsync()
    {
        bool firstTime = !_suspended;
        _suspended = true;

        HostsStatusInfo campus = await _hosts
            .GetBlockStatusInfoAsync(HostsBlocks.Campus, _hosts.DefaultEntries)
            .ConfigureAwait(false);
        bool campusApplied = campus.State is HostsState.Applied or HostsState.Outdated;
        _campusWasApplied |= campusApplied;

        if (campusApplied)
        {
            HostsApplyResult removed = await _hosts.RemoveBlockAsync(HostsBlocks.Campus).ConfigureAwait(false);
            if (!removed.Success)
            {
                _log.Warn($"暂停校内域名解析失败：{removed.Message}", "网络");
            }
        }

        // 停代理与移除托管块在同一把闸内完成，避免与界面开关交错出「代理停了、块还在」
        HostsApplyResult sniRemoved = await _sniFix
            .ApplyGroupsAsync(_hosts, Array.Empty<SniFixGroup>())
            .ConfigureAwait(false);
        if (!sniRemoved.Success)
        {
            _log.Warn($"暂停 SNI 修复失败：{sniRemoved.Message}", "网络");
        }

        if (firstTime)
        {
            _log.Warn("检测到当前不在校园网，已暂停校内域名解析与 SNI 修复", "网络");
        }
    }

    /// <summary>回到校园网：按用户最近一次选择恢复（未记录时回退到离开前的状态），不改配置文件。</summary>
    private async Task ResumeAsync()
    {
        if (!_suspended)
        {
            return;
        }

        _suspended = false;

        // 离开期间用户可能手动关掉过 hosts：以偏好为准，避免回到校园网又被强行打开
        bool restoreCampus = _uiSettings.Current.CampusHostsPreferred ?? _campusWasApplied;
        if (restoreCampus)
        {
            HostsApplyResult applied = await _hosts
                .ApplyBlockAsync(HostsBlocks.Campus, _hosts.DefaultEntries)
                .ConfigureAwait(false);
            if (!applied.Success)
            {
                _log.Warn($"恢复校内域名解析失败：{applied.Message}", "网络");
            }
        }

        _campusWasApplied = false;

        // 离开期间用户可能手动关掉了 SNI 开关，恢复必须尊重当前配置；
        // 代理与 hosts 原子恢复，代理启动失败会抛出，由 RunAsync 统一记日志
        if (_sniFix.EnabledGroups.Count > 0)
        {
            await _sniFix.ApplyGroupsAsync(_hosts, _sniFix.EnabledGroups).ConfigureAwait(false);
        }

        _log.Info("已回到校园网，按当前开关状态恢复", "网络");
    }

    /// <summary>
    /// 停止守卫并等待在飞的环境切换收尾。
    /// <para>
    /// 退出清理前必须先调用：守卫只要还活着，一次连通性刷新就可能触发
    /// <see cref="ResumeAsync"/> 重新写入校内托管块并拉起代理，与正在进行的 hosts 清理交错，
    /// 程序退出后托管块就残留在系统 hosts 里（相关域名指向没人监听的 127.0.0.2）。
    /// </para>
    /// </summary>
    public async Task QuiesceAsync()
    {
        // 先置位并取消：新事件不再进入切换；已经在闸里的那一次由下面的等待收尾。
        Dispose();

        if (!await _gate.WaitAsync(QuiesceTimeout).ConfigureAwait(false))
        {
            _log.Warn("退出前等待校园网环境守卫收尾超时", "网络");
            return;
        }

        _gate.Release();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelPendingSuspend();
        try
        {
            _lifetimeCts.Cancel();
        }
        catch (AggregateException)
        {
            // 某个取消回调抛异常不应阻止退出清理
        }
        catch (ObjectDisposedException)
        {
            // 已释放时忽略
        }

        _connectivity.PropertyChanged -= OnConnectivityChanged;
    }
}
