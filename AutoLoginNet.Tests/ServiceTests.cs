using AutoLoginNet.Auth;
using AutoLoginNet.Credentials;
using AutoLoginNet.Network;
using AutoLoginNet.Services;
using AutoLoginNet.Processes;
using ProcessRunner = AutoLoginNet.Windows.ProcessRunner;
using AutoLoginNet.Windows;
using System.Text;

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

// 真实调用 schtasks 查询/删除计划任务，按 Integration 归类，便于在无计划任务的机器上过滤掉。
[TestClass]
[TestCategory("Integration")]
public sealed class ScheduledTaskAutoStartTests
{
    [TestMethod]
    public async Task SetEnabledAsync_DisablingNonExistentTask_Succeeds()
    {
        RequireSchTasksAvailable();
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
    public void IsEnabled_WhenMarkerSaysEnabledButTaskMissing_ReportsActualState()
    {
        RequireSchTasksAvailable();
        using var dir = new TempDirectory();
        string marker = dir.File("autostart.json");

        // 任务不存在时，标记文件只代表用户意图；schtasks 明确返回「找不到任务」时应以实际为准，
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

    /// <summary>测试宿主为低完整性（如沙箱）时 schtasks 无法访问任务计划程序，真实集成用例应跳过而非误报实现失败。</summary>
    private static void RequireSchTasksAvailable()
    {
        ProcessOutcome outcome = AutoLoginNet.Processes.ProcessRunner.Run(
            "schtasks.exe",
            new[] { "/Query", "/FO", "CSV", "/NH" },
            10000,
            outputEncoding: AutoLoginNet.Processes.ProcessRunner.SystemAnsiEncoding);
        if (outcome.ExitCode != 0)
        {
            Assert.Inconclusive("当前测试宿主无法调用 schtasks（通常是低完整性或沙箱环境）：" + outcome.Diagnostic);
        }
    }
}

[TestClass]
public sealed class ScheduledTaskAutoStartServiceTests
{
    private const string TaskName = "AlnUnitTask";

    [DataRow("ERROR: Access is denied.", "")]
    [DataRow("", "ERROR: The service has not been started.")]
    [TestMethod]
    public async Task Delete_WhenQueryAlsoFails_ReturnsFailure(string queryStdOut, string queryStdErr)
    {
        using var dir = new TempDirectory();
        string marker = dir.File("autostart.json");
        var runner = new FakeSchTasksRunner(
            new ProcessOutcome(1, "ERROR: Access is denied.", string.Empty),
            new ProcessOutcome(1, queryStdOut, queryStdErr));
        var service = new ScheduledTaskAutoStartService(new RecordingLogService(), marker, runner);

        bool ok = await service.SetEnabledAsync(false, Command());

        Assert.IsFalse(ok, "查询因权限或服务故障失败时，不能把删除失败误报为已取消");
        Assert.IsFalse(string.IsNullOrWhiteSpace(service.LastError), "失败必须给出原因");
        Assert.IsFalse(File.Exists(marker), "失败时不能写入已关闭的期望状态标记");
    }

    [DataRow("")]
    [DataRow("\"\\OtherTask\",\"N/A\",\"Ready\"")]
    [TestMethod]
    public async Task Delete_WhenQueryListLacksTask_ReturnsSuccess(string queryList)
    {
        using var dir = new TempDirectory();
        string marker = dir.File("autostart.json");
        var runner = new FakeSchTasksRunner(
            new ProcessOutcome(1, "ERROR: The system cannot find the file specified.", string.Empty),
            new ProcessOutcome(0, queryList, string.Empty));
        var service = new ScheduledTaskAutoStartService(new RecordingLogService(), marker, runner);

        bool ok = await service.SetEnabledAsync(false, Command());

        Assert.IsTrue(ok, "全量任务列表明确不含该任务时，取消操作应视为成功");
        Assert.IsTrue(File.Exists(marker), "成功后应写入期望状态标记");
        Assert.IsTrue(runner.Calls.Any(call => call.Length > 0 && call[0] == "/Delete"));
        Assert.IsTrue(runner.Calls.Any(call => call.Length > 0 && call[0] == "/Query"));
    }

    [TestMethod]
    public async Task Delete_WhenQueryListStillContainsTask_ReturnsFailure()
    {
        using var dir = new TempDirectory();
        string marker = dir.File("autostart.json");
        var runner = new FakeSchTasksRunner(
            new ProcessOutcome(1, "ERROR: Access is denied.", string.Empty),
            new ProcessOutcome(0, "\"\\AlnUnitTask\",\"N/A\",\"Ready\"\r\n", string.Empty));
        var service = new ScheduledTaskAutoStartService(new RecordingLogService(), marker, runner);

        bool ok = await service.SetEnabledAsync(false, Command());

        Assert.IsFalse(ok, "删除失败且任务列表里仍有该任务时必须返回失败");
        Assert.IsFalse(string.IsNullOrWhiteSpace(service.LastError), "失败必须给出原因");
        Assert.IsFalse(File.Exists(marker), "失败时不能写入已关闭的期望状态标记");
    }

    [TestMethod]
    public async Task Delete_WhenQuerySucceededButNoTasks_ReturnsSuccess()
    {
        using var dir = new TempDirectory();
        var runner = new FakeSchTasksRunner(
            new ProcessOutcome(1, "ERROR: The system cannot find the file specified.", string.Empty),
            new ProcessOutcome(0, "INFO: There are no scheduled tasks presently available at your access level.", string.Empty));
        var service = new ScheduledTaskAutoStartService(new RecordingLogService(), dir.File("autostart.json"), runner);

        bool ok = await service.SetEnabledAsync(false, Command());

        Assert.IsTrue(ok, "查询成功但没有任何任务时，应视为任务不存在");
    }

    [TestMethod]
    public void IsEnabled_WhenQuerySucceededButNoTasks_ReturnsFalse()
    {
        using var dir = new TempDirectory();
        string marker = dir.File("autostart.json");
        File.WriteAllText(
            marker,
            System.Text.Json.JsonSerializer.Serialize(
                new AutoStartMarker(enabled: true, taskName: TaskName),
                AppJsonContext.Default.AutoStartMarker));
        var runner = new FakeSchTasksRunner(
            new ProcessOutcome(0, "INFO: There are no scheduled tasks presently available at your access level.", string.Empty));
        var service = new ScheduledTaskAutoStartService(new RecordingLogService(), marker, runner);

        Assert.IsFalse(service.IsEnabled, "查询成功但没有任务输出时，不应仅凭标记文件报告已启用");
    }

    private static AutoStartCommand Command()
        => new("C:\\nonexistent\\app.exe", "--autostart", TaskName);

    private sealed class FakeSchTasksRunner : ScheduledTaskAutoStartService.ISchTasksRunner
    {
        private readonly Queue<ProcessOutcome> _outcomes;

        public FakeSchTasksRunner(params ProcessOutcome[] outcomes)
            => _outcomes = new Queue<ProcessOutcome>(outcomes);

        public List<string[]> Calls { get; } = new();

        public Task<ProcessOutcome> RunAsync(CancellationToken cancellationToken, params string[] args)
        {
            Calls.Add(args);
            return Task.FromResult(Next(args));
        }

        public ProcessOutcome Run(params string[] args)
        {
            Calls.Add(args);
            return Next(args);
        }

        private ProcessOutcome Next(string[] args)
            => _outcomes.Count > 0
                ? _outcomes.Dequeue()
                : throw new InvalidOperationException("未预期的 schtasks 调用：" + string.Join(' ', args));
    }
}

[TestClass]
public sealed class NetUtilsTests
{
    [TestMethod]
    [DataRow(@"C:\Program Files\App\app.exe", @"""C:\Program Files\App\app.exe""")]
    [DataRow(@"""C:\app.exe""", @"""C:\app.exe""")]
    [DataRow("a\"b", "\"a\\\"b\"")]
    public void Quote_NormalizesPathForCommandLine(string input, string expected)
        => Assert.AreEqual(expected, NetUtils.Quote(input), input);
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

    [TestMethod]
    public async Task RunAsync_DefaultEncoding_DecodesUtf8Bytes()
    {
        // netsh/sc 在 Windows 11 上按 UTF-8 输出中文；默认不能按控制台代码页 GBK 解码
        const string sample = "中文";
        string rawBytes = string.Join(",", Encoding.UTF8.GetBytes(sample).Select(b => b.ToString()));
        string command = "$b=[byte[]](" + rawBytes + ");$s=[Console]::OpenStandardOutput();$s.Write($b,0,$b.Length);$s.Flush()";

        ProcessOutcome outcome = await ProcessRunner.RunAsync(
            "powershell.exe",
            new[] { "-NoProfile", "-NonInteractive", "-Command", command },
            timeoutMs: 15000);

        Assert.AreEqual(0, outcome.ExitCode, outcome.Diagnostic);
        Assert.AreEqual(sample, outcome.StdOut, "子进程默认应按 UTF-8 解码中文");
    }

    [TestMethod]
    public async Task RunAsync_ExplicitSystemAnsiEncoding_DecodesGbkBytes()
    {
        Encoding systemAnsi = AutoLoginNet.Processes.ProcessRunner.SystemAnsiEncoding;
        string sample = new[] { "中文", "café", "Привет", "日本語" }
            .First(text => systemAnsi.GetString(systemAnsi.GetBytes(text)) == text);
        string rawBytes = string.Join(",", systemAnsi.GetBytes(sample).Select(b => b.ToString()));
        string command = "$b=[byte[]](" + rawBytes + ");$s=[Console]::OpenStandardOutput();$s.Write($b,0,$b.Length);$s.Flush()";

        ProcessOutcome outcome = await ProcessRunner.RunAsync(
            "powershell.exe",
            new[] { "-NoProfile", "-NonInteractive", "-Command", command },
            timeoutMs: 15000,
            outputEncoding: systemAnsi);

        Assert.AreEqual(0, outcome.ExitCode, outcome.Diagnostic);
        Assert.AreEqual(sample, outcome.StdOut, "schtasks 等显式指定系统 ANSI 的调用应按 GBK 解码");
    }
}
