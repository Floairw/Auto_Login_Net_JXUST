using AutoLoginNet.Configuration;
using AutoLoginNet.Network;
using AutoLoginNet.Presentation.Preferences;
using AutoLoginNet.Presentation.Services;
using AutoLoginNet.Presentation.ViewModels;
using AutoLoginNet.Services;
using AutoLoginNet.SniFix;

namespace AutoLoginNet.Tests;

/// <summary>
/// 网络工具页的守卫分支：没有前置条件时只给提示，绝不去改系统设置。
/// 这些分支是「点错按钮会不会动到系统网络配置」的最后一道防线，必须单独钉住。
/// </summary>
[TestClass]
public sealed class NetworkToolsViewModelTests
{
    [TestMethod]
    public async Task ApplyRecommendedAsync_WithoutMeasure_AsksToMeasureFirst()
    {
        // 没测过延迟就没有推荐值，此时点「应用推荐」必须只提示
        using var dir = new TempDirectory();
        var services = CreateServices(dir, hostsEnabled: true);
        var dns = new FakeDnsService();
        services.DnsService = dns;

        var viewModel = new NetworkToolsViewModel(services, services, services);

        await viewModel.Dns.ApplyRecommendedAsync();

        Assert.AreEqual("请先完成 DNS 延迟测试。", viewModel.Dns.DnsStatus);
        Assert.AreEqual(0, dns.ApplyCount, "没有推荐值时不应改动网卡的 DNS");
    }

    [TestMethod]
    public async Task SetSystemPreferredAsync_WithoutAdapter_ReportsUnavailable()
    {
        // 视图模型构造后尚未解析到上网网卡（_adapter 为 null），等同于本机没有可用网卡
        using var dir = new TempDirectory();
        var services = CreateServices(dir, hostsEnabled: true);
        var priority = new FakeAdapterPriorityService();
        services.AdapterPriority = priority;

        var viewModel = new NetworkToolsViewModel(services, services, services);

        await viewModel.Adapter.SetSystemPreferredAsync();

        StringAssert.Contains(viewModel.Adapter.AdapterPriorityStatus, "无法设为系统首选");
        Assert.AreEqual(0, priority.ApplyCount, "没有网卡时不应去改系统跃点");
    }

    [TestMethod]
    public async Task RestoreAdapterPriorityAsync_WithoutSnapshot_ReportsNoRecord()
    {
        using var dir = new TempDirectory();
        var services = CreateServices(dir, hostsEnabled: true);
        var priority = new FakeAdapterPriorityService { HasSnapshot = false };
        services.AdapterPriority = priority;

        var viewModel = new NetworkToolsViewModel(services, services, services);
        Assert.IsFalse(viewModel.Adapter.CanRestoreAdapterPriority, "没有快照时「恢复」不应可用");

        await viewModel.Adapter.RestoreAdapterPriorityAsync();

        StringAssert.Contains(viewModel.Adapter.AdapterPriorityStatus, "没有可恢复的跃点记录");
        Assert.AreEqual(0, priority.RestoreCount);
    }

    [TestMethod]
    public async Task SetHostsEnabledAsync_WhenFeatureDisabled_DoesNotWriteHosts()
    {
        // 配置里关掉 hosts 功能后，界面开关即使被触发也不能再碰 hosts 文件
        using var dir = new TempDirectory();
        var services = CreateServices(dir, hostsEnabled: false);
        var hosts = new FakeHostsFileService();
        services.HostsFile = hosts;

        var viewModel = new NetworkToolsViewModel(services, services, services);
        Assert.IsFalse(viewModel.Hosts.HostsFeatureEnabled, "配置应关闭 hosts 功能");

        await viewModel.Hosts.SetHostsEnabledAsync(true);

        Assert.AreEqual(0, hosts.ApplyCount, "hosts 功能关闭时不应写入托管块");
        Assert.AreEqual(0, hosts.RestoreCount);
        Assert.IsNull(services.UiSettings.Current.CampusHostsPreferred, "功能关闭时不应记录偏好");
    }

    [TestMethod]
    public async Task SetHostsEnabledAsync_OnSuccess_PersistsCampusHostsPreference()
    {
        using var dir = new TempDirectory();
        var services = CreateServices(dir, hostsEnabled: true);
        var viewModel = new NetworkToolsViewModel(services, services, services);

        await viewModel.Hosts.SetHostsEnabledAsync(true);
        Assert.AreEqual(true, services.UiSettings.Current.CampusHostsPreferred);

        await viewModel.Hosts.SetHostsEnabledAsync(false);
        Assert.AreEqual(false, services.UiSettings.Current.CampusHostsPreferred);

        // 偏好必须落盘：重启后守卫仍按用户选择恢复
        var reloaded = new UiSettingsStore(services.UiSettings.FilePath);
        reloaded.Load();
        Assert.AreEqual(false, reloaded.Current.CampusHostsPreferred);
    }

