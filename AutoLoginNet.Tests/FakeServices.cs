using AutoLoginNet.Auth;
using AutoLoginNet.Configuration;
using AutoLoginNet.Configuration.Yaml;
using AutoLoginNet.Credentials;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Hosts;
using AutoLoginNet.Network;
using AutoLoginNet.Presentation.Preferences;
using AutoLoginNet.Presentation.Services;
using AutoLoginNet.Presentation.ViewModels;
using AutoLoginNet.Services;
using AutoLoginNet.Updates;

namespace AutoLoginNet.Tests;

/// <summary>
/// 未准备的测试依赖：访问时才抛异常，并带上成员名。
/// 旧写法用 <c>null!</c> 掩盖了「这个成员根本没准备」，空引用要到视图模型深处才炸，看不出缺的是谁。
/// </summary>
internal static class NotPrepared
{
    public static InvalidOperationException For(string member) => new($"测试未准备：{member}");
}

/// <summary>认证相关服务（凭据、认证、登录、注销）的测试替身。</summary>
internal sealed class FakeAuthServices : IAuthServices
{
    private ICredentialStore? _credentialStore;
    private IAuthenticator? _authenticator;
    private ILoginService? _loginService;
    private ILogoutService? _logoutService;

    public ICredentialStore CredentialStore
    {
        get => _credentialStore ?? throw NotPrepared.For(nameof(CredentialStore));
        set => _credentialStore = value;
    }

    public IAuthenticator Authenticator
    {
        get => _authenticator ?? throw NotPrepared.For(nameof(Authenticator));
        set => _authenticator = value;
    }

    public ILoginService LoginService
    {
        get => _loginService ?? throw NotPrepared.For(nameof(LoginService));
        set => _loginService = value;
    }

    public ILogoutService LogoutService
    {
        get => _logoutService ?? throw NotPrepared.For(nameof(LogoutService));
        set => _logoutService = value;
    }
}

/// <summary>基础服务（配置、日志、会话、诊断、生命周期）的测试替身。</summary>
internal sealed class FakeCoreServices : ICoreServices
{
    private ISettingsService? _settings;
    private SniFixService? _sniFix;
    private IAutoStartService? _autoStart;
    private IHostsFileService? _hostsFile;
    private DiagnosticsBundleService? _diagnostics;
    private ConfigHotReloadService? _configWatcher;

    private int _startupAutoLoginClaimed;

    public ISettingsService Settings
    {
        get => _settings ?? throw NotPrepared.For(nameof(Settings));
        set => _settings = value;
    }

    /// <summary>配置对象：视图模型只读取它，默认给一份未校正的默认值。</summary>
    public AppOptions Options { get; set; } = new();

    public ILogService Log { get; set; } = new RecordingLogService();

    public HttpClient HttpClient { get; } = new();

    public SessionStatusTracker Session { get; set; } = new();

    public SniFixService SniFix
    {
        get => _sniFix ?? throw NotPrepared.For(nameof(SniFix));
        set => _sniFix = value;
    }

    public IAutoStartService AutoStart
    {
        get => _autoStart ?? throw NotPrepared.For(nameof(AutoStart));
        set => _autoStart = value;
    }

    public IHostsFileService HostsFile
    {
        get => _hostsFile ?? throw NotPrepared.For(nameof(HostsFile));
        set => _hostsFile = value;
    }

    public DiagnosticsBundleService Diagnostics
    {
        get => _diagnostics ?? throw NotPrepared.For(nameof(Diagnostics));
        set => _diagnostics = value;
    }

    /// <summary>启动时的配置体检结果：没有问题时是一份空报告。</summary>
    public ConfigCheckReport ConfigCheck { get; set; } = ConfigCheckReport.Empty;

    public ConfigHotReloadService ConfigWatcher
    {
        get => _configWatcher ?? throw NotPrepared.For(nameof(ConfigWatcher));
        set => _configWatcher = value;
    }

    public string ExecutablePath { get; set; } = @"C:\test\AutoLoginNet.exe";

    public string Version { get; set; } = "2.3.0.0";

    public string AutoStartArgument { get; set; } = "--autostart";

