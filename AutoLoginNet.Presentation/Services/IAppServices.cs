using AutoLoginNet.Auth;
using AutoLoginNet.Configuration;
using AutoLoginNet.Configuration.Yaml;
using AutoLoginNet.Credentials;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Hosts;
using AutoLoginNet.Network;
using AutoLoginNet.Presentation.Preferences;
using AutoLoginNet.Presentation.ViewModels;
using AutoLoginNet.Services;
using AutoLoginNet.Updates;

namespace AutoLoginNet.Presentation.Services;

/// <summary>
/// 组合根对外暴露的服务集合。
/// <para>
/// 视图模型依赖这个接口而不是组合根具体类型：可测性来自「构造时注入依赖」，
/// 单测不必再经过 <c>App.Services</c> 静态属性；组合根仍是唯一的构造点。
/// </para>
/// <para>
/// 界面线程调度也只以 <see cref="IUiDispatcher"/> 出现，因此本工程不依赖任何 WinUI 类型。
/// </para>
/// </summary>
public interface IAppServices
{
    ISettingsService Settings { get; }

    AppOptions Options { get; }

    ILogService Log { get; }

    HttpClient HttpClient { get; }

    IUpdateChecker UpdateChecker { get; }

    IUpdateDownloader UpdateDownloader { get; }

    ICredentialStore CredentialStore { get; }

    IAuthenticator Authenticator { get; }

    ILoginService LoginService { get; }

    ILogoutService LogoutService { get; }

    INetworkDetector NetworkDetector { get; }

    IPingService PingService { get; }

    IDnsLatencyProbe DnsLatencyProbe { get; }

    INetworkAdapterResolver AdapterResolver { get; }

    IDnsService DnsService { get; }

    IAdapterPriorityService AdapterPriority { get; }

    IAutoStartService AutoStart { get; }

    IHostsFileService HostsFile { get; }

    UiSettingsStore UiSettings { get; }

    SniFixService SniFix { get; }

    INotificationService Notification { get; }

    DiagnosticsBundleService Diagnostics { get; }

    ConfigCheckReport ConfigCheck { get; }

    ConfigHotReloadService ConfigWatcher { get; }

    SessionStatusTracker Session { get; }

    ConnectivityViewModel Connectivity { get; }

    bool? StartupLoginSucceeded { get; }

    /// <summary>当前可执行文件路径（注册开机自启用）。</summary>
    string ExecutablePath { get; }

    /// <summary>程序版本号（界面与诊断包展示用）。</summary>
    string Version { get; }

    /// <summary>开机自启参数。</summary>
    string AutoStartArgument { get; }

    IUiDispatcher Dispatcher { get; }

    /// <summary>检测到配置文件被外部修改（参数是变化的文件名）。</summary>
    event EventHandler<IReadOnlyList<string>>? ConfigChangedExternally;

    /// <summary>确认与提示对话框。</summary>
    IDialogService Dialog { get; }

    /// <summary>打开目录、网址与文件。</summary>
    IShellLauncher Shell { get; }

    /// <summary>主题应用。</summary>
    IThemeApplier Theme { get; }

    /// <summary>全局忙碌指示条。</summary>
    IBusyIndicator Busy { get; }

    /// <summary>请求正常退出（升级安装前需要先关闭本程序）。</summary>
    void Shutdown();

    bool TryClaimStartupAutoLogin();

    void MarkStartupLoginCompleted(bool succeeded);

    void RecreateHttpClient();

    void SetUpdateChannel(UpdateChannel channel);

    /// <summary>保存配置并抑制「外部修改」误报。</summary>
    SettingsSaveResult SaveSettings(AppOptions options);

    void ReloadOptions();
}
