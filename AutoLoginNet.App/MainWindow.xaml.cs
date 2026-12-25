using System.Runtime.InteropServices;
using AutoLoginNet.App.Infrastructure;
using AutoLoginNet.App.UiSupport;
using AutoLoginNet.App.Pages;
using AutoLoginNet.Presentation.ViewModels;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using AutoLoginNet.Hosts;
using Windows.Graphics;

using AutoLoginNet.Presentation.Services;

namespace AutoLoginNet.App;

/// <summary>应用主窗口：NavigationView 外壳 + 页面导航。</summary>
public sealed partial class MainWindow : Window, ITrayShellHost
{
    private const uint WM_SYSCOMMAND = 0x0112;
    private const uint SC_MINIMIZE = 0xF020;
    private const uint WM_QUERYENDSESSION = 0x0011;
    private const uint WM_ENDSESSION = 0x0016;

    /// <summary>窗口子类化标识（同一窗口内的唯一 id，随便取的固定值）。</summary>
    private const uint SubclassId = 0xA11;

    private readonly Dictionary<string, Type> _routes = new(StringComparer.Ordinal)
    {
        ["dashboard"] = typeof(DashboardPage),
        ["network"] = typeof(NetworkPage),
        ["logs"] = typeof(LogsPage),
        ["settings"] = typeof(SettingsPage),
    };

    /// <summary>托盘图标；<c>--autostart</c> 路径也会创建（登录后常驻托盘，不弹窗口）。</summary>
    private readonly TrayIcon? _tray;

    private bool _hiddenToTray;
    private bool _exiting;

    /// <summary>是否已允许真正关闭窗口（退出清理完成后的第二次 Close 才置 true）。</summary>
    private bool _allowClose;
    private IntPtr _hwnd;
    private SubclassProc? _subclassProc;
    private bool _activateRetryHooked;
    private DispatcherQueueTimer? _trayPromotionTimer;

    /// <summary>创建主窗口，并初始化主题、外壳导航、托盘与窗口事件。</summary>
    /// <param name="enableTray">是否创建托盘图标。</param>
    /// <param name="startHidden">是否启动即藏进托盘（开机自启且勾选了「最小化到托盘」时使用）。</param>
    public MainWindow(bool enableTray = true, bool startHidden = false)
    {
        InitializeComponent();

        Title = "校园网认证客户端";
        ConfigureWindow();

        // 应用持久化的主题设置
        Theme = new ThemeService(RootGrid);
        Theme.Apply(ThemeService.Parse(App.Services.UiSettings.Current.Theme));

        // 外壳状态集中在视图模型：导航键、侧栏文字、忙碌态与托盘网卡菜单数据
        Shell = new ShellViewModel(
            App.Services,
            App.Services.Connectivity,
            new AdapterSwitchService(App.Services, App.Services, App.Services),
            this);

        // 侧栏状态与首页共享同一个连接状态模型（进程级实例，见 AppServices.Connectivity）
        Shell.PaneStatusChanged += (_, text) => PaneStatusText.Text = text;

        Nav.SelectedItem = Nav.MenuItems[0];
        Navigate("dashboard");

        // 托盘：左键/双击还原窗口，右键菜单可还原、切换上网网卡或退出
        _tray = enableTray
            ? new TrayIcon(
                "校园网认证客户端",
                ShowFromTray,
                ExitFromTray,
                BuildTrayAdapterMenu,
                OnTrayAdapterSelected)
            : null;

        // Windows 11 默认把新托盘图标折叠进「^」，这里尽力把它改成任务栏常驻显示
        StartTrayPromotionRetry();

        // 拦截「最小化」：标题栏的最小化按钮不再缩到任务栏，而是直接藏进托盘
        InstallMinimizeInterceptor();
        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnAppWindowClosing;
        Closed += OnWindowClosed;

        if (startHidden)
        {
            // 开机自启：登录已在后台完成，窗口直接收进托盘，等用户点托盘图标再显示
            HideToTray();
        }
    }

