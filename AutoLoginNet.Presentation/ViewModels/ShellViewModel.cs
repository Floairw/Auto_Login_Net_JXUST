using AutoLoginNet.Network;
using AutoLoginNet.Presentation.Mvvm;
using AutoLoginNet.Presentation.Services;

namespace AutoLoginNet.Presentation.ViewModels;

/// <summary>
/// 外壳视图模型：集中维护页面键、侧栏状态、忙碌态、托盘网卡菜单数据与托盘常驻重试状态。
/// 页面类型与 Win32/WinUI 操作仍由主窗口负责，本类不引用任何 WinUI 类型。
/// </summary>
public sealed class ShellViewModel : ObservableObject
{
    /// <summary>页面键与标题的对应表；键的顺序与侧栏菜单一致。</summary>
    private static readonly Dictionary<string, string> Pages = new(StringComparer.Ordinal)
    {
        ["dashboard"] = "首页",
        ["network"] = "网络工具",
        ["logs"] = "运行日志",
        ["settings"] = "设置",
    };

    /// <summary>
    /// 把托盘图标设为任务栏常驻的重试间隔。系统是懒创建 NotifyIconSettings 条目的
    /// （用户第一次打开「^」之后才出现），所以只能轮询。
    /// </summary>
    private static readonly TimeSpan TrayPromotionRetryInterval = TimeSpan.FromSeconds(15);

    /// <summary>15 秒一轮的重试最多盯 10 分钟，之后改成 30 分钟一轮（用户可能过很久才点开「^」）。</summary>
    private const int TrayPromotionQuickAttempts = 40;

    /// <summary>勤快期之后的轮询间隔：每次只是读一遍注册表，但没必要每 5 分钟一次。</summary>
    private static readonly TimeSpan TrayPromotionSlowInterval = TimeSpan.FromMinutes(30);

    private readonly IAppServices _services;
    private readonly AdapterSwitchService _adapterSwitch;
    private readonly ConnectivityViewModel _connectivity;
    private readonly ITrayShellHost? _trayHost;

    private string _currentPageKey = "dashboard";
    private string _paneStatusText;
    private bool _isBusy;
    private IReadOnlyList<AdapterInfo> _trayAdapters = Array.Empty<AdapterInfo>();
    private string _preferredAdapterName = string.Empty;

    private bool _trayHintShown;
    private bool _trayHintPending;
    private int _trayPromotionAttempts;
    private bool _trayPromotionSettled;
    private TimeSpan _trayPromotionInterval = TrayPromotionRetryInterval;

    /// <summary>构造外壳视图模型，初始化侧栏状态并订阅连接状态变化。</summary>
    /// <param name="services">组合根服务；用于写界面侧日志。</param>
    /// <param name="connectivity">进程级连接状态实例（首页与侧栏共用）。</param>
    /// <param name="adapterSwitch">上网网卡切换服务，由主窗口传入，视图模型内部不再新建。</param>
    /// <param name="trayHost">托盘宿主；为空时托盘相关操作全部按不可用处理。</param>
    public ShellViewModel(
        IAppServices services,
        ConnectivityViewModel connectivity,
        AdapterSwitchService adapterSwitch,
        ITrayShellHost? trayHost = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _connectivity = connectivity ?? throw new ArgumentNullException(nameof(connectivity));
        _adapterSwitch = adapterSwitch ?? throw new ArgumentNullException(nameof(adapterSwitch));
        _trayHost = trayHost;

        _paneStatusText = connectivity.ShortStatus;

        // 侧栏状态与首页共用同一个模型：首页检测完成后侧栏文字立即跟着更新
        connectivity.StatusChanged += (_, text) => PaneStatusText = text;
    }

    /// <summary>页面切换通知：参数为页面键；具体页面类型由主窗口映射。</summary>
    public event EventHandler<string>? PageChanged;

    /// <summary>侧栏状态文字变化通知（主窗口据此更新 PaneStatusText 控件）。</summary>
    public event EventHandler<string>? PaneStatusChanged;

