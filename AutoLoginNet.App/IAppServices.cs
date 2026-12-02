using AutoLoginNet.App.Infrastructure;
using AutoLoginNet.Presentation.Preferences;
using AutoLoginNet.Presentation.ViewModels;
using AutoLoginNet.App.ViewModels;
using AutoLoginNet.Auth;
using AutoLoginNet.Configuration;
using AutoLoginNet.Configuration.Yaml;
using AutoLoginNet.Credentials;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Hosts;
using AutoLoginNet.Network;
using AutoLoginNet.Services;
using AutoLoginNet.Updates;
using Microsoft.UI.Dispatching;

namespace AutoLoginNet.App;

/// <summary>
/// 组合根对外暴露的服务集合。
/// <para>
/// 视图模型依赖这个接口而不是 <see cref="AppServices"/> 具体类型：可测性来自「构造时注入依赖」，
/// 单测不必再经过 <c>App.Services</c> 静态属性；组合根仍是唯一的构造点。
/// </para>
/// <para>
/// 接口里的 <see cref="Dispatcher"/> 与几个 App 层具体类型（UiSettingsStore、SniFixService）仍带 UI/宿主色彩，
/// 是当前阶段的已知边界：要彻底脱离 WinUI，需要把视图模型迁到独立工程并把这些成员换成自定抽象。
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

    DispatcherQueue Dispatcher { get; }

    /// <summary>检测到配置文件被外部修改（参数是变化的文件名）。</summary>
    event EventHandler<IReadOnlyList<string>>? ConfigChangedExternally;

    bool TryClaimStartupAutoLogin();

    void MarkStartupLoginCompleted(bool succeeded);

    void RecreateHttpClient();

    void SetUpdateChannel(UpdateChannel channel);

    /// <summary>保存配置并抑制「外部修改」误报。</summary>
    SettingsSaveResult SaveSettings(AppOptions options);

    void ReloadOptions();
}