    /// <summary>主题服务，供设置页调用。</summary>
    public ThemeService Theme { get; }

    /// <summary>托盘图标实例；托盘不可用时为 null。通知服务通过它弹气泡。</summary>
    internal TrayIcon? Tray => _tray;

    /// <summary>外壳视图模型：导航、侧栏状态、忙碌态与托盘网卡菜单数据。</summary>
    public ShellViewModel Shell { get; }

    /// <summary>全局网络连接状态（首页与侧栏共用）。</summary>
    public ConnectivityViewModel Connectivity => Shell.Connectivity;

    /// <summary>显示/隐藏全局忙碌指示条。</summary>
    public void SetBusy(bool busy)
    {
        Shell.IsBusy = busy;
        BusyBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 把窗口显示出来并置于最前。
    /// <para>
    /// 计划任务拉起进程时前台窗口属于别的程序，仅调用 <see cref="Window.Activate"/>
    /// 往往只会让任务栏图标闪烁，因此这里补一次 <c>SetForegroundWindow</c>。
    /// 窗口若正藏在托盘里（第二次启动的重定向激活就是这种情况），先从托盘还原。
    /// </para>
    /// </summary>
    public void BringToForeground()
    {
        if (_hiddenToTray)
        {
            ShowFromTray();
            return;
        }

        try
        {
            AppWindow.Show();
            Activate();

            IntPtr handle = GetWindowHandle();
            if (handle != 0)
            {
                SetForegroundWindow(handle);
            }
        }
        catch
        {
            // 置前失败不影响功能：窗口已由 AppWindow.Show() 显示
        }
    }

    /// <summary>把主窗口藏进系统托盘（任务栏与 Alt+Tab 中都不再出现）。</summary>
    private void HideToTray()
    {
        if (_hiddenToTray)
        {
            return;
        }

        // 托盘不可用时退回普通最小化——否则窗口藏起来就再也点不回来了
        if (_tray is null || !_tray.IsAvailable)
        {
            Log("托盘图标不可用，已改为普通最小化（进程可能处于低完整性级别，或资源管理器还未就绪）");
            MinimizeToTaskbar();
            return;
        }

        try
        {
            AppWindow.Hide();
            _hiddenToTray = true;
        }
        catch
        {
            _hiddenToTray = false;
            MinimizeToTaskbar();
            return;
        }

        Log("已最小化到系统托盘");
    }

    /// <summary>托盘宿主实现：状态由外壳视图模型维护，这里只执行 Win32/WinUI 操作。</summary>
    bool ITrayShellHost.IsTrayAvailable => _tray is not null && _tray.IsAvailable;

    TrayPromotionOutcome ITrayShellHost.TryPromoteToTaskbar() => _tray?.TryPromoteToTaskbar() switch
    {
        TrayPromotionState.Promoted => TrayPromotionOutcome.Promoted,
        TrayPromotionState.Hidden => TrayPromotionOutcome.Hidden,
        _ => TrayPromotionOutcome.NotListed,
    };

    void ITrayShellHost.HideToTray() => HideToTray();

    Task ITrayShellHost.ShowTrayHintAsync() => ShellHelper.ShowMessageAsync(
        RootGrid.XamlRoot,
        "已最小化到系统托盘",
        "程序图标在任务栏右下角的通知区域；如果没看到，请点「^」展开，"
        + "或在「设置 → 个性化 → 任务栏 → 其他系统托盘图标」里把本程序打开。\n\n"
        + "点「确定」后窗口就收进托盘，之后每次最小化都直接进托盘。");

    private void StartTrayPromotionRetry()
    {
        if (_tray is null || !Shell.BeginPromotionRetry())
        {
            return;
        }

        DispatcherQueueTimer? timer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()?.CreateTimer();
        if (timer is null)
        {
            return;
        }

        timer.Interval = Shell.TrayPromotionInterval;
        timer.IsRepeating = true;
        timer.Tick += OnTrayPromotionTick;
        _trayPromotionTimer = timer;
        timer.Start();
    }

    private void OnTrayPromotionTick(DispatcherQueueTimer sender, object args)
    {
        if (!Shell.OnTrayPromotionTick(out bool intervalChanged))
        {
            StopTrayPromotionRetry();
            return;
        }

        if (intervalChanged)
        {
            sender.Interval = Shell.TrayPromotionInterval;
        }
    }

    private void StopTrayPromotionRetry()
    {
        if (_trayPromotionTimer is null)
        {
            return;
        }

        try
        {
            _trayPromotionTimer.Stop();
            _trayPromotionTimer.Tick -= OnTrayPromotionTick;
        }
        catch
        {
            // 定时器停不下来不影响退出流程
        }

        _trayPromotionTimer = null;
    }

    private static void Log(string message)
    {
        try
        {
            App.Services?.Log.Info(message, "界面");
        }
        catch
        {
            // 启动早期日志服务可能还没好
        }
    }

    /// <summary>
    /// 从托盘还原主窗口并置于最前。
    /// <para>托盘左键/双击、菜单「显示主窗口」、以及第二次启动的重定向激活都走这里。</para>
    /// </summary>
    private void ShowFromTray()
    {
        try
        {
            AppWindow.Show();

            // 用户很可能就是「找不到图标」才点托盘还原的，顺便再试一次常驻显示
            Shell.PromoteTrayIcon();

            if (AppWindow.Presenter is OverlappedPresenter presenter
                && presenter.State == OverlappedPresenterState.Minimized)
            {
                presenter.Restore();
            }

            Activate();

            IntPtr handle = GetWindowHandle();
            if (handle != 0)
            {
                SetForegroundWindow(handle);
            }
        }
        catch
        {
            // 还原失败时窗口已由 AppWindow.Show() 显示，不影响继续使用
        }
        finally
        {
            _hiddenToTray = false;
        }
    }

    /// <summary>跳转到指定页面：页面键交给外壳视图模型，页面类型仍由窗口映射。</summary>
    public void Navigate(string key)
    {
        if (Shell.NavigateTo(key)
            && _routes.TryGetValue(key, out Type? pageType)
            && ContentFrame.CurrentSourcePageType != pageType)
        {
            ContentFrame.Navigate(pageType);
        }
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem { Tag: string tag })
        {
            Navigate(tag);
        }
    }