    /// <summary>当前页面键。</summary>
    public string CurrentPageKey
    {
        get => _currentPageKey;
        private set => SetProperty(ref _currentPageKey, value);
    }

    /// <summary>侧栏状态文字（对应原主窗口直接设置的 PaneStatusText）。</summary>
    public string PaneStatusText
    {
        get => _paneStatusText;
        private set
        {
            if (SetProperty(ref _paneStatusText, value))
            {
                PaneStatusChanged?.Invoke(this, value);
            }
        }
    }

    /// <summary>全局忙碌指示条是否显示（对应原主窗口的 BusyBar）。</summary>
    public bool IsBusy
    {
        get => _isBusy;
        set => SetProperty(ref _isBusy, value);
    }

    /// <summary>托盘右键菜单「上网网卡」的候选列表；打开菜单时按需刷新。</summary>
    public IReadOnlyList<AdapterInfo> TrayAdapters
    {
        get => _trayAdapters;
        private set => SetProperty(ref _trayAdapters, value);
    }

    /// <summary>当前偏好的网卡名称；空字符串表示自动选择。</summary>
    public string PreferredAdapterName
    {
        get => _preferredAdapterName;
        private set => SetProperty(ref _preferredAdapterName, value);
    }

    /// <summary>连接状态模型（保留给需要直接读取快照的调用方）。</summary>
    public ConnectivityViewModel Connectivity => _connectivity;

    /// <summary>托盘常驻重试的当前间隔。</summary>
    public TimeSpan TrayPromotionInterval => _trayPromotionInterval;

    /// <summary>
    /// 切换到指定页面键并广播 <see cref="PageChanged"/>；键不存在时不改变当前页面。
    /// 同一页面重复导航也会广播，由主窗口按页面类型是否相同决定是否重建页面。
    /// </summary>
    /// <returns>页面键有效并已广播时返回 true。</returns>
    public bool NavigateTo(string key)
    {
        if (string.IsNullOrEmpty(key) || !Pages.ContainsKey(key))
        {
            return false;
        }

        CurrentPageKey = key;
        PageChanged?.Invoke(this, key);
        return true;
    }

    /// <summary>刷新托盘菜单数据：候选网卡与当前偏好（打开右键菜单时调用）。</summary>
    public void RefreshTrayAdapters()
    {
        TrayAdapters = _adapterSwitch.ListAdapters();
        PreferredAdapterName = _adapterSwitch.PreferredName;
    }

    /// <summary>
    /// 托盘菜单切换上网网卡。
    /// <para>
    /// 服务本身已把业务失败收敛成结果；这里只兜底 async void 链路上意外漏出的异常，
    /// 保证调用方总能拿到结果、不会因异常中断菜单回调。
    /// </para>
    /// </summary>
    public async Task<AdapterSwitchResult> SwitchAdapterAsync(string? name)
    {
        try
        {
            return await _adapterSwitch.SwitchAsync(name);
        }
        catch (Exception ex)
        {
            _services.Log.Error($"托盘切换上网网卡异常：{ex}", "界面");
            return new AdapterSwitchResult(false, $"切换上网网卡失败：{ex.Message}");
        }
    }

    /// <summary>首次最小化时是否先说明托盘图标的位置。</summary>
    public bool ShouldHintBeforeHiding()
    {
        if (_trayHintShown || _trayHintPending || _trayHost is null || !_trayHost.IsTrayAvailable)
        {
            return false;
        }

        // 顺手再试一次：用户可能刚点开过「^」，系统这时才建出设置条目
        if (PromoteTrayIcon() == TrayPromotionOutcome.Promoted)
        {
            // 图标已经显示在任务栏上，不需要再解释
            return false;
        }

        _trayHintShown = true;
        _trayHintPending = true;
        return true;
    }

    /// <summary>弹一次「图标在右下角」的说明，确认后再把窗口收进托盘。</summary>
    public async Task ShowTrayHintThenHideAsync()
    {
        try
        {
            if (_trayHost is not null)
            {
                await _trayHost.ShowTrayHintAsync();
            }

            Log("已在首次最小化时提示托盘图标的位置");
        }
        catch (Exception ex)
        {
            Log($"托盘提示对话框打开失败：{ex.Message}");
        }
        finally
        {
            _trayHintPending = false;
            _trayHost?.HideToTray();
        }
    }

