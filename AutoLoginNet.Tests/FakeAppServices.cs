using AutoLoginNet.Auth;
using AutoLoginNet.Network;
using AutoLoginNet.Presentation.Services;
using AutoLoginNet.Services;

namespace AutoLoginNet.Tests;

/// <summary>记录通知调用的通知服务替身。</summary>
/// <remarks>
/// 视图模型测试共用的小替身。
/// 整个 IAppServices 的实现已按小接口拆分到 FakeServices.cs；
/// 这里只保留与具体业务无关的叶子替身（通知、界面、登录、自启、网络探测）。
/// </remarks>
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
        bool persistCredential = true,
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