    private void ConfigureWindow()
    {
        try
        {
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
        }
        catch
        {
            // 系统不支持 Mica（Windows 10）时退回默认背景
            SystemBackdrop = null;
        }

        try
        {
            var appWindow = AppWindow;
            if (appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.PreferredMinimumWidth = 900;
                presenter.PreferredMinimumHeight = 620;
            }

            appWindow.Resize(new SizeInt32(1140, 780));
            appWindow.Title = "校园网认证客户端";
        }
        catch
        {
            // 调整窗口尺寸失败不影响功能
        }
    }

    /// <summary>
    /// 给主窗口挂一层原生子类过程，处理最小化到托盘与系统、安装器的结束会话请求。
    /// <para>
    /// WinUI 3 没有「最小化到托盘」的原生入口，也拿不到可重写的 WndProc；
    /// 这里用 <c>SetWindowSubclass</c> 截 <c>WM_SYSCOMMAND / SC_MINIMIZE</c>，
    /// 直接藏进托盘并吞掉该命令（窗口不会先缩到任务栏再消失）。
    /// 子类化失败时由 <see cref="OnAppWindowChanged"/> 兜底。
    /// </para>
    /// <para>
    /// 升级安装时 Restart Manager 先发 <c>WM_QUERYENDSESSION</c> 询问能否关闭，
    /// 确认后再发 <c>WM_ENDSESSION</c>；收到结束会话请求必须执行退出清理，
    /// 不能走「关闭到托盘」把窗口藏起来，否则安装程序无法自动关闭旧版进程。
    /// </para>
    /// </summary>
    private void InstallMinimizeInterceptor()
    {
        try
        {
            _hwnd = GetWindowHandle();
            if (_hwnd == 0)
            {
                // 构造阶段极少数情况下还拿不到 HWND：等首次激活再补一次
                if (!_activateRetryHooked)
                {
                    _activateRetryHooked = true;
                    Activated += (_, _) =>
                    {
                        if (_subclassProc is null)
                        {
                            InstallMinimizeInterceptor();
                        }
                    };
                }

                return;
            }

            _subclassProc = WindowSubclassProc;
            SetWindowSubclass(_hwnd, _subclassProc, SubclassId, 0);
        }
        catch
        {
            // 子类化失败时退化为「先最小化，再由 AppWindow.Changed 感知并隐藏到托盘」
        }
    }