    /// <summary>进程级取消标记：测试里等价于「进程一直存活」，不会取消。</summary>
    public CancellationToken LifetimeToken => CancellationToken.None;

    public bool? StartupLoginSucceeded { get; private set; }

    public event EventHandler<IReadOnlyList<string>>? ConfigChangedExternally
    {
        add { }
        remove { }
    }

    public bool TryClaimStartupAutoLogin()
        => Interlocked.CompareExchange(ref _startupAutoLoginClaimed, 1, 0) == 0;

    public void MarkStartupLoginCompleted(bool succeeded)
    {
        StartupLoginSucceeded = succeeded;
        TryClaimStartupAutoLogin();
    }

    public void RecreateHttpClient()
    {
        // 测试不做真实请求，只记录重建次数用于断言「失败不重建、成功且超时变化才重建」
        RecreateHttpClientCount++;
    }

    /// <summary><see cref="RecreateHttpClient"/> 被调用的次数。</summary>
    public int RecreateHttpClientCount { get; private set; }

    public SettingsSaveResult SaveSettings(AppOptions options) => Settings.Save(options);

    public ReloadOptionsResult ReloadOptions()
    {
        AppOptions loaded = Settings.Load();
        if (Settings.LoadFailed)
        {
            // 与真实实现一致：读取失败时保留当前生效的配置，只更新体检结果与日志
            string reason = Settings.LoadErrorDetail ?? "配置文件损坏或不可读";
            ConfigCheck = Settings.LastLoadReport ?? ConfigLoadReport.Create(null, reason);
            Log.Error($"重新加载配置失败，已保留当前生效的配置：{reason}", "配置");
            return ReloadOptionsResult.Fail(reason);
        }

        // 与真实实现一致：原地同步进共享实例，保留服务持有的 Options 引用
        Options.CopyFrom(loaded);
        ConfigCheck = Settings.LastLoadReport ?? ConfigValidator.Validate(Options);
        return ReloadOptionsResult.Success;
    }
}

/// <summary>网络工具相关服务（探测、DNS、网卡与跃点）的测试替身。</summary>
internal sealed class FakeNetworkToolsServices : INetworkToolsServices
{
    private INetworkDetector? _networkDetector;
    private IPingService? _pingService;
    private IDnsLatencyProbe? _dnsLatencyProbe;
    private INetworkAdapterResolver? _adapterResolver;
    private IDnsService? _dnsService;
    private IAdapterPriorityService? _adapterPriority;

    public INetworkDetector NetworkDetector
    {
        get => _networkDetector ?? throw NotPrepared.For(nameof(NetworkDetector));
        set => _networkDetector = value;
    }

    public IPingService PingService
    {
        get => _pingService ?? throw NotPrepared.For(nameof(PingService));
        set => _pingService = value;
    }

    public IDnsLatencyProbe DnsLatencyProbe
    {
        get => _dnsLatencyProbe ?? throw NotPrepared.For(nameof(DnsLatencyProbe));
        set => _dnsLatencyProbe = value;
    }

    public INetworkAdapterResolver AdapterResolver
    {
        get => _adapterResolver ?? throw NotPrepared.For(nameof(AdapterResolver));
        set => _adapterResolver = value;
    }

    public IDnsService DnsService
    {
        get => _dnsService ?? throw NotPrepared.For(nameof(DnsService));
        set => _dnsService = value;
    }

    public IAdapterPriorityService AdapterPriority
    {
        get => _adapterPriority ?? throw NotPrepared.For(nameof(AdapterPriority));
        set => _adapterPriority = value;
    }
}

/// <summary>更新相关服务（检查、下载与通道切换）的测试替身。</summary>
internal sealed class FakeUpdateServices : IUpdateServices
{
    private IUpdateChecker? _updateChecker;
    private IUpdateDownloader? _updateDownloader;

    public IUpdateChecker UpdateChecker
    {
        get => _updateChecker ?? throw NotPrepared.For(nameof(UpdateChecker));
        set => _updateChecker = value;
    }

    public IUpdateDownloader UpdateDownloader
    {
        get => _updateDownloader ?? throw NotPrepared.For(nameof(UpdateDownloader));
        set => _updateDownloader = value;
    }

