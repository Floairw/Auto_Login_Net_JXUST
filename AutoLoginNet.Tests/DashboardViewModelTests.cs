using AutoLoginNet.Auth;
using AutoLoginNet.Configuration;
using AutoLoginNet.Configuration.Yaml;
using AutoLoginNet.Credentials;
using AutoLoginNet.Network;
using AutoLoginNet.Presentation.Preferences;
using AutoLoginNet.Presentation.Services;
using AutoLoginNet.Presentation.ViewModels;

namespace AutoLoginNet.Tests;

/// <summary>
/// 首页视图模型的测试：登录重试、自动登录只执行一次、注销后的状态收敛。
/// 视图模型在 Presentation 工程里，测试只注入假服务，不需要 WinUI 宿主。
/// </summary>
[TestClass]
public sealed class DashboardViewModelTests
{
    [TestMethod]
    public async Task LoginAsync_TransientThenSuccess_RetriesAndSucceeds()
    {
        using var dir = new TempDirectory();
        var services = CreateServices(dir);
        services.Options.Startup.LoginRetryCount = 1;
        services.Options.Startup.LoginRetryDelaySeconds = 0;

        var login = new FakeLoginService(attempt => attempt < 2
            ? LoginResult.NetworkFailure("连接被拒绝", TimeSpan.Zero)
            : new LoginResult { Status = LoginStatus.Success });

        services.LoginService = login;
        var viewModel = CreateViewModel(services);
        viewModel.UserName = "2024001";
        viewModel.Password = "pw";

        await viewModel.LoginAsync();

        Assert.AreEqual(LoginStage.Succeeded, viewModel.Stage);
        Assert.AreEqual(2, login.CallCount, "瞬时故障应重试一次后成功");
        Assert.IsTrue(services.Session.Snapshot(DateTimeOffset.Now).IsOnline, "登录成功后会话应标记为在线");
    }

    [TestMethod]
    [DataRow("2024001", "")]
    [DataRow("", "pw")]
    public async Task LoginAsync_MissingCredential_DoesNotCallLoginService(string userName, string password)
    {
        using var dir = new TempDirectory();
        var services = CreateServices(dir);
        var login = new FakeLoginService(_ => new LoginResult { Status = LoginStatus.Success });
        services.LoginService = login;

        var viewModel = CreateViewModel(services);
        viewModel.UserName = userName;
        viewModel.Password = password;

        await viewModel.LoginAsync();

        Assert.AreEqual(0, login.CallCount, "账号或密码为空时不应发起认证");
        Assert.AreEqual(LoginStage.Idle, viewModel.Stage);
        Assert.IsFalse(viewModel.CanLogin, "缺少凭据时登录命令应保持不可用");
    }

    [TestMethod]
    [DataRow(false, 0)]
    [DataRow(true, 1)]
    public async Task LoginAsync_Success_NotifiesOnlyForAutomaticLogin(bool isAutomatic, int expectedNotifications)
    {
        // 手动登录成功时界面已经显示结果，不再用气泡打扰；
        // 启动时的自动登录发生在后台，成功也要通知
        using var dir = new TempDirectory();
        var services = CreateServices(dir);
        var notification = new FakeNotificationService();
        services.Notification = notification;
        services.LoginService = new FakeLoginService(_ => new LoginResult { Status = LoginStatus.Success });

        var viewModel = CreateViewModel(services);
        viewModel.UserName = "2024001";
        viewModel.Password = "pw";

        await viewModel.LoginAsync(isAutomatic: isAutomatic);

        Assert.AreEqual(LoginStage.Succeeded, viewModel.Stage);
        Assert.AreEqual(
            expectedNotifications,
            notification.Notifications.Count,
            isAutomatic ? "自动登录成功应发通知" : "手动登录成功不应打扰");
        if (isAutomatic)
        {
            Assert.AreEqual(NotificationLevel.Info, notification.Notifications[0].Level);
        }
    }

    [TestMethod]
    public async Task LogoutAsync_Success_MarksSessionOffline()
    {
        using var dir = new TempDirectory();
        var services = CreateServices(dir);
        services.LoginService = new FakeLoginService(_ => new LoginResult { Status = LoginStatus.Success });
        var logout = new FakeLogoutService { Status = LogoutStatus.Success };
        services.LogoutService = logout;

        var viewModel = CreateViewModel(services);
        viewModel.UserName = "2024001";
        viewModel.Password = "pw";

        await viewModel.LoginAsync();
        Assert.IsTrue(services.Session.Snapshot(DateTimeOffset.Now).IsOnline);

        await viewModel.LogoutAsync();

        Assert.AreEqual(1, logout.CallCount);
        Assert.IsFalse(services.Session.Snapshot(DateTimeOffset.Now).IsOnline, "注销成功后会话应离线");
        Assert.AreEqual(LoginStage.Idle, viewModel.Stage);
    }