    private IntPtr WindowSubclassProc(
        IntPtr hWnd,
        uint msg,
        IntPtr wParam,
        IntPtr lParam,
        uint idSubclass,
        IntPtr refData)
    {
        if (msg == WM_QUERYENDSESSION)
        {
            // 查询阶段只表示「可以关闭」，真正退出在 WM_ENDSESSION 里执行
            return (IntPtr)1;
        }

        if (msg == WM_ENDSESSION)
        {
            if (wParam != IntPtr.Zero)
            {
                BeginSystemShutdown();
            }

            return IntPtr.Zero;
        }

        // 标题栏的最小化按钮（含 Alt+Space 菜单、Win+↓）：直接藏进托盘
        if (msg == WM_SYSCOMMAND && (uint)(wParam.ToInt64() & 0xFFF0) == SC_MINIMIZE)
        {
            // 第一次最小化且图标还没确认显示在任务栏上：先说明图标在哪，确认后再藏
            if (Shell.ShouldHintBeforeHiding())
            {
                _ = Shell.ShowTrayHintThenHideAsync();
                return 0;
            }

            HideToTray();
            return 0;
        }

        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    /// <summary>
    /// 响应系统结束会话（含升级安装的 Restart Manager）：绕过关闭到托盘分支，直接执行退出清理。
    /// <para>
    /// 安装器只接受进程真正退出；清理会先停校园网守卫并移除 hosts 托管块，再结束进程。
    /// </para>
    /// </summary>
    private void BeginSystemShutdown()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        DisposeTray();
        _ = ExitAsync(installerPath: null);
    }

