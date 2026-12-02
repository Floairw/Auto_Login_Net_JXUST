using AutoLoginNet.Credentials;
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
        // 兜底：即使登录流程卡死，也不会让进程永远停在「没有窗口」的状态
        using var watchdog = new Timer(
            _ => Environment.Exit(4),
            null,
            TimeSpan.FromMinutes(3),
            Timeout.InfiniteTimeSpan);

        return await RunSilentLoginCoreAsync().ConfigureAwait(true);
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

            SilentLoginOutcome outcome = await runner.RunAsync(credential).ConfigureAwait(false);
            return outcome.ExitCode;
        }
        catch (Exception ex)
        {
            services?.Log.Error($"自动登录失败：{ex}", "自启");
            return 3;
        }
    }

}
