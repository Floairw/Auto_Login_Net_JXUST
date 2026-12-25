using AutoLoginNet.Presentation.Preferences;

namespace AutoLoginNet.Presentation.Services;

/// <summary>
/// 界面相关服务：偏好、通知、线程调度、对话框、Shell、主题与忙碌条。
/// 视图模型依赖这个接口即可，不需要知道具体的 WinUI 实现。
/// </summary>
public interface IUiServices
{
    UiSettingsStore UiSettings { get; }

    INotificationService Notification { get; }

    IUiDispatcher Dispatcher { get; }

    IDialogService Dialog { get; }

    IShellLauncher Shell { get; }

    IThemeApplier Theme { get; }

    IBusyIndicator Busy { get; }

    /// <summary>
    /// 退出并完成升级安装：先完成退出清理（hosts 托管块、窗口与服务），
    /// 再启动安装程序并结束进程。
    /// </summary>
    /// <param name="installerPath">已下载的安装包路径。</param>
    Task ShutdownForUpdateAsync(string installerPath);
}
