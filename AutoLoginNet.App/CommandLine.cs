using System.Runtime.InteropServices;
using System.Text;
using AutoLoginNet.App.Infrastructure;
using AutoLoginNet.Auth;
using AutoLoginNet.Credentials;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Network;
using AutoLoginNet.Services;

namespace AutoLoginNet.App;

/// <summary>命令行模式。</summary>
public enum CommandLineMode
{
    /// <summary>不是命令行模式（正常启动界面）。</summary>
    None,

    Login,

    Logout,

    Status,

    Diagnose,
}

/// <summary>
/// 命令行模式：不创建窗口，执行一次操作后以退出码返回。
/// <para>
/// 退出码：0 成功；1 失败；2 无法完成（例如没有已保存的凭据）。
/// 结果同时写入运行日志，控制台不可用时仍能在日志里查到。
/// </para>
/// </summary>
public static class CommandLine
{
    public const string LoginArgument = "--login";
    public const string LogoutArgument = "--logout";
    public const string StatusArgument = "--status";
    public const string DiagnoseArgument = "--diagnose";

    /// <summary>从命令行参数中识别模式；同时给多个时按「登录 &gt; 注销 &gt; 状态 &gt; 诊断」优先。</summary>
    public static CommandLineMode Parse(IEnumerable<string>? arguments)
    {
        if (arguments is null)
        {
            return CommandLineMode.None;
        }

        var set = new HashSet<string>(
            arguments.Select(argument => argument.Trim().ToLowerInvariant()),
            StringComparer.Ordinal);

        if (set.Contains(LoginArgument))
        {
            return CommandLineMode.Login;
        }

        if (set.Contains(LogoutArgument))
        {
            return CommandLineMode.Logout;
        }

        if (set.Contains(StatusArgument))
        {
            return CommandLineMode.Status;
        }

        return set.Contains(DiagnoseArgument) ? CommandLineMode.Diagnose : CommandLineMode.None;
    }

    /// <summary>执行命令行模式并返回退出码。</summary>
    public static async Task<int> RunAsync(CommandLineMode mode, AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        CommandLineConsole.TryAttach();

        try
        {
            return mode switch
            {
                CommandLineMode.Login => await RunLoginAsync(services).ConfigureAwait(false),
                CommandLineMode.Logout => await RunLogoutAsync(services).ConfigureAwait(false),
                CommandLineMode.Status => await RunStatusAsync(services).ConfigureAwait(false),
                CommandLineMode.Diagnose => await RunDiagnoseAsync(services).ConfigureAwait(false),
                _ => 0,
            };
        }
        catch (Exception ex)
        {
            services.Log.Error($"命令行模式 {mode} 执行失败：{ex}", "命令行");
            CommandLineConsole.Write($"执行失败：{ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunLoginAsync(AppServices services)
    {
        LoginCredential? credential = services.CredentialStore.Load();
        if (credential is null)
        {
            CommandLineConsole.Write("没有已保存的凭据，请先在图形界面登录一次。");
            services.Log.Warn("命令行登录被跳过：没有已保存的凭据", "命令行");
            return 2;
        }

        // 直接认证、不经过 LoginService：命令行不写本地凭据，
        // 避免与正在运行的图形实例争用同一份 credentials.json
        LoginResult result = await services.Authenticator
            .LoginAsync(credential.Account, credential.Password)
            .ConfigureAwait(false);
        CommandLineConsole.Write($"{result.Title}：{result.Detail}".TrimEnd('：'));
        CommandLineConsole.Write(
            $"状态 {result.Status}，耗时 {result.Elapsed.TotalMilliseconds:F0} ms，HTTP {result.HttpStatusCode}");
        services.Log.Info($"命令行登录结束：{result.Status}", "命令行");

        return result.IsSuccess ? 0 : 1;
    }

    private static async Task<int> RunLogoutAsync(AppServices services)
    {
        LogoutResult result = await services.LogoutService.LogoutAsync().ConfigureAwait(false);

        CommandLineConsole.Write($"{result.Title}：{result.Detail}".TrimEnd('：'));
        services.Log.Info($"命令行注销结束：{result.Status}", "命令行");

        // 「本来就不在线」按幂等成功处理：脚本重复执行注销不应报失败
        return result.IsSuccess || result.Status == LogoutStatus.NotOnline ? 0 : 1;
    }

    private static async Task<int> RunStatusAsync(AppServices services)
    {
        NetworkSnapshot snapshot = await services.NetworkDetector.DetectAsync().ConfigureAwait(false);

        CommandLineConsole.Write($"认证服务器：{Describe(snapshot.Campus)}");
        CommandLineConsole.Write($"外网：{Describe(snapshot.External)}");
        CommandLineConsole.Write($"结论：{snapshot.Conclusion}");

        LoginCredential? credential = services.CredentialStore.Load();
        CommandLineConsole.Write(credential is null
            ? "已保存凭据：无"
            : $"已保存凭据：{LogRedactor.RedactAccount(credential.UserName)}（{credential.Operator.ToDisplayName()}）");

        services.Log.Info($"命令行状态查询：{snapshot.Conclusion}", "命令行");

        // 两个探测都不可达时返回 1：脚本据此判断「当前确实没有网络」
        return snapshot.Campus.Reachable || snapshot.External.Reachable ? 0 : 1;
    }

    private static async Task<int> RunDiagnoseAsync(AppServices services)
    {
        string outputDirectory = Path.Combine(AppPaths.RootDirectory, "Diagnostics");
        Directory.CreateDirectory(outputDirectory);

        var bundle = new DiagnosticsBundleService(
            services.Log,
            services.Settings,
            services.NetworkDetector,
            services.AdapterResolver,
            AppVersion.Value,
            AppPaths.DataDirectory,
            AppPaths.LogDirectory);

        DiagnosticsBundleResult result = await bundle.CreateAsync(outputDirectory).ConfigureAwait(false);
        CommandLineConsole.Write(result.Message);
        return result.Succeeded ? 0 : 1;
    }

    private static string Describe(ProbeResult probe)
        => probe.Reachable
            ? $"可达（{probe.Target}，{probe.Elapsed.TotalMilliseconds:F0} ms，{probe.AttemptedMethod}）"
            : $"不可达（{probe.Target}，{probe.AttemptedMethod}）{(string.IsNullOrWhiteSpace(probe.Detail) ? string.Empty : $"，{probe.Detail}")}";
}

/// <summary>
/// 把输出接回父进程的控制台。
/// <para>
/// 程序是 WinExe，进程本身没有控制台；从 PowerShell/cmd 启动时 <c>AttachConsole</c> 能挂到父控制台，
/// 挂不上时输出会落到 <see cref="Console.Out"/> 的空实现里，不会抛异常——结果仍写进了运行日志。
/// </para>
/// </summary>
internal static class CommandLineConsole
{
    private const int AttachParentProcess = -1;

    private static bool _initialized;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int processId);

    public static void TryAttach()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;

        try
        {
            if (!AttachConsole(AttachParentProcess))
            {
                return;
            }

            // AttachConsole 之后 Console.Out 仍指向空实现，必须重新打开标准输出
            var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), encoding) { AutoFlush = true });
            Console.SetError(new StreamWriter(Console.OpenStandardError(), encoding) { AutoFlush = true });
        }
        catch
        {
            // 控制台不可用不影响命令执行
        }
    }

    public static void Write(string text)
    {
        TryAttach();

        try
        {
            Console.WriteLine(text);
        }
        catch
        {
            // 输出失败不影响退出码
        }
    }
}