    /// <summary>最后一次 <see cref="SetUpdateChannel"/> 的通道。</summary>
    public UpdateChannel Channel { get; private set; } = UpdateChannel.Stable;

    /// <summary>按调用顺序记录的通道切换，便于断言「切换后又被回退」。</summary>
    public List<UpdateChannel> RequestedChannels { get; } = new();

    public void SetUpdateChannel(UpdateChannel channel)
    {
        Channel = channel;
        RequestedChannels.Add(channel);
    }
}

/// <summary>界面相关服务（偏好、通知、调度、对话框、Shell、主题、忙碌条）的测试替身。</summary>
internal sealed class FakeUiServices : IUiServices
{
    private UiSettingsStore? _uiSettings;

    /// <summary>界面偏好：视图模型构造时就要读，测试需要显式准备真实的存储。</summary>
    public UiSettingsStore UiSettings
    {
        get => _uiSettings ?? throw NotPrepared.For(nameof(UiSettings));
        set => _uiSettings = value;
    }

    public INotificationService Notification { get; set; } = new FakeNotificationService();

    public IUiDispatcher Dispatcher { get; set; } = new FakeUiDispatcher();

    public IDialogService Dialog { get; set; } = new FakeDialogService();

    public IShellLauncher Shell { get; set; } = new FakeShellLauncher();

    public IThemeApplier Theme { get; set; } = new FakeThemeApplier();

    public IBusyIndicator Busy { get; set; } = new FakeBusyIndicator();

    /// <summary>最近一次「退出并启动安装器」请求携带的安装包路径；未请求时为 null。</summary>
    public string? UpdateInstallerPath { get; private set; }

    /// <summary>「退出并启动安装器」被请求的次数。</summary>
    public int ShutdownForUpdateCount { get; private set; }

    public Task ShutdownForUpdateAsync(string installerPath)
    {
        UpdateInstallerPath = installerPath;
        ShutdownForUpdateCount++;
        return Task.CompletedTask;
    }
}

/// <summary>
/// 五个小接口的聚合替身：实现 <see cref="IAppServices"/>，所有成员都委托给对应的小替身。
/// <para>
/// 视图模型的测试只需准备它真正会用到的成员，其余成员被访问时立刻抛异常（带成员名），
/// 不再靠 <c>null!</c> 掩盖缺失的依赖。
/// </para>
/// </summary>
internal sealed class FakeServices : IAppServices
{
    public FakeAuthServices Auth { get; } = new();

    public FakeCoreServices Core { get; } = new();

    public FakeNetworkToolsServices Network { get; } = new();

    public FakeUpdateServices Update { get; } = new();

    public FakeUiServices Ui { get; } = new();

    private ConnectivityViewModel? _connectivity;

    /// <summary>全局连通性：不再属于 <see cref="ICoreServices"/>，由测试按需准备后传给视图模型。</summary>
    public ConnectivityViewModel Connectivity
    {
        get => _connectivity ?? throw NotPrepared.For(nameof(Connectivity));
        set => _connectivity = value;
    }

    // ---------------- ICoreServices ----------------

    public ISettingsService Settings
    {
        get => Core.Settings;
        set => Core.Settings = value;
    }

    public AppOptions Options
    {
        get => Core.Options;
        set => Core.Options = value;
    }

    public ILogService Log
    {
        get => Core.Log;
        set => Core.Log = value;
    }

    public HttpClient HttpClient => Core.HttpClient;

    public SessionStatusTracker Session
    {
        get => Core.Session;
        set => Core.Session = value;
    }

    public SniFixService SniFix
    {
        get => Core.SniFix;
        set => Core.SniFix = value;
    }

    public IAutoStartService AutoStart
    {
        get => Core.AutoStart;
        set => Core.AutoStart = value;
    }

    public IHostsFileService HostsFile
    {
        get => Core.HostsFile;
        set => Core.HostsFile = value;
    }

    public DiagnosticsBundleService Diagnostics
    {
        get => Core.Diagnostics;
        set => Core.Diagnostics = value;
    }

    public ConfigCheckReport ConfigCheck
    {
        get => Core.ConfigCheck;
        set => Core.ConfigCheck = value;
    }

