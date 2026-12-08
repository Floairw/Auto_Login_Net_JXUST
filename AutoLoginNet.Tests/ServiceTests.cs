using AutoLoginNet.Auth;
using AutoLoginNet.Credentials;
using AutoLoginNet.Network;
using AutoLoginNet.Services;
using AutoLoginNet.Processes;
using ProcessRunner = AutoLoginNet.Windows.ProcessRunner;
using AutoLoginNet.Windows;

namespace AutoLoginNet.Tests;

[TestClass]
public sealed class LoginServiceTests
{
    [TestMethod]
    public async Task LoginAsync_Success_SavesCredentialAutomatically()
    {
        using var dir = new TempDirectory();
        var store = new JsonCredentialStore(dir.File("c.json"), new FakeCredentialProtector(), new RecordingLogService());
        var service = new LoginService(new StubAuthenticator(true), new StubDetector(), store, new RecordingLogService());

        LoginAttempt attempt = await service.LoginAsync("2024001", "pw", OperatorKind.Mobile);

        Assert.IsTrue(attempt.Result.IsSuccess);
        Assert.IsNotNull(store.Load(), "认证成功后应自动保存凭据以支持开机自启");
        Assert.AreEqual("2024001@cmcc", attempt.Result.RawResponse);
    }

    [TestMethod]
    public async Task LoginAsync_Failure_DoesNotSaveCredential()
    {
        using var dir = new TempDirectory();
        var store = new JsonCredentialStore(dir.File("c.json"), new FakeCredentialProtector(), new RecordingLogService());
        var service = new LoginService(new StubAuthenticator(false), new StubDetector(), store, new RecordingLogService());

        await service.LoginAsync("2024001", "wrong", OperatorKind.Campus);

        Assert.IsFalse(store.Exists, "认证失败时不应保存凭据");
    }

    [TestMethod]
    public async Task LoginAsync_AlreadyOnline_SavesCredential()
    {
        using var dir = new TempDirectory();
        var store = new JsonCredentialStore(dir.File("c.json"), new FakeCredentialProtector(), new RecordingLogService());
        var service = new LoginService(new StubAuthenticator(LoginStatus.AlreadyOnline), new StubDetector(), store, new RecordingLogService());

        LoginAttempt attempt = await service.LoginAsync("2024001", "unverified", OperatorKind.Campus);

        Assert.AreEqual(LoginStatus.AlreadyOnline, attempt.Result.Status);
        Assert.IsNotNull(store.Load(), "已在线时也要保存，否则已在线场景下重启读不到凭据（密码未经校验，失效时下次登录会失败提示）");
    }

    [TestMethod]
    public async Task LoginAsync_AlreadyOnlineWithSameAccount_KeepsSavedPassword()
    {
        // 已在线不会校验密码：此时用户输错密码也会被判为「已在线」，
        // 不能把磁盘上原本可用的凭据覆盖成错误密码
        using var dir = new TempDirectory();
        var store = new JsonCredentialStore(dir.File("c.json"), new FakeCredentialProtector(), new RecordingLogService());
        store.Save("2024001", "correct-password", OperatorKind.Campus);

        var service = new LoginService(new StubAuthenticator(LoginStatus.AlreadyOnline), new StubDetector(), store, new RecordingLogService());

        await service.LoginAsync("2024001", "wrong-password", OperatorKind.Campus);

        LoginCredential? saved = store.Load();
        Assert.IsNotNull(saved);
        Assert.AreEqual("correct-password", saved!.Password, "同账号已在线时不应覆盖已保存的密码");
    }

    [TestMethod]
    public async Task LoginAsync_AlreadyOnlineWithDifferentOperator_UpdatesCredential()
    {
        // 换了运营商属于真实的账号变化，应当写入新凭据
        using var dir = new TempDirectory();
        var store = new JsonCredentialStore(dir.File("c.json"), new FakeCredentialProtector(), new RecordingLogService());
        store.Save("2024001", "campus-password", OperatorKind.Campus);

        var service = new LoginService(new StubAuthenticator(LoginStatus.AlreadyOnline), new StubDetector(), store, new RecordingLogService());

        await service.LoginAsync("2024001", "telecom-password", OperatorKind.Telecom);

        LoginCredential? saved = store.Load();
        Assert.IsNotNull(saved);
        Assert.AreEqual(OperatorKind.Telecom, saved!.Operator);
        Assert.AreEqual("telecom-password", saved.Password);
    }

    [TestMethod]
    public async Task LoginAsync_DetectsNetworkByDefault()
    {
        var detector = new StubDetector();
        var service = NewService(new StubAuthenticator(true), detector);

        LoginAttempt attempt = await service.LoginAsync("u", "p", OperatorKind.Campus);

        Assert.IsTrue(detector.WasCalled, "默认应在认证前检测网络");
        Assert.IsNotNull(attempt.Snapshot);
    }

    [TestMethod]
    public async Task LoginAsync_SkipNetworkCheck_DoesNotProbe()
    {
        var detector = new StubDetector();
        var service = NewService(new StubAuthenticator(true), detector);

        LoginAttempt attempt = await service.LoginAsync("u", "p", OperatorKind.Campus, skipNetworkCheck: true);

        Assert.IsFalse(detector.WasCalled, "跳过检测时不应触发探测");
        Assert.IsNull(attempt.Snapshot);
    }

    private static LoginService NewService(IAuthenticator authenticator, INetworkDetector detector)
    {
        var store = new JsonCredentialStore(
            Path.Combine(Path.GetTempPath(), "aln_unused_" + Guid.NewGuid().ToString("N") + ".json"),
            new FakeCredentialProtector(),
            new RecordingLogService());

        return new LoginService(authenticator, detector, store, new RecordingLogService());
    }

