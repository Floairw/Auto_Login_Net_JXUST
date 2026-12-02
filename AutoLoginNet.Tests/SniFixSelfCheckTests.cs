using AutoLoginNet.Configuration;
using AutoLoginNet.Hosts;
using AutoLoginNet.SniFix;
using Microsoft.VisualStudio.TestTools.UnitTesting;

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

    /// <summary>构造自检实例：默认是「一切正常」的假环境，按需覆盖单项。</summary>
    private static SniFixSelfCheck Create(
        SniFixOptions options,
        bool proxyRunning = true,
        bool portReachable = true,
        HostsState hostsState = HostsState.Applied,
        int hostsEntryCount = 0,
        bool driverInstalled = true,
        Func<SniHostsBlockState>? hostsQuery = null)
        => new(
            options,
            () => new SniProxyStatus(proxyRunning),
            (_, _, _) => Task.FromResult(portReachable),
            hostsQuery ?? (() => new SniHostsBlockState(hostsState, hostsEntryCount)),
            () => driverInstalled);

    private static SniCheckItem Item(SniCheckReport report, string name)
        => report.Items.Single(item => item.Name == name);

    [TestMethod]
    public async Task RunAsync_AllHealthy_ReportsNoErrors()
    {
        SniFixOptions options = EnableGroups(SniFixGroup.UuRemote);
        SniFixSelfCheck check = Create(options, hostsEntryCount: ExpectedHostsEntryCount(options));

        SniCheckReport report = await check.RunAsync();

        Assert.IsFalse(report.HasErrors);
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
        Assert.IsTrue(report.HasErrors);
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
        Assert.IsFalse(report.HasErrors, "条目数不一致只应给出警告");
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
    public async Task RunAsync_NoEnabledGroup_ReportsWarningWithoutError()
    {
        var options = new SniFixOptions();
        SniFixSelfCheck check = Create(options, proxyRunning: false, hostsState: HostsState.NotApplied);

        SniCheckReport report = await check.RunAsync();

        Assert.IsFalse(report.HasErrors);
        Assert.AreEqual(SniCheckStatus.Warning, Item(report, SniFixSelfCheck.ConfigCheckName).Status);
        Assert.IsTrue(report.Summary.Contains("警告", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task RunAsync_DriverMissingWithUuAccelerator_ReportsError()
    {
        SniFixOptions options = EnableGroups(SniFixGroup.UuAccelerator);
        SniFixSelfCheck check = Create(
            options,
            hostsEntryCount: ExpectedHostsEntryCount(options),
            driverInstalled: false);

        SniCheckReport report = await check.RunAsync();

        Assert.AreEqual(SniCheckStatus.Error, Item(report, SniFixSelfCheck.DriverCheckName).Status);
        Assert.IsTrue(report.HasErrors);
    }
}
