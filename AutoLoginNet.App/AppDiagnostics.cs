using System.Runtime.CompilerServices;
using System.Text;

namespace AutoLoginNet.App;

// 临时诊断：把启动阶段与未处理异常写到固定文件，用于排查 0x8000ffff 崩溃。排查完删除。
internal static class AppDiagnostics
{
    private static readonly object Sync = new();
    private static readonly string FilePath = Path.Combine(Path.GetTempPath(), "autologin_crash.log");

    public static void Trace(string message, [CallerMemberName] string member = "")
    {
        try
        {
            lock (Sync)
            {
                File.AppendAllText(
                    FilePath,
                    DateTime.Now.ToString("HH:mm:ss.fff") + " [" + member + "] " + message + Environment.NewLine,
                    Encoding.UTF8);
            }
        }
        catch
        {
        }
    }

    public static void HookGlobal()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Trace("AppDomain 未处理异常：\n" + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) =>
            Trace("未观察任务异常：" + e.Exception);
    }
}