    [TestMethod]
    public async Task PingAsync_WhileRunning_IgnoresSecondRequest()
    {
        // 连点会让多次 ping 并发，最后完成的那个覆盖结果：执行期间必须拒绝新的请求
        using var dir = new TempDirectory();
        var services = CreateServices(dir, hostsEnabled: true);
        var ping = new BlockingPingService();
        services.PingService = ping;

        var viewModel = new NetworkToolsViewModel(services, services, services)
        {
            PingTarget = "baidu.com",
        };

        Task first = viewModel.PingAsync();
        Assert.IsTrue(viewModel.IsPinging, "Ping 执行期间应处于忙碌态");
        Assert.IsFalse(viewModel.CanPing, "执行期间不允许再次点 Ping");

        await viewModel.PingAsync();
        Assert.AreEqual(1, ping.CallCount, "第二次点击不应再发一次 ping");

        ping.Complete(new ProbeResult("baidu.com", true, TimeSpan.FromMilliseconds(5), string.Empty, "ICMP"));
        await first;

        Assert.IsFalse(viewModel.IsPinging);
        Assert.IsTrue(viewModel.CanPing);
    }

    [TestMethod]
    public async Task RunSniSelfCheckAsync_WritesEachItemAndSummaryToLog()
    {
        const string SummaryPrefix = "SNI 修复自检完成：";
        using var dir = new TempDirectory();
        var services = CreateServices(dir, hostsEnabled: true);
        var log = (RecordingLogService)services.Log;
        var viewModel = new NetworkToolsViewModel(services, services, services);

        await viewModel.Sni.RunSniSelfCheckAsync();

        List<string> itemLines = log.Entries
            .Where(entry => entry.Message.StartsWith("SNI 自检·", StringComparison.Ordinal))
            .Select(entry => entry.Message)
            .ToList();
        Assert.AreEqual(5, itemLines.Count, "五个检查项都应逐条写入日志");

        string[] expectedNames =
        {
            SniFixSelfCheck.ConfigCheckName,
            SniFixSelfCheck.ProxyCheckName,
            SniFixSelfCheck.PortCheckName,
            SniFixSelfCheck.HostsCheckName,
            SniFixSelfCheck.DriverCheckName,
        };
        for (int i = 0; i < expectedNames.Length; i++)
        {
            string prefix = $"SNI 自检·{expectedNames[i]}：";
            Assert.IsTrue(
                itemLines[i].StartsWith(prefix, StringComparison.Ordinal),
                $"第 {i + 1} 条自检日志应为「{expectedNames[i]}」，实际：{itemLines[i]}");
        }

        string? summaryLine = log.Entries
            .SingleOrDefault(entry => entry.Message.StartsWith(SummaryPrefix, StringComparison.Ordinal))
            ?.Message;
        Assert.IsNotNull(summaryLine, "自检总结应写入日志");
        string summary = summaryLine![SummaryPrefix.Length..];
        Assert.IsFalse(string.IsNullOrWhiteSpace(summary), "自检摘要不能为空");
        Assert.IsTrue(
            viewModel.Sni.SniFixStatus.StartsWith($"自检：{summary}。", StringComparison.Ordinal),
            "界面状态应展示与日志一致的摘要");
    }

    /// <summary>Ping 挂起直到测试放行：用于验证执行期间的互斥。</summary>
    private sealed class BlockingPingService : IPingService
    {
        private readonly TaskCompletionSource<ProbeResult> _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int CallCount { get; private set; }

        public async Task<ProbeResult> PingAsync(
            string host,
            int timeoutMs = 2000,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return await _gate.Task;
        }

        public void Complete(ProbeResult result) => _gate.TrySetResult(result);
    }

    /// <summary>准备网络工具页会用到的全部依赖；只有真正用到的成员才会被访问。</summary>
    private static FakeServices CreateServices(TempDirectory dir, bool hostsEnabled)
    {
        var log = new RecordingLogService();
        var options = new AppOptions();
        options.Normalize();
        options.Hosts.Enabled = hostsEnabled;

        var uiSettings = new UiSettingsStore(dir.File("ui-settings.json"), log);
        uiSettings.Load();

        return new FakeServices
        {
            Options = options,
            Log = log,
            UiSettings = uiSettings,

            // SNI 修复是具体类：只构造，不启动任何代理
            SniFix = new SniFixService(options, log),

            DnsService = new FakeDnsService(),
            HostsFile = new FakeHostsFileService(),
            AdapterResolver = new FakeNetworkAdapterResolver(),
            AdapterPriority = new FakeAdapterPriorityService(),
            PingService = new FakePingService(),
            DnsLatencyProbe = new FakeDnsLatencyProbe(),
        };
    }
}