    public ConfigHotReloadService ConfigWatcher
    {
        get => Core.ConfigWatcher;
        set => Core.ConfigWatcher = value;
    }

    public string ExecutablePath
    {
        get => Core.ExecutablePath;
        set => Core.ExecutablePath = value;
    }

    public string Version
    {
        get => Core.Version;
        set => Core.Version = value;
    }

    public string AutoStartArgument
    {
        get => Core.AutoStartArgument;
        set => Core.AutoStartArgument = value;
    }

    public CancellationToken LifetimeToken => Core.LifetimeToken;

    public bool? StartupLoginSucceeded => Core.StartupLoginSucceeded;

    public event EventHandler<IReadOnlyList<string>>? ConfigChangedExternally
    {
        add => Core.ConfigChangedExternally += value;
        remove => Core.ConfigChangedExternally -= value;
    }

    public bool TryClaimStartupAutoLogin() => Core.TryClaimStartupAutoLogin();

    public void MarkStartupLoginCompleted(bool succeeded) => Core.MarkStartupLoginCompleted(succeeded);

    public void RecreateHttpClient() => Core.RecreateHttpClient();

    public SettingsSaveResult SaveSettings(AppOptions options) => Core.SaveSettings(options);

    public ReloadOptionsResult ReloadOptions() => Core.ReloadOptions();

    // ---------------- IAuthServices ----------------

    public ICredentialStore CredentialStore
    {
        get => Auth.CredentialStore;
        set => Auth.CredentialStore = value;
    }

    public IAuthenticator Authenticator
    {
        get => Auth.Authenticator;
        set => Auth.Authenticator = value;
    }

    public ILoginService LoginService
    {
        get => Auth.LoginService;
        set => Auth.LoginService = value;
    }

    public ILogoutService LogoutService
    {
        get => Auth.LogoutService;
        set => Auth.LogoutService = value;
    }

    // ---------------- INetworkToolsServices ----------------

    public INetworkDetector NetworkDetector
    {
        get => Network.NetworkDetector;
        set => Network.NetworkDetector = value;
    }

    public IPingService PingService
    {
        get => Network.PingService;
        set => Network.PingService = value;
    }

    public IDnsLatencyProbe DnsLatencyProbe
    {
        get => Network.DnsLatencyProbe;
        set => Network.DnsLatencyProbe = value;
    }

    public INetworkAdapterResolver AdapterResolver
    {
        get => Network.AdapterResolver;
        set => Network.AdapterResolver = value;
    }

    public IDnsService DnsService
    {
        get => Network.DnsService;
        set => Network.DnsService = value;
    }

    public IAdapterPriorityService AdapterPriority
    {
        get => Network.AdapterPriority;
        set => Network.AdapterPriority = value;
    }

    // ---------------- IUpdateServices ----------------

    public IUpdateChecker UpdateChecker
    {
        get => Update.UpdateChecker;
        set => Update.UpdateChecker = value;
    }

    public IUpdateDownloader UpdateDownloader
    {
        get => Update.UpdateDownloader;
        set => Update.UpdateDownloader = value;
    }

    public void SetUpdateChannel(UpdateChannel channel) => Update.SetUpdateChannel(channel);

    // ---------------- IUiServices ----------------

    public UiSettingsStore UiSettings
    {
        get => Ui.UiSettings;
        set => Ui.UiSettings = value;
    }

    public INotificationService Notification
    {
        get => Ui.Notification;
        set => Ui.Notification = value;
    }

    public IUiDispatcher Dispatcher
    {
        get => Ui.Dispatcher;
        set => Ui.Dispatcher = value;
    }

    public IDialogService Dialog
    {
        get => Ui.Dialog;
        set => Ui.Dialog = value;
    }

    public IShellLauncher Shell
    {
        get => Ui.Shell;
        set => Ui.Shell = value;
    }

    public IThemeApplier Theme
    {
        get => Ui.Theme;
        set => Ui.Theme = value;
    }

    public IBusyIndicator Busy
    {
        get => Ui.Busy;
        set => Ui.Busy = value;
    }

    public Task ShutdownForUpdateAsync(string installerPath) => Ui.ShutdownForUpdateAsync(installerPath);
}
