using AutoLoginNet.Diagnostics;
using AutoLoginNet.Presentation.Services;

namespace AutoLoginNet.App.Infrastructure;

/// <summary>
/// 用托盘气泡呈现后台结果。
/// <para>
/// 刻意不用 Windows App SDK 的 AppNotification：未打包应用需要注册 AUMID 与 COM 服务器，
/// 而托盘图标本来就常驻，气泡在 Win10/11 上同样会进通知中心，成本与风险都更低。
/// </para>
/// </summary>
public sealed class TrayNotificationService : INotificationService
{
    private readonly Func<TrayIcon?> _trayProvider;
    private readonly ILogService _log;

    /// <summary>创建基于托盘气泡的通知服务。</summary>
    /// <param name="trayProvider">
    /// 延迟取托盘实例：组合根构造时主窗口还不存在，不能在这里直接抓一个引用。
    /// </param>
    public TrayNotificationService(Func<TrayIcon?> trayProvider, ILogService log)
    {
        _trayProvider = trayProvider ?? throw new ArgumentNullException(nameof(trayProvider));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public void Notify(string title, string message, NotificationLevel level = NotificationLevel.Info)
    {
        try
        {
            TrayIcon? tray = _trayProvider();
            if (tray is null || !tray.IsAvailable)
            {
                // 托盘不可用时通知会被静默丢弃：这是用户可见的信息缺失，至少留在日志里
                _log.Warn($"托盘不可用，通知未能显示：{title}", "通知");
                return;
            }

            if (!tray.ShowBalloon(title, message, level == NotificationLevel.Error))
            {
                _log.Debug($"通知未能显示：{title}", "通知");
            }
        }
        catch (Exception ex)
        {
            // 通知是锦上添花，任何失败都不能影响登录/注销主流程
            _log.Warn($"显示通知失败：{ex.Message}", "通知");
        }
    }
}