    private sealed class StubAuthenticator : IAuthenticator
    {
        private readonly LoginStatus _status;

        public StubAuthenticator(bool succeed)
            : this(succeed ? LoginStatus.Success : LoginStatus.InvalidCredentials)
        {
        }

        public StubAuthenticator(LoginStatus status) => _status = status;

        public Task<LoginResult> LoginAsync(string account, string password, CancellationToken cancellationToken = default)
            => Task.FromResult(new LoginResult
            {
                Status = _status,
                RawResponse = account,
                ServerMessage = _status == LoginStatus.Success ? "ok" : "账号或密码错误",
            });
    }

    private sealed class StubDetector : INetworkDetector
    {
        public bool WasCalled { get; private set; }

        public Task<bool> WaitForReadyAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<NetworkSnapshot> DetectAsync(CancellationToken cancellationToken = default)
        {
            WasCalled = true;
            return Task.FromResult(new NetworkSnapshot(
                new ProbeResult("campus", true, TimeSpan.Zero, "", "HTTP"),
                new ProbeResult("external", false, TimeSpan.Zero, "", "ICMP"),
                AuthRequirement.Required,
                DateTimeOffset.Now));
        }
    }
}

[TestClass]
public sealed class ScheduledTaskAutoStartTests
{
    [TestMethod]
    public async Task SetEnabledAsync_DisablingNonExistentTask_Succeeds()
    {
        using var dir = new TempDirectory();
        string marker = dir.File("autostart.json");

        var service = new ScheduledTaskAutoStartService(new RecordingLogService(), marker);

        // 关键：任务名必须唯一，否则会与开发机上真实存在的自启任务互相干扰
        var command = new AutoStartCommand(
            "C:\\nonexistent\\app.exe",
            "--autostart",
            "AlnTestTask_" + Guid.NewGuid().ToString("N"));

        // 删除一个不存在的任务：schtasks 返回「找不到任务」，实现应视为成功
        bool ok = await service.SetEnabledAsync(enabled: false, command);

        Assert.IsTrue(ok, "取消一个本就不存在的任务应视为成功");
        Assert.IsFalse(service.IsEnabled);
    }

    [TestMethod]
    public void IsEnabled_WhenMarkerSaysDisabled_IsFalse()
    {
        using var dir = new TempDirectory();
        string marker = dir.File("autostart.json");

        // 显式写入「已关闭 + 唯一任务名」的期望状态，使断言不依赖宿主机上是否存在同名任务
        AutoStartMarker state = new(
            enabled: false,
            taskName: "AlnTestTask_" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(
            marker,
            System.Text.Json.JsonSerializer.Serialize(state, AppJsonContext.Default.AutoStartMarker));

        var service = new ScheduledTaskAutoStartService(new RecordingLogService(), marker);

        Assert.IsFalse(service.IsEnabled);
    }

    [TestMethod]
    public void IsEnabled_WhenMarkerSaysEnabledButTaskMissing_UsesMarkerAsIntent()
    {
        using var dir = new TempDirectory();
        string marker = dir.File("autostart.json");

        // 任务不存在时，标记文件代表用户意图；schtasks 明确返回「找不到任务」时应以实际为准，
        // 因此这里用唯一任务名构造「明确不存在」的场景，期望得到 false
        AutoStartMarker state = new(
            enabled: true,
            taskName: "AlnTestTask_" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(
            marker,
            System.Text.Json.JsonSerializer.Serialize(state, AppJsonContext.Default.AutoStartMarker));

        var service = new ScheduledTaskAutoStartService(new RecordingLogService(), marker);

        // 能明确查到「任务不存在」时，以实际状态为准，不应被标记文件误导
        Assert.IsFalse(service.IsEnabled, "查询到任务确实不存在时，不应仅凭标记文件报告已启用");
    }
}

[TestClass]
public sealed class NetUtilsTests
{
    [TestMethod]
    public void Quote_WrapsPathInQuotes()
        => Assert.AreEqual("\"C:\\Program Files\\App\\app.exe\"", NetUtils.Quote("C:\\Program Files\\App\\app.exe"));

    [TestMethod]
    public void Quote_DoesNotDoubleWrap()
        => Assert.AreEqual("\"C:\\app.exe\"", NetUtils.Quote("\"C:\\app.exe\""));

    [TestMethod]
    public void Quote_EscapesInnerQuotes()
        => Assert.AreEqual("\"a\\\"b\"", NetUtils.Quote("a\"b"));
}

[TestClass]
public sealed class ProcessRunnerTests
{
    [TestMethod]
    public async Task RunAsync_Timeout_KillsProcessAndReturnsFailure()
    {
        // 解释器启动本身有开销，上限给足但仍远小于被测进程的休眠时长
        ProcessOutcome outcome = await ProcessRunner.RunAsync(
            "powershell.exe",
            new[] { "-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 20" },
            timeoutMs: 1500);

        Assert.AreEqual(-1, outcome.ExitCode, "超时应返回失败退出码");
        StringAssert.Contains(outcome.StdErr, "执行超过");
    }

    [TestMethod]
    public async Task RunAsync_CapturesOutputAndExitCode()
    {
        ProcessOutcome outcome = await ProcessRunner.RunAsync(
            "cmd.exe",
            new[] { "/c", "echo hello" },
            timeoutMs: 10000);

        Assert.AreEqual(0, outcome.ExitCode);
        StringAssert.Contains(outcome.StdOut, "hello");
    }
}
