using System.ComponentModel;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Hosts;
using AutoLoginNet.Network;
using AutoLoginNet.Presentation.Services;
using AutoLoginNet.Presentation.ViewModels;

namespace AutoLoginNet.App.Infrastructure;

/// <summary>
/// 校园网环境守卫：检测到不在校园网时暂停「校内域名解析」与「游戏平台 SNI 修复」，
/// 回到校园网后按离开前的开关状态恢复。
/// <para>
/// 判定只看「外网可达 + 认证服务器不可达」：这是唯一能确定不在校园网的组合。
/// 两边都不可达通常是断网，不能据此关闭功能；认证服务器可达则说明仍在校园网内（无论是否需要认证）。
/// </para>
/// <para>
/// 只改运行状态，不改配置文件：分组开关仍代表用户意图，恢复时按当前配置重新拉起。
/// </para>
/// </summary>
internal sealed class CampusEnvironmentGuard : IDisposable
{
    private readonly ConnectivityViewModel _connectivity;
    private readonly IHostsFileService _hosts;
    private readonly SniFixService _sniFix;
    private readonly ILogService _log;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private bool _suspended;
    private bool _campusWasApplied;
    private bool _sniWasActive;
    private bool _disposed;

    public CampusEnvironmentGuard(
        ConnectivityViewModel connectivity,
        IHostsFileService hosts,
        SniFixService sniFix,
        ILogService log)
    {
        _connectivity = connectivity ?? throw new ArgumentNullException(nameof(connectivity));
        _hosts = hosts ?? throw new ArgumentNullException(nameof(hosts));
        _sniFix = sniFix ?? throw new ArgumentNullException(nameof(sniFix));
        _log = log ?? throw new ArgumentNullException(nameof(log));

        _connectivity.PropertyChanged += OnConnectivityChanged;
    }

    private void OnConnectivityChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed || e.PropertyName != nameof(ConnectivityViewModel.Snapshot))
        {
            return;
        }

        NetworkSnapshot? snapshot = _connectivity.Snapshot;
        if (snapshot is null)
        {
            return;
        }

        if (snapshot.IsOutsideCampus)
        {
            _ = RunAsync(SuspendAsync);
        }
        else if (snapshot.Campus.Reachable)
        {
            _ = RunAsync(ResumeAsync);
        }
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

            await action().ConfigureAwait(false);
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

        _sniWasActive |= _sniFix.EnabledGroups.Count > 0;
        if (_sniFix.EnabledGroups.Count > 0)
        {
            await _sniFix.StopAsync().ConfigureAwait(false);
            await _sniFix.RemoveHostsBlockAsync(_hosts).ConfigureAwait(false);
        }

        if (firstTime)
        {
            _log.Warn("检测到当前不在校园网，已暂停校内域名解析与 SNI 修复", "网络");
        }
    }

    /// <summary>回到校园网：按离开前是否开启恢复，不改配置文件。</summary>
    private async Task ResumeAsync()
    {
        if (!_suspended)
        {
            return;
        }

        _suspended = false;

        if (_campusWasApplied)
        {
            HostsApplyResult applied = await _hosts
                .ApplyBlockAsync(HostsBlocks.Campus, _hosts.DefaultEntries)
                .ConfigureAwait(false);
            if (!applied.Success)
            {
                _log.Warn($"恢复校内域名解析失败：{applied.Message}", "网络");
            }

            _campusWasApplied = false;
        }

        // 离开期间用户可能手动关掉了 SNI 开关，恢复必须尊重当前配置
        if (_sniWasActive && _sniFix.EnabledGroups.Count > 0)
        {
            await _sniFix.ReconcileHostsAsync(_hosts).ConfigureAwait(false);
        }

        _sniWasActive = false;
        _log.Info("已回到校园网，恢复校内域名解析与 SNI 修复", "网络");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _connectivity.PropertyChanged -= OnConnectivityChanged;
    }
}
