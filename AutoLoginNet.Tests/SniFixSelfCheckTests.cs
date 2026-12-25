using AutoLoginNet.Configuration;
using AutoLoginNet.Hosts;
using AutoLoginNet.SniFix;

namespace AutoLoginNet.Tests;

/// <summary>
/// SNI 修复自检的测试：外部状态全部用假实现注入，不碰驱动、hosts 文件与真实端口。
/// </summary>
[TestClass]
public sealed class SniFixSelfCheckTests
{
    /// <summary>按组开启分组开关，其余保持默认（关闭）。</summary>
    private static SniFixOptions EnableGroups(params SniFixGroup[] groups)
    {
        var options = new SniFixOptions();
        foreach (SniFixGroup group in groups)
        {
            options.SetGroupEnabled(group, true);
        }

        return options;
    }

    /// <summary>与实现同一来源的期望 hosts 条目数。</summary>
    private static int ExpectedHostsEntryCount(SniFixOptions options)
        => SniFixTargets.BuildHostsEntries(options, options.GetEnabledGroups()).Count;

    /// <summary>默认的「驱动文件在、服务已安装并运行」状态，供不关心驱动的用例复用。</summary>
    private static readonly SniDriverStatus HealthyDriver = new(
        FileExists: true,
        ServiceInstalled: true,
        ServiceRunning: true);

    /// <summary>构造自检实例：默认是「一切正常」的假环境，按需覆盖单项。</summary>
    private static SniFixSelfCheck Create(
        SniFixOptions options,
        bool proxyRunning = true,
        bool portReachable = true,
        HostsState hostsState = HostsState.Applied,
        int hostsEntryCount = 0,
        SniDriverStatus? driverStatus = null,
        Func<SniHostsBlockState>? hostsQuery = null)
        => new(
            options,
            () => new SniProxyStatus(proxyRunning),
            (_, _, _) => Task.FromResult(portReachable),
            hostsQuery ?? (() => new SniHostsBlockState(hostsState, hostsEntryCount)),
            () => driverStatus ?? HealthyDriver);

    private static SniCheckItem Item(SniCheckReport report, string name)
        => report.Items.Single(item => item.Name == name);

    [TestMethod]
    public async Task RunAsync_AllHealthy_ReportsNoErrors()
    {
        SniFixOptions options = EnableGroups(SniFixGroup.UuRemote);
        SniFixSelfCheck check = Create(options, hostsEntryCount: ExpectedHostsEntryCount(options));

        SniCheckReport report = await check.RunAsync();

        Assert.AreEqual(5, report.Items.Count);
        Assert.IsTrue(report.Items.All(item => item.Status == SniCheckStatus.Ok));
        Assert.AreEqual("5 项通过", report.Summary);
    }

