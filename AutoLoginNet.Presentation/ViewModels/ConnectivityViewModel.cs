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

    /// <summary>执行一次检测，并广播忙碌状态。</summary>
    public async Task<NetworkSnapshot> RefreshAsync(CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        try
        {
            NetworkSnapshot snapshot = await _detector.DetectAsync(cancellationToken);
            Snapshot = snapshot;
            return snapshot;
        }
        finally
        {
            IsBusy = false;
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
        // 否则「已在线」与 CanLogout（依赖 IsOnline）会互相矛盾，注销按钮仍然点不了
        Snapshot = _snapshot with
        {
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