    [TestMethod]
    public async Task LoginAsync_InvalidCredentials_ReportsFailureAndWarns()
    {
        using var dir = new TempDirectory();
        var services = CreateServices(dir);
        var notification = new FakeNotificationService();
        var login = new FakeLoginService(_ => new LoginResult
        {
            Status = LoginStatus.InvalidCredentials,
            ServerMessage = "账号或密码错误（测试）",
        });
        services.LoginService = login;
        services.Notification = notification;

        var viewModel = CreateViewModel(services);
        viewModel.UserName = "2024001";
        viewModel.Password = "wrong";

        await viewModel.LoginAsync();

        Assert.AreEqual(1, login.CallCount, "凭据错误不可重试");
        Assert.AreEqual(LoginStage.Failed, viewModel.Stage);
        Assert.AreEqual("账号或密码错误", viewModel.StatusTitle);
        Assert.AreEqual("账号或密码错误（测试）", viewModel.StatusMessage);
        Assert.AreEqual("登录失败，点击重试", viewModel.LoginButtonText);
        Assert.AreEqual(1, notification.Notifications.Count, "失败结果必须提醒，用户可能已切走窗口");
        Assert.AreEqual(NotificationLevel.Warning, notification.Notifications[0].Level);
    }

    [TestMethod]
    public async Task LoginAsync_TransientFailure_RetriesConfiguredTimesThenReportsNetworkError()
    {
        using var dir = new TempDirectory();
        var services = CreateServices(dir);
        services.Options.Startup.LoginRetryCount = 1;
        services.Options.Startup.LoginRetryDelaySeconds = 0;
        var login = new FakeLoginService(_ => LoginResult.NetworkFailure("连接被拒绝（测试）", TimeSpan.Zero));
        services.LoginService = login;

        var viewModel = CreateViewModel(services);
        viewModel.UserName = "2024001";
        viewModel.Password = "pw";

        await viewModel.LoginAsync();

        Assert.AreEqual(2, login.CallCount, "瞬时故障应按配置重试一次后放弃");
        Assert.IsNotNull(viewModel.LastResult);
        Assert.AreEqual(LoginStatus.NetworkError, viewModel.LastResult!.Status);
        Assert.AreEqual(LoginStage.Failed, viewModel.Stage);
        Assert.AreEqual("网络异常", viewModel.StatusTitle);
        StringAssert.Contains(viewModel.StatusMessage, "连接被拒绝（测试）");
        StringAssert.Contains(viewModel.StatusMessage, "排查建议：确认已连接校园网");
    }

    [TestMethod]
    public async Task TryAutoLoginOnStartupAsync_CalledTwice_LoginsOnce()
    {
        using var dir = new TempDirectory();
        var services = CreateServices(dir);
        services.UiSettings.Current.AutoLoginOnStartup = true;
        services.CredentialStore.Save("2024001", "pw", OperatorKind.Campus);

        var login = new FakeLoginService(_ => new LoginResult { Status = LoginStatus.Success });
        services.LoginService = login;

        var viewModel = CreateViewModel(services);

        bool first = await viewModel.TryAutoLoginOnStartupAsync();
        bool second = await viewModel.TryAutoLoginOnStartupAsync();

        Assert.IsTrue(first, "首次应发起自动登录");
        Assert.IsFalse(second, "同一次运行内不应再次自动登录");
        Assert.AreEqual(1, login.CallCount);
    }

    [TestMethod]
    public void LoginCommand_CanExecute_FollowsCredentialInput()
    {
        // 登录按钮只绑了 Command：输入框变化后命令必须重新求值，否则填好账号按钮仍是灰的
        using var dir = new TempDirectory();
        var services = CreateServices(dir);
        var viewModel = CreateViewModel(services);

        viewModel.UserName = string.Empty;
        viewModel.Password = string.Empty;
        Assert.IsFalse(viewModel.LoginCommand.CanExecute(null), "账号密码都为空时不能登录");

        int raised = 0;
        viewModel.LoginCommand.CanExecuteChanged += (_, _) => raised++;

        viewModel.UserName = "2024001";
        Assert.IsFalse(viewModel.LoginCommand.CanExecute(null), "只有账号时仍不能登录");

        viewModel.Password = "pw";

        Assert.IsTrue(viewModel.LoginCommand.CanExecute(null));
        Assert.IsTrue(raised > 0, "输入变化后必须通知命令重新求值");
    }

    /// <summary>只准备首页视图模型会用到的依赖，其余成员访问即抛「测试未准备」。</summary>
    private static FakeServices CreateServices(TempDirectory dir)
    {
        var log = new RecordingLogService();
        var options = new AppOptions();
        options.Normalize();

        var settings = new YamlSettingsService(dir.Path, log);
        var uiSettings = new UiSettingsStore(dir.File("ui-settings.json"), log);
        uiSettings.Load();

        var detector = new FakeNetworkDetector();

        return new FakeServices
        {
            Options = options,
            Log = log,
            Settings = settings,
            UiSettings = uiSettings,
            CredentialStore = new JsonCredentialStore(dir.File("credentials.json"), new FakeCredentialProtector(), log),
            Connectivity = new ConnectivityViewModel(detector),
            NetworkDetector = detector,
            AutoStart = new FakeAutoStartService(),
            Notification = new FakeNotificationService(),
            Session = new SessionStatusTracker(),
        };
    }

    private static DashboardViewModel CreateViewModel(FakeServices services)
        => new(services, services, services, services.Connectivity);
}