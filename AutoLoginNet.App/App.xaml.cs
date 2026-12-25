using AutoLoginNet.App.Infrastructure;
using AutoLoginNet.Hosts;
using AutoLoginNet.Presentation.Cli;
using Microsoft.UI.Xaml;

namespace AutoLoginNet.App;

public partial class App : Application
{
    /// <summary>主窗口实例（界面辅助类需要用它取 DispatcherQueue / XamlRoot）。</summary>
    public static MainWindow? MainWindow { get; private set; }

    /// <summary>全局服务集合，在窗口创建前完成构造。</summary>
    public static AppServices Services { get; private set; } = null!;

    /// <summary>窗口创建前收到的「第二次启动」置前请求，待窗口就绪后补做。</summary>
    private volatile bool _pendingForegroundRequest;

    /// <summary>数据与备份目录定时清理（hosts 备份、提权结果文件残留）。</summary>
    private DataCleanupScheduler? _cleanupScheduler;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;

        // 后台线程与未观察任务的异常不经过 UI 线程的 UnhandledException：
        // 不挂钩子时它们只表现为「什么都没发生」或进程直接消失，日志里没有任何线索。
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        // 非打包（unpackaged）应用不会把命令行写进 args.Arguments，必须自行读取真实命令行
        string[] commandLine = StartupRouter.GetCommandLineArguments();

        // 命令行模式（--login/--logout/--status/--diagnose）：不建窗口、不参与单实例守卫，
        // 这样主界面已经在运行时也能执行一次命令并退出
        CommandLineMode commandLineMode = CommandLine.Parse(commandLine);
        if (commandLineMode is not CommandLineMode.None)
        {
            // 命令在后台线程执行：这里阻塞等待结果，不能占用 UI 线程的同步上下文。
            // 命令行模式不启动配置监听、用独立日志文件，避免与正在运行的图形实例互相干扰
            try
            {
                Services = new AppServices(enableHotReload: false, logFileName: "autologin-cli.log");
            }
            catch (Exception ex)
            {
                BootstrapFailure.ReportCli(ex, "命令行模式构造服务集合");
                Environment.Exit(1);
                return;
            }

            int exitCode = Task.Run(() => CommandLine.RunAsync(commandLineMode, Services)).GetAwaiter().GetResult();
            Services.Dispose();
            Environment.Exit(exitCode);
            return;
        }

        bool silentLogin = StartupRouter.IsSilentLogin(commandLine);

        // 单实例守卫：第二次启动不再建窗口，而是把激活重定向给已有实例由它置前。
        // 守卫内部失败会降级放行（返回 true），因此这里不会因为单实例逻辑而启动失败。
        // --autostart 重复触发时守卫直接让它静默退出，不弹窗、不打扰用户。
        if (!SingleInstanceGuard.TryAcquire(silentLogin, OnRedirectedActivation))
        {
            Exit();
            Environment.Exit(0);
            return;
        }

        // 开机自启：先完成静默登录，再把主界面显示出来。
        // 计划任务不会为用户带出窗口，因此这里必须自己 Activate；
        // 登录结果也会随之显示在首页，而不是登录完就悄悄退出。
        if (silentLogin)
        {
            await RunAutoStartWithInterfaceAsync();
            return;
        }

        // 正常启动：构造服务并显示主窗口
        if (!TryCreateServices("构造服务集合"))
        {
            return;
        }

        HookHostsExitCleanup();
        StartDataCleanup();

        // SNI 修复：先拉起代理，再把 hosts 托管块按启用分组补回来
        //（退出时会移除托管块，重启后必须重新对齐，否则开关是开的却不生效）
        _ = Services.SniFix.ReconcileHostsAsync(Services.HostsFile);

