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
/// 视图模型的测试替身组合：只真实实现视图模型实际会碰到的成员，
/// 其余留 null! —— 测试一旦访问到未准备的依赖会立刻失败，而不是悄悄给出默认值。
/// </summary>
internal sealed class FakeAppServices : IAppServices
{
    private int _startupAutoLoginClaimed;

    public ISettingsService Settings { get; set; } = null!;

    public AppOptions Options { get; set; } = new();

    public ILogService Log { get; set; } = new RecordingLogService();

    public HttpClient HttpClient { get; } = new();

    public IUpdateChecker UpdateChecker { get; set; } = null!;

    public IUpdateDownloader UpdateDownloader { get; set; } = null!;

    public ICredentialStore CredentialStore { get; set; } = null!;

    public IAuthenticator Authenticator { get; set; } = null!;

    public ILoginService LoginService { get; set; } = null!;

    public ILogoutService LogoutService { get; set; } = null!;

    public INetworkDetector NetworkDetector { get; set; } = null!;

    public IPingService PingService { get; set; } = null!;

    public IDnsLatencyProbe DnsLatencyProbe { get; set; } = null!;

    public INetworkAdapterResolver AdapterResolver { get; set; } = null!;

    public IDnsService DnsService { get; set; } = null!;

    public IAdapterPriorityService AdapterPriority { get; set; } = null!;

    public IAutoStartService AutoStart { get; set; } = null!;

    public IHostsFileService HostsFile { get; set; } = null!;

    public UiSettingsStore UiSettings { get; set; } = null!;

    public SniFixService SniFix { get; set; } = null!;

    public INotificationService Notification { get; set; } = new FakeNotificationService();

    public DiagnosticsBundleService Diagnostics { get; set; } = null!;

    public ConfigCheckReport ConfigCheck { get; set; } = new(Array.Empty<ConfigIssue>());

    public ConfigHotReloadService ConfigWatcher { get; set; } = null!;

    public SessionStatusTracker Session { get; set; } = new();

    public ConnectivityViewModel Connectivity { get; set; } = null!;

    public bool? StartupLoginSucceeded { get; private set; }

    public string ExecutablePath { get; set; } = @"C:\test\AutoLoginNet.exe";

    public string Version { get; set; } = "2.3.0.0";

    public string AutoStartArgument { get; set; } = "--autostart";

    public IUiDispatcher Dispatcher { get; set; } = new FakeUiDispatcher();

    public IDialogService Dialog { get; set; } = new FakeDialogService();

    public IShellLauncher Shell { get; set; } = new FakeShellLauncher();

    public IThemeApplier Theme { get; set; } = new FakeThemeApplier();

    public IBusyIndicator Busy { get; set; } = new FakeBusyIndicator();

    public bool ShutdownRequested { get; private set; }

    public void Shutdown() => ShutdownRequested = true;

    public event EventHandler<IReadOnlyList<string>>? ConfigChangedExternally;

    public bool TryClaimStartupAutoLogin()
        => Interlocked.CompareExchange(ref _startupAutoLoginClaimed, 1, 0) == 0;

    public void MarkStartupLoginCompleted(bool succeeded)
    {
        StartupLoginSucceeded = succeeded;
        TryClaimStartupAutoLogin();
    }

    public void RecreateHttpClient()
    {
    }

    public void SetUpdateChannel(UpdateChannel channel) => Options.Update.Channel = channel;

    public SettingsSaveResult SaveSettings(AppOptions options) => Settings.Save(options);

    public void ReloadOptions()
    {
    }

    /// <summary>测试里没有真实的配置变更来源，保留事件不触发即可。</summary>
    public void RaiseConfigChanged(IReadOnlyList<string> files) => ConfigChangedExternally?.Invoke(this, files);
}

internal sealed class FakeNotificationService : INotificationService
{
    public List<(string Title, string Message, NotificationLevel Level)> Notifications { get; } = new();

    public void Notify(string title, string message, NotificationLevel level = NotificationLevel.Info)
        => Notifications.Add((title, message, level));
}

internal sealed class FakeUiDispatcher : IUiDispatcher
{
    public bool HasThreadAccess => true;

    public bool TryEnqueue(Action action)
    {
        action();
        return true;
    }
}

internal sealed class FakeDialogService : IDialogService
{
    public bool ConfirmResult { get; set; } = true;

    public List<string> Messages { get; } = new();

    public Task<bool> ConfirmAsync(string title, string message, string confirmText = "确定")
        => Task.FromResult(ConfirmResult);

    public Task<bool> ShowMessageAsync(string title, string message)
    {
        Messages.Add(message);
        return Task.FromResult(true);
    }
}

internal sealed class FakeShellLauncher : IShellLauncher
{
    public List<string> OpenedPaths { get; } = new();

    public List<string> OpenedUrls { get; } = new();

    public void OpenFolder(string path) => OpenedPaths.Add(path);

    public void OpenUrl(string url) => OpenedUrls.Add(url);

    public bool TryRunFile(string path) => true;

    public bool TryOpenFileAsAdministrator(string path) => true;
}

internal sealed class FakeThemeApplier : IThemeApplier
{
    public ThemeMode Current { get; private set; } = ThemeMode.System;

    public void Apply(ThemeMode mode) => Current = mode;
}

internal sealed class FakeBusyIndicator : IBusyIndicator
{
    public bool IsBusy { get; private set; }

    public void SetBusy(bool busy) => IsBusy = busy;
}

/// <summary>按调用次数返回结果的登录服务替身。</summary>
internal sealed class FakeLoginService : ILoginService
{
    private readonly Func<int, LoginResult> _resultForAttempt;

    public FakeLoginService(Func<int, LoginResult> resultForAttempt)
        => _resultForAttempt = resultForAttempt;

    public int CallCount { get; private set; }

    public Task<LoginAttempt> LoginAsync(
        string userName,
        string password,
        OperatorKind @operator,
        bool skipNetworkCheck = false,
        CancellationToken cancellationToken = default)
    {
        CallCount++;

        LoginResult result = _resultForAttempt(CallCount);
        return Task.FromResult(new LoginAttempt(result, null, DateTimeOffset.Now));
    }
}

internal sealed class FakeLogoutService : ILogoutService
{
    public LogoutStatus Status { get; set; } = LogoutStatus.Success;

    public int CallCount { get; private set; }

    public Task<LogoutResult> LogoutAsync(CancellationToken cancellationToken = default)
    {
        CallCount++;
        return Task.FromResult(new LogoutResult(Status, "已注销", string.Empty, string.Empty, TimeSpan.Zero));
    }
}

internal sealed class FakeAutoStartService : IAutoStartService
{
    public bool IsEnabled { get; set; }

    public string? LastError { get; private set; }

    public Task<bool> SetEnabledAsync(bool enabled, AutoStartCommand command, CancellationToken cancellationToken = default)
    {
        IsEnabled = enabled;
        return Task.FromResult(true);
    }
}

/// <summary>可切换返回内容的网络探测替身。</summary>
internal sealed class FakeNetworkDetector : INetworkDetector
{
    public bool Online { get; set; }

    public Task<bool> WaitForReadyAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task<NetworkSnapshot> DetectAsync(CancellationToken cancellationToken = default)
    {
        var campus = new ProbeResult("campus", true, TimeSpan.Zero, string.Empty, "HTTP");
        var external = new ProbeResult("external", Online, TimeSpan.Zero, string.Empty, "ICMP");

        return Task.FromResult(new NetworkSnapshot(
            campus,
            external,
            Online ? AuthRequirement.NotRequired : AuthRequirement.Required,
            DateTimeOffset.Now));
    }
}