    [TestMethod]
    public async Task RunAsync_ProxyStoppedWithEnabledGroup_ReportsError()
    {
        SniFixOptions options = EnableGroups(SniFixGroup.UuRemote);
        SniFixSelfCheck check = Create(
            options,
            proxyRunning: false,
            hostsEntryCount: ExpectedHostsEntryCount(options));

        SniCheckReport report = await check.RunAsync();

        SniCheckItem proxy = Item(report, SniFixSelfCheck.ProxyCheckName);
        Assert.AreEqual(SniCheckStatus.Error, proxy.Status);
        Assert.IsTrue(proxy.Detail.Contains("未运行", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task RunAsync_PortUnreachableWhileProxyRunning_ReportsError()
    {
        SniFixOptions options = EnableGroups(SniFixGroup.UuRemote);
        SniFixSelfCheck check = Create(
            options,
            proxyRunning: true,
            portReachable: false,
            hostsEntryCount: ExpectedHostsEntryCount(options));

        SniCheckReport report = await check.RunAsync();

        SniCheckItem port = Item(report, SniFixSelfCheck.PortCheckName);
        Assert.AreEqual(SniCheckStatus.Error, port.Status);
        Assert.IsTrue(port.Detail.Contains("无法连接", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task RunAsync_HostsEntryCountMismatch_ReportsWarning()
    {
        SniFixOptions options = EnableGroups(SniFixGroup.UuRemote);
        SniFixSelfCheck check = Create(
            options,
            hostsEntryCount: ExpectedHostsEntryCount(options) - 1);

        SniCheckReport report = await check.RunAsync();

        SniCheckItem hosts = Item(report, SniFixSelfCheck.HostsCheckName);
        Assert.AreEqual(SniCheckStatus.Warning, hosts.Status);
        Assert.IsFalse(report.Items.Any(item => item.Status == SniCheckStatus.Error), "条目数不一致只应给出警告");
    }

    [TestMethod]
    public async Task RunAsync_DelegateThrows_ItemBecomesErrorAndReportStillReturns()
    {
        SniFixOptions options = EnableGroups(SniFixGroup.UuRemote);
        SniFixSelfCheck check = Create(
            options,
            hostsQuery: () => throw new InvalidOperationException("hosts 读取失败"));

        SniCheckReport report = await check.RunAsync();

        Assert.AreEqual(5, report.Items.Count);
        SniCheckItem hosts = Item(report, SniFixSelfCheck.HostsCheckName);
        Assert.AreEqual(SniCheckStatus.Error, hosts.Status);
        Assert.IsTrue(hosts.Detail.Contains("hosts 读取失败", StringComparison.Ordinal));
        Assert.IsTrue(
            report.Items.Where(item => item.Name != SniFixSelfCheck.HostsCheckName)
                .All(item => item.Status != SniCheckStatus.Error),
            "其余检查应照常完成");
    }

    [TestMethod]
    public async Task RunAsync_NoEnabledGroup_ReportsOkWithoutWarning()
    {
        var options = new SniFixOptions();
        SniFixSelfCheck check = Create(options, proxyRunning: false, hostsState: HostsState.NotApplied);

        SniCheckReport report = await check.RunAsync();

        Assert.AreEqual(SniCheckStatus.Ok, Item(report, SniFixSelfCheck.ConfigCheckName).Status);
        Assert.IsTrue(
            report.Items.All(item => item.Status == SniCheckStatus.Ok),
            "未启用分组属正常，不应出现任何警告：" + report.Summary);
        Assert.AreEqual("5 项通过", report.Summary);
    }

    [TestMethod]
    public async Task RunAsync_DriverMissingWithUuAccelerator_ReportsError()
    {
        SniFixOptions options = EnableGroups(SniFixGroup.UuAccelerator);
        SniFixSelfCheck check = Create(
            options,
            hostsEntryCount: ExpectedHostsEntryCount(options),
            driverStatus: new SniDriverStatus(FileExists: false, ServiceInstalled: false, ServiceRunning: false));

        SniCheckReport report = await check.RunAsync();

        SniCheckItem driver = Item(report, SniFixSelfCheck.DriverCheckName);
        Assert.AreEqual(SniCheckStatus.Error, driver.Status);
        Assert.IsTrue(driver.Detail.Contains("WinDivert64.sys", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task SelfCheck_WhenDisabled_ReportsAllOk()
    {
        SniFixOptions options = EnableGroups(SniFixGroup.UuAccelerator);
        options.Enabled = false;
        SniFixSelfCheck check = Create(
            options,
            proxyRunning: false,
            hostsState: HostsState.Unknown);

        SniCheckReport report = await check.RunAsync();

        Assert.AreEqual(5, report.Items.Count);
        Assert.IsTrue(
            report.Items.All(item => item.Status == SniCheckStatus.Ok),
            "总开关关闭时每一项都应是 Ok：" + report.Summary);
        Assert.AreEqual("5 项通过", report.Summary);
    }

    [TestMethod]
    public async Task SelfCheck_WhenDisabledButHostsBlockRemains_ReportsWarning()
    {
        SniFixOptions options = EnableGroups(SniFixGroup.UuRemote);
        options.Enabled = false;
        SniFixSelfCheck check = Create(
            options,
            proxyRunning: false,
            hostsState: HostsState.Applied,
            hostsEntryCount: 3);

        SniCheckReport report = await check.RunAsync();

        SniCheckItem hosts = Item(report, SniFixSelfCheck.HostsCheckName);
        Assert.AreEqual(SniCheckStatus.Warning, hosts.Status);
        Assert.IsTrue(hosts.Detail.Contains("残留", StringComparison.Ordinal));
        Assert.IsFalse(report.Items.Any(item => item.Status == SniCheckStatus.Error));
    }

    [TestMethod]
    public async Task SelfCheck_WhenUuEnabledButDriverServiceMissing_ReportsError()
    {
        SniFixOptions options = EnableGroups(SniFixGroup.UuAccelerator);
        SniFixSelfCheck check = Create(
            options,
            hostsEntryCount: ExpectedHostsEntryCount(options),
            driverStatus: new SniDriverStatus(
                FileExists: true,
                ServiceInstalled: false,
                ServiceRunning: false,
                Detail: "系统里没有该服务（错误 1060）"));

        SniCheckReport report = await check.RunAsync();

        SniCheckItem driver = Item(report, SniFixSelfCheck.DriverCheckName);
        Assert.AreEqual(SniCheckStatus.Error, driver.Status);
        Assert.IsTrue(driver.Detail.Contains("安全软件", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task RunAsync_DriverMissingWithQoderCnOnly_ReportsError()
    {
        SniFixOptions options = EnableGroups(SniFixGroup.QoderCn);
        SniFixSelfCheck check = Create(
            options,
            hostsEntryCount: ExpectedHostsEntryCount(options),
            driverStatus: new SniDriverStatus(FileExists: false, ServiceInstalled: false, ServiceRunning: false));

        SniCheckReport report = await check.RunAsync();

        SniCheckItem driver = Item(report, SniFixSelfCheck.DriverCheckName);
        Assert.AreEqual(SniCheckStatus.Error, driver.Status);
        Assert.IsTrue(driver.Detail.Contains("Qoder CN", StringComparison.Ordinal));
        Assert.IsTrue(driver.Detail.Contains("WinDivert64.sys", StringComparison.Ordinal));
    }
}