        try
        {
            MainWindow = new MainWindow();
            MainWindow.Activate();
            FlushPendingForegroundRequest();
        }
        catch (Exception ex)
        {
            FailMainWindow(ex);
        }
    }

    /// <summary>
    /// 单实例守卫的重定向激活回调：把主窗口带到前台。
    /// <para>
    /// 该回调由 AppLifecycle 在非 UI 线程触发，所以必须切回界面线程再操作窗口；
    /// 若此刻窗口还没创建（启动瞬间收到第二次双击），先记下请求，等窗口建好后再置前。
    /// </para>
    /// </summary>
    private void OnRedirectedActivation()
    {
        var window = MainWindow;
        if (window is null)
        {
            _pendingForegroundRequest = true;
            return;
        }

        window.DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                window.BringToForeground();
            }
            catch
            {
                // 置前失败（例如系统前台锁）不影响已有窗口继续使用
            }
        });
    }

    /// <summary>
    /// 构造全局服务集合；失败时走兜底上报并终止进程。
    /// <para>
    /// 构造失败通常是配置文件损坏——此刻日志服务尚未就绪，异常若直接逸出
    /// <c>async void OnLaunched</c>，只会经由 <see cref="LogFatal"/> 的 <c>Services?.Log</c>
    /// 静默跳过，用户看到的现象是「双击没反应」且日志里什么都没有。
    /// </para>
    /// </summary>
    /// <returns>构造成功返回 true；失败时已上报并终止进程，返回 false。</returns>
    private bool TryCreateServices(string stage)
    {
        try
        {
            Services = new AppServices();
            return true;
        }
        catch (Exception ex)
        {
            BootstrapFailure.ReportInteractive(ex, stage);
            Exit();
            Environment.Exit(1);
            return false;
        }
    }

    /// <summary>
    /// 退出时撤销程序写入的 hosts 托管块的兜底路径。
    /// <para>
    /// 分片代理跟着本进程跑，进程一退就没了；托管块留在 hosts 里会让这些域名指向
    /// 127.0.0.2 上没人监听的端口，客户端直接连不上。正常退出已由
    /// <c>MainWindow.ExitAsync</c> 显式等待清理，这里只兜底强杀/异常退出等来不及 await 的场景。
    /// </para>
    /// </summary>
    private static void HookHostsExitCleanup()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Services.SniFix.RemoveHostsBlockOnExit(Services.HostsFile);
            }
            catch
            {
                // 退出阶段的清理失败不再打扰用户
            }

            try
            {
                // 校内域名块同样撤销；ProcessExit 时间有限，最多等 2 秒
                Services.HostsFile.RemoveBlockAsync(HostsBlocks.Campus).Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // 同上
            }
        };
    }

    /// <summary>窗口创建完成前收到的置前请求，在这里补做一次（窗口已在前台时是幂等的）。</summary>
    private void FlushPendingForegroundRequest()
    {
        if (!_pendingForegroundRequest)
        {
            return;
        }

        _pendingForegroundRequest = false;
        MainWindow?.BringToForeground();
    }

    /// <summary>
    /// 主窗口创建、激活或首次置前失败：记录日志、弹出原生提示并终止进程。
    /// <para>
    /// 这几步位于 <c>async void OnLaunched</c> 中，异常若无兜底会直接逸出，
    /// 进程不能带着半成品窗口继续运行。
    /// </para>
    /// </summary>
    private void FailMainWindow(Exception ex)
    {
        try
        {
            Services?.Log.Error($"创建主窗口失败：{ex}", "应用");
        }
        catch
        {
            // 日志服务不可用时仍要提示用户并退出
        }

        BootstrapFailure.ReportInteractive(ex, "创建主窗口");
        Exit();
        Environment.Exit(1);
    }

    /// <summary>
    /// 开机自启路径：先静默完成登录，再按设置决定界面形态。
    /// <para>
    /// 登录完成后进程<b>常驻</b>（旧版是闪一下窗口就退出）：勾选了
    /// 「开机自启时最小化到系统托盘」就只留托盘图标，否则正常显示主窗口。
    /// 常驻的意义是托盘入口始终可用——用户随时能看状态、注销或切换上网网卡，
    /// 不必再重新检测网络环境。
    /// </para>
    /// </summary>
    private async Task RunAutoStartWithInterfaceAsync()
    {
        if (!TryCreateServices("自启模式构造服务集合"))
        {
            return;
        }

        HookHostsExitCleanup();
        StartDataCleanup();
        _ = Services.SniFix.ReconcileHostsAsync(Services.HostsFile);

        int exitCode;
        try
        {
            // await 会回到 UI 线程（WinUI 的同步上下文），下面的窗口仍在界面线程创建
            exitCode = await StartupRouter.RunSilentLoginAsync();
        }
        catch (Exception ex)
        {
            Services.Log.Error($"自启登录流程异常：{ex}", "自启");
            exitCode = 3;
        }

        // 本次自启已经登录过一次：认领「启动时自动登录」机会，并把结果留给界面还原在线状态
        Services.MarkStartupLoginCompleted(exitCode == 0);

        bool startHidden = Services.UiSettings.Current.StartMinimizedToTray;

        try
        {
            MainWindow = new MainWindow(enableTray: true, startHidden: startHidden);
            if (!startHidden)
            {
                MainWindow.Activate();
                MainWindow.BringToForeground();
            }

            FlushPendingForegroundRequest();
        }
        catch (Exception ex)
        {
            // 自启路径同样兜底：窗口建不起来就结束进程，不能带着异常继续常驻
            FailMainWindow(ex);
        }
    }

    /// <summary>
    /// 启动数据目录的定时清理：启动先清一次，之后每 24 小时一次。
    /// <para>
    /// 清理失败的代价远小于启动失败，所以这里整体兜底：只记日志，绝不向外抛。
    /// </para>
    /// </summary>
    private void StartDataCleanup()
    {
        try
        {
            var cleaner = new DataDirectoryCleaner(AppPaths.DataDirectory, AppPaths.BackupDirectory, Services.Log);
            _cleanupScheduler = new DataCleanupScheduler(cleaner, Services.Log);
            _cleanupScheduler.Start();
        }
        catch (Exception ex)
        {
            Services.Log.Warn($"启动数据目录清理失败：{ex.Message}", "维护");
        }
    }

    /// <summary>把未处理异常写入日志，避免应用静默崩溃且不留线索。</summary>
    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
        => LogFatal(e.Exception, "界面线程");

    /// <summary>后台线程的未处理异常：进程即将终止，只能尽量留下日志。</summary>
    private void OnDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs e)
        => LogFatal(e.ExceptionObject as Exception, "后台线程");

    /// <summary>未被观察的任务异常：默认被静默吞掉，这里至少记录一次。</summary>
    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        LogFatal(e.Exception, "后台任务");
        e.SetObserved();
    }

    private static void LogFatal(Exception? exception, string source)
    {
        string message = $"未处理异常（{source}）：{exception}";

        try
        {
            if (Services is null)
            {
                // 日志服务尚未就绪（启动阶段就崩了）：只能直接落盘，否则进程无声消失。
                BootstrapFailure.TryAppendLog(message);
                return;
            }

            Services.Log.Error(message, "应用");
        }
        catch
        {
            // 日志服务本身不可用时退到兜底日志
            BootstrapFailure.TryAppendLog(message);
        }
    }
}
