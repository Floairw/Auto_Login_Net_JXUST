using System.Runtime.InteropServices;

namespace AutoLoginNet.App.Infrastructure;

/// <summary>
/// 服务集合构造失败时的兜底上报。
/// <para>
/// 此时日志服务还没建起来（<c>AppServices</c> 的构造正是失败的那一步），
/// 而全局异常钩子走的都是 <c>Services?.Log</c>——为 null 时静默跳过，
/// 于是进程在没有窗口、没有日志、不留任何线索的情况下消失。
/// 这里绕开日志服务直接落盘；界面路径再补一个 Win32 弹窗（此刻还没有任何 WinUI 窗口可用）。
/// </para>
/// </summary>
internal static class BootstrapFailure
{
    private const string LogFileName = "autologin-bootstrap.log";

    private const uint MbIconError = 0x00000010;

    /// <summary>界面启动路径：落盘并弹窗告知用户。</summary>
    public static void ReportInteractive(Exception exception, string stage)
    {
        string message = Compose(exception, stage);
        TryAppendLog(message);
        TryShowMessageBox(message);
    }

    /// <summary>命令行路径：落盘并写标准错误，不弹窗——命令行模式不该弹出界面。</summary>
    public static void ReportCli(Exception exception, string stage)
    {
        string message = Compose(exception, stage);
        TryAppendLog(message);

        try
        {
            Console.Error.WriteLine(message);
        }
        catch
        {
            // 命令行模式没有附着控制台时忽略
        }
    }

    /// <summary>仅落盘：供全局异常钩子在日志服务尚未就绪时兜底。</summary>
    public static void TryAppendLog(string message)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDirectory);
            File.AppendAllText(
                Path.Combine(AppPaths.LogDirectory, LogFileName),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch
        {
            // 连兜底日志都写不进去（例如目录不可写）时只能放弃
        }
    }

    private static string Compose(Exception exception, string stage)
        => $"启动失败（{stage}）：{exception}";

    private static void TryShowMessageBox(string message)
    {
        try
        {
            MessageBoxW(IntPtr.Zero, message, "校园网认证客户端", MbIconError);
        }
        catch
        {
            // 弹窗失败不影响已经落盘的兜底日志
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
