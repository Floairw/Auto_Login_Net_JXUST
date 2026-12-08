using AutoLoginNet.App.Infrastructure;
using AutoLoginNet.Credentials;
using AutoLoginNet.Hosts;
using AutoLoginNet.Services;

namespace AutoLoginNet.App;

/// <summary>
/// 启动模式路由。
/// <para>
/// 自启登录先于界面创建完成：静默认证期间不创建窗口、不做任何交互，
/// 结束后进程常驻，按界面设置决定「只留托盘」还是「正常显示主窗口」
/// （见 <see cref="App.RunAutoStartWithInterfaceAsync"/>）。
/// </para>
/// <para>
/// 注意：非打包（unpackaged）WinUI 应用中 <c>LaunchActivatedEventArgs.Arguments</c> 恒为空字符串，
/// 命令行参数必须从 <see cref="Environment.GetCommandLineArgs"/> 读取——这是老实现里
/// <c>--autostart</c> 从未生效的根因。
/// </para>
/// </summary>
public static class StartupRouter
{
    /// <summary>自启模式参数（由计划任务传入）。</summary>
    public const string AutoStartArgument = "--autostart";

    /// <summary>看门狗退出前等待 hosts 清理的上限：两块移除并发提交，共用这 2 秒。</summary>
    private static readonly TimeSpan WatchdogCleanupTimeout = TimeSpan.FromSeconds(2);

    /// <summary>本进程真实的命令行参数（不含可执行文件路径本身）。</summary>
    public static string[] GetCommandLineArguments()
    {
        string[] all = Environment.GetCommandLineArgs();
        return all.Length <= 1 ? Array.Empty<string>() : all[1..];
    }

    /// <summary>判断本次启动是否为静默自启登录。</summary>
    public static bool IsSilentLogin(IEnumerable<string>? arguments)
    {
        if (arguments is null)
        {
            return false;
        }

        return arguments.Any(a =>
            string.Equals(a, AutoStartArgument, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 执行静默自启登录，返回进程退出码。
    /// <para>
    /// 用 async 而不是同步阻塞：认证带重试，阻塞 UI 线程会让窗口迟迟不出现，
    /// 正确性还会依赖下游每一层都记得 ConfigureAwait(false)。
    /// 登录仍在界面创建之前完成，窗口一出现就是最终结果。
    /// </para>
    /// <para>
    /// 这里不调用 <see cref="Environment.Exit(int)"/>：登录结果交回调用方，
    /// 由 <see cref="App.RunAutoStartWithInterfaceAsync"/> 决定后续的界面形态并让进程常驻。
    /// </para>
    /// </summary>
    /// <returns>进程退出码。</returns>
    public static async Task<int> RunSilentLoginAsync()
    {
        // 兜底：即使登录流程卡死，也不会让进程永远停在「没有窗口」的状态。
        // 触发后先移除 hosts 托管块再退出，避免把域名留给没人监听的本机端口。
        using var watchdog = new Timer(
            _ => ExitAfterBestEffortCleanup(4),
            null,
            TimeSpan.FromMinutes(3),
            Timeout.InfiniteTimeSpan);

        return await RunSilentLoginCoreAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// 看门狗触发后的退出：先尽力移除 hosts 托管块，再结束进程。
    /// <para>
    /// 回调跑在计时器线程上，登录流程可能正卡在任意位置：两块移除并发提交，整体最多等 2 秒。
    /// 服务集合尚未构造、清理抛异常或等待超时，都只记日志后退出——托管块可以留到下次启动对齐，
    /// 退出本身不能被清理拖成无限等待。
    /// </para>
    /// </summary>
    /// <param name="exitCode">进程退出码。</param>
    private static void ExitAfterBestEffortCleanup(int exitCode)
    {
        try
        {
            RemoveHostsBlocksBeforeExit();
        }
        catch (Exception ex)
        {
            TryLog($"看门狗退出前清理 hosts 失败：{ex.Message}");
        }

        Environment.Exit(exitCode);
    }

    /// <summary>
    /// 移除 SNI 与校园网两个 hosts 托管块。
    /// <para>
    /// 两块各自只改自己的托管区间，底层写入又共用同一把写锁（见 WindowsHostsFileService），
    /// 并发提交不会互相覆盖；进程此时可能还没构造服务集合，取不到就跳过。
    /// </para>
    /// </summary>
    private static void RemoveHostsBlocksBeforeExit()
    {
        AppServices? services = null;
        try
        {
            services = App.Services;
        }
        catch (Exception ex)
        {
            TryLog($"看门狗无法取得服务集合，跳过 hosts 清理：{ex.Message}");
            return;
        }

        if (services is null)
        {
            TryLog("服务集合尚未构造，看门狗跳过 hosts 清理");
            return;
        }

        AppServices ready = services;
        Task sni = Task.Run(() => ready.SniFix.RemoveHostsBlockAsync(ready.HostsFile));
        Task campus = Task.Run(() => ready.HostsFile.RemoveBlockAsync(HostsBlocks.Campus));

        if (!Task.WhenAll(sni, campus).Wait(WatchdogCleanupTimeout))
        {
            TryLog("看门狗退出前等待 hosts 清理超时（2 秒），残留托管块由下次启动重新对齐");
        }
    }

    /// <summary>看门狗路径的日志：日志服务不可用时退回兜底日志文件，日志本身绝不向外抛。</summary>
    private static void TryLog(string message)
    {
        try
        {
            App.Services.Log.Warn(message, "自启");
        }
        catch
        {
            // 日志服务尚未就绪或已释放：只能直接落盘
            BootstrapFailure.TryAppendLog(message);
        }
    }

    private static async Task<int> RunSilentLoginCoreAsync()
    {
        AppServices? services = null;
        try
        {
            services = App.Services;
            services.Log.Info("以开机自启模式启动，开始静默登录，完成后按设置显示主界面或只留托盘图标", "自启");

            LoginCredential? credential = services.CredentialStore.Load();

            // 具体流程（等待网络 → 已在线上则跳过 → 带重试的认证）在 Core 中实现，便于单测覆盖
            var runner = new SilentLoginRunner(
                services.NetworkDetector,
                services.LoginService,
                services.Log,
                services.Options.Startup);

            // 传入进程级取消标记：进程退出时不再空等网络就绪与重试间隔
            SilentLoginOutcome outcome = await runner
                .RunAsync(credential, services.LifetimeToken)
                .ConfigureAwait(false);
            return outcome.ExitCode;
        }
        catch (Exception ex)
        {
            services?.Log.Error($"自动登录失败：{ex}", "自启");
            return 3;
        }
    }

}