    /// <summary>子类化没生效（或最小化由系统直接触发）时的兜底：感知到最小化后改成藏托盘。</summary>
    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        try
        {
            if (_hiddenToTray || !args.DidPresenterChange)
            {
                return;
            }

            if (sender.Presenter is OverlappedPresenter presenter
                && presenter.State == OverlappedPresenterState.Minimized)
            {
                HideToTray();
            }
        }
        catch
        {
            // 兜底逻辑失败不影响窗口继续使用
        }
    }

    /// <summary>
    /// 关闭主窗口：按设置决定「收进托盘」还是「退出程序」。
    /// <para>
    /// 拦截的是 <see cref="AppWindow"/> 的 Closing（标题栏关闭按钮与 Alt+F4 都会走这条路），
    /// 取消后进程继续在托盘常驻，登录状态不受影响。
    /// 托盘图标没能出现时不吞掉关闭，否则窗口会关不掉。
    /// </para>
    /// </summary>
    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        // 退出清理完成后的那次 Close 才是真关闭
        if (_allowClose)
        {
            return;
        }

        // 清理期间用户再点关闭：继续取消，等清理完成由 ExitAsync 统一关闭
        if (_exiting)
        {
            args.Cancel = true;
            return;
        }

        try
        {
            if (App.Services.UiSettings.Current.CloseToTray && _tray is not null && _tray.IsAvailable)
            {
                args.Cancel = true;
                HideToTray();
                return;
            }
        }
        catch
        {
            // 读取设置失败时按「关闭即退出」处理
        }

        // 退出路径：先取消这次关闭，等 hosts 托管块清理完成后再真正关闭。
        // 直接放行会立刻销毁窗口并结束进程，异步清理来不及执行。
        args.Cancel = true;
        _exiting = true;
        _ = ExitAsync(installerPath: null);
    }

    private void OnWindowClosed(object sender, WindowEventArgs args) => DisposeTray();

    /// <summary>托盘右键菜单「上网网卡」的候选列表（打开菜单时按需刷新）。</summary>
    private TrayAdapterMenu BuildTrayAdapterMenu()
    {
        Shell.RefreshTrayAdapters();

        List<TrayAdapterItem> items = Shell.TrayAdapters
            .Select(adapter => new TrayAdapterItem(adapter.Name, ShellViewModel.FormatAdapterLabel(adapter.Display)))
            .ToList();

        return new TrayAdapterMenu(items, Shell.PreferredAdapterName);
    }

    /// <summary>
    /// 托盘菜单切换上网网卡：切换与异常收敛都在外壳视图模型里完成，
    /// 这里只负责日志与失败提示（窗口藏在托盘里时提示前会先还原）。
    /// </summary>
    private async void OnTrayAdapterSelected(string? name)
    {
        AdapterSwitchResult result = await Shell.SwitchAdapterAsync(name);

        if (result.Busy)
        {
            Log("托盘切换上网网卡：上一次切换尚未完成，已忽略本次选择");
            return;
        }

        Log($"托盘切换上网网卡：{result.Message}");

        if (!result.Success)
        {
            await ShowTrayAdapterMessageAsync("切换上网网卡失败", result.Message);
        }
    }

    /// <summary>托盘操作的结果提示：窗口正藏在托盘里时先还原，否则对话框根本看不见。</summary>
    private async Task ShowTrayAdapterMessageAsync(string title, string message)
    {
        try
        {
            if (_hiddenToTray)
            {
                ShowFromTray();
            }

            await ShellHelper.ShowMessageAsync(RootGrid.XamlRoot, title, message);
        }
        catch (Exception ex)
        {
            Log($"托盘操作提示显示失败：{ex.Message}");
        }
    }

    /// <summary>托盘菜单「退出程序」：先摘图标，再移除 hosts 托管块，最后关窗口并结束进程。</summary>
    private void ExitFromTray()
        => AsyncEventHandler.Fire("托盘退出失败", "退出", ExitForUpdateAsync);

    /// <summary>
    /// 普通退出（托盘退出等）：完成清理后直接结束进程。
    /// <para>
    /// 不能直接 <c>Close()</c>：开启「关闭主窗口时最小化到托盘」后那次关闭只会把窗口收进托盘，
    /// 进程继续运行会占着安装目录，安装向导升级时撞文件占用。
    /// </para>
    /// </summary>
    public async Task ExitForUpdateAsync()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        DisposeTray();
        await ExitAsync(installerPath: null);
    }

    /// <summary>
    /// 退出并完成升级安装：与托盘退出走同一条清理路径，清理完成后再启动安装程序并结束进程。
    /// <para>安装器必须等本进程释放文件后再启动，否则安装向导升级时会撞文件占用。</para>
    /// </summary>
    /// <param name="installerPath">已下载的 MSI 安装包路径。</param>
    public async Task ShutdownForUpdateAsync(string installerPath)
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        DisposeTray();
        await ExitAsync(installerPath);
    }

    /// <summary>退出前清理的最长等待时间；超时则跳过清理直接退出，避免程序永远关不掉。</summary>
    private static readonly TimeSpan ExitCleanupTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 退出前把程序写入的 hosts 托管块（SNI 修复与校内域名解析）全部移除，再关闭窗口并结束进程。
    /// <para>
    /// 清理必须在这里 await 完成：只挂在 <see cref="AppDomain.ProcessExit"/> 上时，
    /// 强杀、崩溃或退出超时都会留下托管块（例如指向 127.0.0.2:443 的域名），相关域名在下次启动前不可用。
    /// </para>
    /// </summary>
    private async Task ExitAsync(string? installerPath)
    {
        try
        {
            // 守卫必须先于 hosts 清理停下：它只要还活着，一次连通性刷新就可能触发 ResumeAsync
            // 重新写入校内托管块并拉起代理，与下面的清理交错，程序退出后托管块会残留在系统 hosts 里。
            if (App.Services is not null)
            {
                try
                {
                    await App.Services.QuiesceForExitAsync();
                }
                catch (Exception ex)
                {
                    App.Services.Log.Warn($"退出前停止校园网环境守卫失败：{ex.Message}", "网络");
                }
            }

            // hosts 被占用或安全软件锁定时，清理可能长时间不返回：最多等 5 秒，超时就跳过清理退出
            try
            {
                await CleanupHostsBlockAsync().WaitAsync(ExitCleanupTimeout);
            }
            catch (TimeoutException)
            {
                App.Services?.Log.Warn(
                    $"退出前清理 hosts 托管块超过 {ExitCleanupTimeout.TotalSeconds:0} 秒，已跳过清理直接退出",
                    "hosts");
            }

            _allowClose = true;
            try
            {
                Close();
            }
            catch
            {
                // 关窗口失败时下面直接结束进程
            }

            // 先释放后台监听、SNI 服务与连接池，再结束进程：
            // 只靠进程退出回收会让「退出到重新启动」之间的文件句柄与监听残留
            DisposeServicesForExit();

            // 升级安装：等清理全部完成后再启动安装器；启动失败也会提示手动安装并继续退出
            if (installerPath is not null)
            {
                ShellHelper.RunInstallerOrReport(installerPath);
            }
        }
        finally
        {
            // 无论清理或释放是否抛出异常，都必须结束进程，避免安装器一直等待
            Environment.Exit(0);
        }
    }

    /// <summary>退出前撤销程序写过的全部 hosts 托管块；失败只记日志，不阻止退出。</summary>
    private static async Task CleanupHostsBlockAsync()
    {
        if (App.Services is null)
        {
            return;
        }

        try
        {
            // SNI 修复与校内域名解析都在这里撤销：程序退出后，hosts 不保留任何由它写入的内容
            await App.Services.SniFix.RemoveHostsBlockAsync(App.Services.HostsFile);

            HostsApplyResult campus = await App.Services.HostsFile.RemoveBlockAsync(HostsBlocks.Campus);
            if (!campus.Success)
            {
                App.Services.Log.Warn($"退出前移除校内域名托管块失败：{campus.Message}", "hosts");
            }
        }
        catch (Exception ex)
        {
            App.Services.Log.Warn($"退出前移除 hosts 托管块失败：{ex.Message}", "hosts");
        }
    }

    private void DisposeTray()
    {
        StopTrayPromotionRetry();

        try
        {
            _tray?.Dispose();
        }
        catch
        {
            // 托盘释放失败不影响退出
        }

        try
        {
            if (_subclassProc is not null && _hwnd != 0)
            {
                RemoveWindowSubclass(_hwnd, _subclassProc, SubclassId);
            }
        }
        catch
        {
            // 窗口销毁后移除子类化可能失败，可忽略
        }

        _subclassProc = null;
    }

    /// <summary>不用子类化时也能拿到窗口句柄（供置前与子类化安装用）。</summary>
    private IntPtr GetWindowHandle()
    {
        try
        {
            return WinRT.Interop.WindowNative.GetWindowHandle(this);
        }
        catch
        {
            return 0;
        }
    }

    private void MinimizeToTaskbar()
    {
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.Minimize();
            }
        }
        catch
        {
            // 最小化失败不影响登录结果：窗口保持原状即可
        }
    }

    private delegate IntPtr SubclassProc(
        IntPtr hWnd,
        uint uMsg,
        IntPtr wParam,
        IntPtr lParam,
        uint uIdSubclass,
        IntPtr dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(
        IntPtr hWnd,
        SubclassProc pfnSubclass,
        uint uIdSubclass,
        IntPtr dwRefData);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(
        IntPtr hWnd,
        SubclassProc pfnSubclass,
        uint uIdSubclass);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
