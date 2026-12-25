using AutoLoginNet.Configuration;
using AutoLoginNet.Configuration.Yaml;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Hosts;
using AutoLoginNet.Network;
using AutoLoginNet.Services;

namespace AutoLoginNet.Presentation.Services;

/// <summary>
/// 与业务无关的基础服务：配置、日志、会话、诊断与生命周期。
/// 视图模型只声明自己真正用到的接口，避免拿到整个服务集合。
/// </summary>
public interface ICoreServices
{
    ISettingsService Settings { get; }

    AppOptions Options { get; }

    ILogService Log { get; }

    HttpClient HttpClient { get; }

    SessionStatusTracker Session { get; }

    SniFixService SniFix { get; }

    IAutoStartService AutoStart { get; }

    IHostsFileService HostsFile { get; }

    DiagnosticsBundleService Diagnostics { get; }

    ConfigCheckReport ConfigCheck { get; }

    ConfigHotReloadService ConfigWatcher { get; }

    /// <summary>进程退出时取消：在飞的登录/注销/下载应尽快结束。</summary>
    CancellationToken LifetimeToken { get; }

    /// <summary>当前可执行文件路径（注册开机自启用）。</summary>
    string ExecutablePath { get; }

    /// <summary>程序版本号（界面与诊断包展示用）。</summary>
    string Version { get; }

    /// <summary>开机自启参数。</summary>
    string AutoStartArgument { get; }

    bool? StartupLoginSucceeded { get; }

    /// <summary>检测到配置文件被外部修改（参数是变化的文件名）。</summary>
    event EventHandler<IReadOnlyList<string>>? ConfigChangedExternally;

    bool TryClaimStartupAutoLogin();

    void MarkStartupLoginCompleted(bool succeeded);

    void RecreateHttpClient();

    /// <summary>保存配置并抑制「外部修改」误报。</summary>
    SettingsSaveResult SaveSettings(AppOptions options);

    /// <summary>重新加载配置并应用到现有服务；读取失败时保持当前配置不变并返回失败原因。</summary>
    ReloadOptionsResult ReloadOptions();
}
