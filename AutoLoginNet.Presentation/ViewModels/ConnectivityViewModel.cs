using AutoLoginNet.Network;

using AutoLoginNet.Presentation.Mvvm;

namespace AutoLoginNet.Presentation.ViewModels;

/// <summary>
/// 全局网络连接状态：外壳侧栏与首页共享同一个实例，
/// 保证两处展示的状态永远一致（旧实现里两处各自探测，状态经常互相矛盾）。
/// </summary>
public sealed class ConnectivityViewModel : ObservableObject
{
    private readonly INetworkDetector _detector;

    private NetworkSnapshot? _snapshot;
    private bool _isBusy;

    /// <summary>并发检测的复用点：后到的调用直接等这一次，避免两次探测先后完成把快照写乱。</summary>
    private readonly object _refreshLock = new();
    private Task<NetworkSnapshot>? _refreshTask;

    public ConnectivityViewModel(INetworkDetector networkDetector)
    {
        _detector = networkDetector ?? throw new ArgumentNullException(nameof(networkDetector));
    }

    /// <summary>状态文本变化通知（供外壳订阅）。</summary>
    public event EventHandler<string>? StatusChanged;

    public NetworkSnapshot? Snapshot
    {
        get => _snapshot;
        private set
        {
            if (SetProperty(ref _snapshot, value))
            {
                OnPropertiesChanged(
                    nameof(HasResult),
                    nameof(Conclusion),
                    nameof(CampusSummary),
                    nameof(ExternalSummary),
                    nameof(RequirementText),
                    nameof(IsOnline));
                StatusChanged?.Invoke(this, ShortStatus);
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public bool HasResult => _snapshot is not null;

    public bool IsOnline => _snapshot?.IsOnline ?? false;

    public string Conclusion => _snapshot?.Conclusion ?? "尚未检测网络环境";

    public string CampusSummary => _snapshot is null ? "—" : _snapshot.Campus.Summary;

    public string ExternalSummary => _snapshot is null ? "—" : _snapshot.External.Summary;

    public string RequirementText => _snapshot?.Requirement switch
    {
        AuthRequirement.Required => "需要认证",
        AuthRequirement.NotRequired => "无需认证",
        AuthRequirement.Unknown => "状态未知",
        _ => "未检测",
    };

    /// <summary>侧栏用的极简状态。</summary>
    public string ShortStatus => _snapshot?.Requirement switch
    {
        AuthRequirement.Required => "待认证",
        AuthRequirement.NotRequired when IsOnline => "已联网",
        AuthRequirement.NotRequired => "非校园网",
        AuthRequirement.Unknown => "网络未知",
        _ => "正在检测网络…",
    };

    /// <summary>执行一次检测，并广播忙碌状态；已有检测在跑时直接复用那一次。</summary>
    public Task<NetworkSnapshot> RefreshAsync(CancellationToken cancellationToken = default)
    {
        TaskCompletionSource<NetworkSnapshot> pending;
        Task<NetworkSnapshot> task;

        lock (_refreshLock)
        {
            if (_refreshTask is { } running)
            {
                return running;
            }

            // 用 RunContinuationsAsynchronously 避免等待者（可能含 UI 线程）在探测线程上同步续跑
            pending = new TaskCompletionSource<NetworkSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            _refreshTask = task = pending.Task;
        }

        _ = RefreshCoreAsync(pending, cancellationToken);
        return task;
    }

    private async Task RefreshCoreAsync(TaskCompletionSource<NetworkSnapshot> pending, CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            NetworkSnapshot snapshot = await _detector.DetectAsync(cancellationToken);
            Snapshot = snapshot;

            Finish();
            pending.TrySetResult(snapshot);
        }
        catch (Exception ex)
        {
            Finish();
            pending.TrySetException(ex);
        }
    }

    /// <summary>探测收尾：先复位忙碌态并让出坑位，再唤醒等待者，否则下一个调用会拿到已完成的旧任务。</summary>
    private void Finish()
    {
        IsBusy = false;
        lock (_refreshLock)
        {
            _refreshTask = null;
        }
    }

    /// <summary>登录成功后同步状态，避免立刻重复检测一次。</summary>
    public void MarkOnline()
    {
        if (_snapshot is null)
        {
            // 开机自启的静默登录发生在界面检测之前，此时还没有快照：
            // 登录既然成功就按「已在线、无需认证」合成一份，
            // 否则登录状态未知会让「注销」按钮一直不可用。
            var signedIn = new ProbeResult("登录结果", true, TimeSpan.Zero, "登录成功", "-");
            Snapshot = new NetworkSnapshot(signedIn, signedIn, AuthRequirement.NotRequired, DateTimeOffset.Now);
            return;
        }

        // 认证成功即意味着外网可用：这里同时把外网标记为可达，
        // 否则「已在线」与 CanLogout（依赖 IsOnline）会互相矛盾，注销按钮仍然点不了。
        // 校园探针可能刚好超时：登录成功也说明认证服务器可达，必须一并修正，
        // 否则 IsOutsideCampus 仍为真，环境守卫会继续暂停 hosts 与 SNI 修复
        Snapshot = _snapshot with
        {
            Campus = _snapshot.Campus with
            {
                Reachable = true,
                Detail = "登录成功",
            },
            External = _snapshot.External with
            {
                Reachable = true,
                Elapsed = TimeSpan.Zero,
                Detail = "登录成功",
            },
            Requirement = AuthRequirement.NotRequired,
            CheckedAt = DateTimeOffset.Now,
        };
    }
}