    /// <summary>尝试把托盘图标设为任务栏常驻，并记录结果（每次运行只记一次日志）。</summary>
    public TrayPromotionOutcome PromoteTrayIcon()
    {
        if (_trayHost is null)
        {
            return TrayPromotionOutcome.NotListed;
        }

        TrayPromotionOutcome state = _trayHost.TryPromoteToTaskbar();

        if (state == TrayPromotionOutcome.Promoted && !_trayPromotionSettled)
        {
            _trayPromotionSettled = true;
            Log("已把托盘图标设为任务栏常驻显示（Windows 11 默认会把它折叠进右下角的「^」）");
        }
        else if (state == TrayPromotionOutcome.Hidden && !_trayPromotionSettled)
        {
            // 值为 0 表示用户自己关掉过，尊重用户的系统设置
            _trayPromotionSettled = true;
            Log("托盘图标当前折叠在任务栏「^」里（用户关闭过常驻显示），不再自动改动");
        }

        return state;
    }

    /// <summary>启动托盘常驻重试前的判断：需要重试时复位计数并返回 true。</summary>
    public bool BeginPromotionRetry()
    {
        if (_trayHost is null)
        {
            return false;
        }

        if (PromoteTrayIcon() != TrayPromotionOutcome.NotListed)
        {
            return false;
        }

        _trayPromotionAttempts = 0;
        _trayPromotionInterval = TrayPromotionRetryInterval;
        return true;
    }

    /// <summary>
    /// 托盘常驻重试的一次心跳；返回 false 表示应停止重试。
    /// <paramref name="intervalChanged"/> 为 true 时调用方把定时器间隔改为 <see cref="TrayPromotionInterval"/>。
    /// </summary>
    public bool OnTrayPromotionTick(out bool intervalChanged)
    {
        intervalChanged = false;
        _trayPromotionAttempts++;

        if (PromoteTrayIcon() != TrayPromotionOutcome.NotListed)
        {
            return false;
        }

        // 前 10 分钟勤快点；用户可能很久之后才第一次点开「^」，之后降到 30 分钟一次
        if (_trayPromotionAttempts == TrayPromotionQuickAttempts)
        {
            _trayPromotionInterval = TrayPromotionSlowInterval;
            intervalChanged = true;
        }

        return true;
    }

    /// <summary>托盘菜单里的网卡显示名：过长时截断，避免菜单超出屏幕。</summary>
    public static string FormatAdapterLabel(string display)
        => display.Length > 48 ? display[..47] + "…" : display;

    /// <summary>写界面侧日志；启动早期或退出阶段日志服务可能不可用，失败不向外抛。</summary>
    private void Log(string message)
    {
        try
        {
            _services.Log.Info(message, "界面");
        }
        catch
        {
            // 日志失败不影响界面流程
        }
    }
}

/// <summary>托盘常驻设置的尝试结果。</summary>
public enum TrayPromotionOutcome
{
    /// <summary>系统尚未记录本图标，稍后可重试。</summary>
    NotListed,

    /// <summary>已设为任务栏常驻。</summary>
    Promoted,

    /// <summary>用户关闭过常驻显示，不再自动改动。</summary>
    Hidden,
}

/// <summary>
/// 托盘宿主：Win32 的托盘图标操作留在窗口侧，外壳视图模型只维护重试与提示状态。
/// </summary>
public interface ITrayShellHost
{
    /// <summary>托盘图标是否已经出现在通知区域。</summary>
    bool IsTrayAvailable { get; }

    /// <summary>尝试把图标设为任务栏常驻。</summary>
    TrayPromotionOutcome TryPromoteToTaskbar();

    /// <summary>把窗口藏进托盘。</summary>
    void HideToTray();

    /// <summary>弹出「图标在右下角」的说明对话框。</summary>
    Task ShowTrayHintAsync();
}
