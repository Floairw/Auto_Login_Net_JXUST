using AutoLoginNet.Diagnostics;
using AutoLoginNet.Network;
using AutoLoginNet.Processes;
using AutoLoginNet.Windows;
using System.Globalization;

namespace AutoLoginNet.Tests;

/// <summary>
/// <see cref="WindowsAdapterPriorityService"/> 的单元测试。
/// <para>
/// 全部通过注入的假命令执行器驱动：用例里绝不真的执行 <c>netsh set</c>（那会改动跑测试的机器），
/// 只验证「实际发了什么命令、失败/未生效时怎么回滚、快照何时保存与删除」。
/// 真实只读的 <c>netsh show</c> 输出解析契约见 <see cref="NetshOutputParserTests"/>。
/// </para>
/// <para>
/// 为什么要测默认路由跃点：真机上只改接口跃点会出现「界面显示设置成功、系统仍走原网卡」的假成功
/// （WLAN 的默认路由跃点是 0、以太网 2 的是 25）。因此假 netsh 同时维护接口表与路由表，
/// 两者互不联动，才能模拟出「接口改了但路由没改」的真实状态。
/// </para>
/// </summary>
[TestClass]
public sealed class AdapterPriorityServiceTests
{
    private const string ShowIpv4 = "interface ipv4 show interfaces";
    private const string ShowIpv6 = "interface ipv6 show interfaces";
    private const string ShowRoute = "interface ipv4 show route";
    private const string FlushDestinationCache = "interface ipv4 delete destinationcache";
    private const string FlushDestinationCacheLog = "已清空系统目标缓存";

    // ===================== 解析器 =====================

    // netsh 输出的纯解析契约（接口表 / 默认路由表 / DNS 配置 / 多地址列表）集中由
    // NetshOutputParserTests 覆盖；此处的 ParseInterfaceTable / ParseRouteTable 只是直通委托，
    // 不再重复同一批样本，避免同一行为维护两套会各自漂移的断言。

    // ===================== ReadStateAsync =====================

    [TestMethod]
    public async Task ReadStateAsync_MergesIpv6MetricsAndUsesMinusOneWhenMissing()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh
            .With("WLAN", 35, ipv6: 45)
            .With("以太网 2", 25, ipv6: 30)
            .With("vEthernet (Default Switch)", 5000); // 故意没有 IPv6 记录

        IReadOnlyList<AdapterMetricState> states = await fixture.Service.ReadStateAsync();

        Assert.AreEqual(3, states.Count);
        Assert.AreEqual(45, states.Single(s => s.Name == "WLAN").Ipv6Metric);
        Assert.AreEqual(30, states.Single(s => s.Name == "以太网 2").Ipv6Metric);
        Assert.AreEqual(
            WindowsAdapterPriorityService.MissingIpv6Metric,
            states.Single(s => s.Name == "vEthernet (Default Switch)").Ipv6Metric,
            "IPv6 表里没有的网卡必须用 -1 占位（0 是合法跃点值，会误报）");
        CollectionAssert.AreEqual(new[] { ShowIpv4, ShowIpv6 }, fixture.Netsh.Commands);
    }

    [TestMethod]
    public async Task ReadStateAsync_ReturnsEmptyAndLogsErrorWhenIpv4ShowFails()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh.With("WLAN", 35);
        fixture.Netsh.Ipv4ShowFails = true;

        IReadOnlyList<AdapterMetricState> states = await fixture.Service.ReadStateAsync();

        Assert.AreEqual(0, states.Count, "IPv4 读不到就没有可信数据，必须返回空列表而不是猜");
        Assert.AreEqual(1, fixture.Netsh.Commands.Count, "IPv4 失败后不应再读 IPv6");
        Assert.IsTrue(fixture.Log.Contains("读取网卡 IPv4 跃点失败", LogLevel.Error));
    }

    [TestMethod]
    public async Task ReadStateAsync_KeepsIpv4StateWhenIpv6ShowFails()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh.With("WLAN", 35, ipv6: 45);
        fixture.Netsh.Ipv6ShowFails = true;

        IReadOnlyList<AdapterMetricState> states = await fixture.Service.ReadStateAsync();

        Assert.AreEqual(1, states.Count, "IPv6 读取失败不应连 IPv4 数据一起丢掉");
        Assert.AreEqual(35, states[0].Ipv4Metric);
        Assert.AreEqual(
            WindowsAdapterPriorityService.MissingIpv6Metric,
            states[0].Ipv6Metric,
            "IPv6 读取失败时按缺失约定记 -1");
        Assert.IsTrue(fixture.Log.Contains("IPv6", LogLevel.Warning));
    }

    // ===================== ReadRoutesAsync =====================

    [TestMethod]
    public async Task ReadRoutesAsync_MapsIndexToAdapterNameAndSkipsLoopback()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh
            .With("Loopback Pseudo-Interface 1", 75)
            .With("以太网 2", 25)
            .With("WLAN", 35);

        IReadOnlyList<AdapterRouteState> routes = await fixture.Service.ReadRoutesAsync();

        Assert.AreEqual(2, routes.Count, "回环接口的默认路由不参与上网选路，必须跳过");
        Assert.AreEqual("以太网 2", routes.Single(r => r.AdapterName == "以太网 2").AdapterName);
        Assert.AreEqual(25, routes.Single(r => r.AdapterName == "以太网 2").Metric);
        CollectionAssert.AreEqual(new[] { ShowRoute, ShowIpv4 }, fixture.Netsh.Commands);
    }

    // ===================== ApplyPreferredAsync =====================

    [TestMethod]
    public async Task ApplyPreferred_SetsMetricsSavesSnapshotAndReportsSuccess()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh
            .With("以太网 2", 25, ipv6: 30)
            .With("WLAN", 35, ipv6: 45)
            .With("vEthernet (Default Switch)", 5000);

        AdapterPriorityOutcome outcome = await fixture.Service.ApplyPreferredAsync("以太网 2");

        Assert.IsTrue(outcome.Success, outcome.Message);
        Assert.AreEqual(3, outcome.Changes.Length);
        StringAssert.Contains(outcome.Message, "以太网 2", "成功消息要带上首选网卡名");
        StringAssert.Contains(outcome.Message, "10");
        StringAssert.Contains(outcome.Message, "9000");

        CollectionAssert.Contains(fixture.Netsh.Commands, "interface ipv4 set interface 以太网 2 metric=10");
        CollectionAssert.Contains(fixture.Netsh.Commands, "interface ipv4 set interface WLAN metric=9000");
        CollectionAssert.Contains(
            fixture.Netsh.Commands,
            "interface ipv4 set interface vEthernet (Default Switch) metric=9000");

        // 带空格的接口名必须作为「一个 argv」传给 netsh，拼成多个参数会被 netsh 当成别的语法
        string[] setCall = fixture.Netsh.Invocations.Single(
            args => args.Length == 6 && args[4] == "vEthernet (Default Switch)");
        Assert.AreEqual("metric=9000", setCall[5]);

        Assert.AreEqual(10, fixture.Netsh.MetricOf("以太网 2"));
        Assert.AreEqual(9000, fixture.Netsh.MetricOf("WLAN"));
        Assert.AreEqual(9000, fixture.Netsh.MetricOf("vEthernet (Default Switch)"));

        AdapterPrioritySnapshot? snapshot = fixture.Store.Load();
        Assert.IsNotNull(snapshot, "成功应用后必须留下恢复记录，否则无法一键恢复");
        Assert.AreEqual("以太网 2", snapshot!.PreferredName);
        Assert.AreEqual(3, snapshot.Adapters.Length, "快照要记录全部网卡（含断开状态）");
        Assert.AreEqual(25, snapshot.Adapters.Single(a => a.Name == "以太网 2").Ipv4Metric);
        Assert.AreEqual(30, snapshot.Adapters.Single(a => a.Name == "以太网 2").Ipv6Metric);
        Assert.IsTrue(fixture.Service.HasSnapshot);
        Assert.IsTrue((DateTimeOffset.Now - snapshot.AppliedAt).Duration() < TimeSpan.FromMinutes(1));
        Assert.IsTrue(fixture.Log.Entries.Any(e => e.Level == LogLevel.Info && e.Category == "网络"));
    }

    [TestMethod]
    public async Task ApplyPreferred_SetsDefaultRouteMetricsAndSnapshotRecordsRouteOriginals()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh
            .With("以太网 2", 25)
            .With("WLAN", 35)
            // 断开的网卡也可能残留一条默认路由（例如刚拔线/禁用）：里面照样能读到，但不写它
            .With("vEthernet (Default Switch)", 5000, connected: false);

        AdapterPriorityOutcome outcome = await fixture.Service.ApplyPreferredAsync("以太网 2");

        Assert.IsTrue(outcome.Success, outcome.Message);
        Assert.AreEqual(0, fixture.Netsh.RouteMetricOf("以太网 2"), "首选网卡的默认路由跃点必须改成 0");
        Assert.AreEqual(9000, fixture.Netsh.RouteMetricOf("WLAN"));
        Assert.AreEqual(
            5000,
            fixture.Netsh.RouteMetricOf("vEthernet (Default Switch)"),
            "断开网卡上的默认路由不写（netsh set route 在断开接口上不可靠，会整单回滚）");
        Assert.AreEqual(10, fixture.Netsh.MetricOf("以太网 2"));
        Assert.AreEqual(9000, fixture.Netsh.MetricOf("WLAN"));
        Assert.AreEqual(5000, fixture.Netsh.MetricOf("vEthernet (Default Switch)"), "断开的网卡不该改接口跃点");

        CollectionAssert.Contains(
            fixture.Netsh.Commands,
            "interface ipv4 set route 0.0.0.0/0 以太网 2 10.0.1.1 metric=0 store=active");
        StringAssert.Contains(outcome.Message, "默认路由");
        StringAssert.Contains(outcome.Message, "2 条默认路由");
        Assert.IsFalse(
            fixture.Netsh.Invocations.Any(args => args.Length == 9 && args[5] == "vEthernet (Default Switch)"),
            "断开网卡的默认路由不该生成 set route 命令");
        Assert.IsTrue(fixture.Log.Contains("跳过 1 条断开网卡的默认路由", LogLevel.Info));

        // 接口名与下一跳必须是各自独立的 argv，store=active 保证只改当前会话、不写持久化配置
        string[] routeCall = fixture.Netsh.Invocations.Single(
            args => args.Length == 9 && args[4] == "0.0.0.0/0" && args[5] == "WLAN");
        Assert.AreEqual("10.0.2.1", routeCall[6]);
        Assert.AreEqual("metric=9000", routeCall[7]);
        Assert.AreEqual("store=active", routeCall[8]);

        AdapterPrioritySnapshot snapshot = fixture.Store.Load()!;
        Assert.AreEqual(3, snapshot.RoutesOrEmpty.Length, "恢复记录必须包含全部默认路由的原始跃点");
        Assert.AreEqual(25, snapshot.RoutesOrEmpty.Single(r => r.AdapterName == "以太网 2").Metric);
        Assert.AreEqual(35, snapshot.RoutesOrEmpty.Single(r => r.AdapterName == "WLAN").Metric);
        Assert.AreEqual(5000, snapshot.RoutesOrEmpty.Single(r => r.AdapterName == "vEthernet (Default Switch)").Metric);
    }

    // ===================== 目标缓存（点完立刻生效）=====================

    [TestMethod]
    public async Task ApplyPreferred_ClearsDestinationCacheSoNewConnectionsUseItImmediately()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh.With("以太网 2", 25).With("WLAN", 35);

        AdapterPriorityOutcome outcome = await fixture.Service.ApplyPreferredAsync("以太网 2");

        Assert.IsTrue(outcome.Success, outcome.Message);
        CollectionAssert.Contains(
            fixture.Netsh.Commands,
            FlushDestinationCache,
            "改完跃点要清目标缓存，否则旧缓存里的下一跳会让新连接继续走原网卡");
        Assert.IsTrue(
            fixture.Log.Contains(FlushDestinationCacheLog, LogLevel.Info),
            "清缓存成功要留一条日志，用户才知道这次为什么立刻生效");
    }

    [TestMethod]
    public async Task Restore_ClearsDestinationCacheSoNewConnectionsUseItImmediately()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh
            .With("以太网 2", AdapterPriorityPlanner.PreferredMetric)
            .With("WLAN", AdapterPriorityPlanner.SecondaryMetric);
        fixture.Store.Save(Snapshot("以太网 2", ("以太网 2", 25), ("WLAN", 35)));

        AdapterPriorityOutcome outcome = await fixture.Service.RestoreAsync();

        Assert.IsTrue(outcome.Success, outcome.Message);
        CollectionAssert.Contains(
            fixture.Netsh.Commands,
            FlushDestinationCache,
            "恢复原跃点后同样要清缓存，让新连接回到系统自动选路");
    }

    [TestMethod]
    public async Task ApplyPreferred_StillSucceedsWhenDestinationCacheCannotBeCleared()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh.With("以太网 2", 25).With("WLAN", 35);
        fixture.Netsh.DestinationCacheFails = true;

        AdapterPriorityOutcome outcome = await fixture.Service.ApplyPreferredAsync("以太网 2");

        Assert.IsTrue(outcome.Success, "清缓存只是锦上添花，失败不能把已经改好的跃点算成失败");
        Assert.AreEqual(10, fixture.Netsh.MetricOf("以太网 2"));
        Assert.IsTrue(
            fixture.Log.Contains("清空系统目标缓存失败", LogLevel.Warning),
            "失败要留警告，方便排查「为什么这次还要等一会儿才生效」");
    }

    [TestMethod]
    public async Task ApplyPreferred_WhenMetricsAlreadyTargetsDoesNotTouchSystem()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh
            .With("以太网 2", AdapterPriorityPlanner.PreferredMetric, routeMetric: AdapterPriorityPlanner.PreferredRouteMetric)
            .With("WLAN", AdapterPriorityPlanner.SecondaryMetric, routeMetric: AdapterPriorityPlanner.SecondaryRouteMetric);

        AdapterPriorityOutcome outcome = await fixture.Service.ApplyPreferredAsync("以太网 2");

        Assert.IsTrue(outcome.Success, outcome.Message);
        Assert.AreEqual(0, outcome.Changes.Length);
        StringAssert.Contains(outcome.Message, "无需修改");
        Assert.IsFalse(fixture.Store.Exists, "没有改动就不该产生恢复记录");
        Assert.IsFalse(fixture.Netsh.Commands.Any(c => c.Contains(" set ", StringComparison.Ordinal)));
    }

    /// <summary>
    /// 写入阶段的四类故障（接口 / 默认路由 × 命令失败 / 回读未生效）都必须整单回滚：
    /// 接口与路由跃点全部回到原值、恢复记录删除，并留下 Error 日志。
    /// </summary>
    [TestMethod]
    [DataRow("interface-command", "回滚")]
    [DataRow("interface-ignored", "未生效")]
    [DataRow("route-command", "回滚")]
    [DataRow("route-ignored", "未生效")]
    public async Task ApplyPreferred_WriteFaultRollsBackEveryChange(string fault, string expectedReason)
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh
            .With("以太网 2", 25)
            .With("WLAN", 35)
            .With("vEthernet (Default Switch)", 5000);
        InjectApplyFault(fixture.Netsh, fault);

        AdapterPriorityOutcome outcome = await fixture.Service.ApplyPreferredAsync("以太网 2");

        Assert.IsFalse(outcome.Success, fault + " 应判定失败");
        StringAssert.Contains(outcome.Message, expectedReason);
        Assert.AreEqual(25, fixture.Netsh.MetricOf("以太网 2"), "已改成功的接口跃点必须回滚到原值");
        Assert.AreEqual(35, fixture.Netsh.MetricOf("WLAN"));
        Assert.AreEqual(5000, fixture.Netsh.MetricOf("vEthernet (Default Switch)"), "没改到的网卡不该被动过");
        Assert.AreEqual(25, fixture.Netsh.RouteMetricOf("以太网 2"), "默认路由跃点同样要回到原值");
        Assert.AreEqual(35, fixture.Netsh.RouteMetricOf("WLAN"));
        Assert.AreEqual(5000, fixture.Netsh.RouteMetricOf("vEthernet (Default Switch)"));
        CollectionAssert.Contains(fixture.Netsh.Commands, "interface ipv4 set interface 以太网 2 metric=25");
        Assert.IsFalse(fixture.Store.Exists, "回滚完整时恢复记录也要删掉");
        Assert.IsTrue(fixture.Log.Contains("设置系统首选网卡失败", LogLevel.Error));
    }

    /// <summary>按故障名给假 netsh 注入「命令失败」或「命令成功但设置未生效」。</summary>
    private static void InjectApplyFault(FakeNetsh netsh, string fault)
    {
        switch (fault)
        {
            case "interface-command":
                netsh.SetFails = (name, _) => name == "WLAN";
                break;

            case "interface-ignored":
                netsh.SetIgnored = (name, _) => name == "以太网 2";
                break;

            case "route-command":
                netsh.SetRouteFails = (name, _) => name == "WLAN";
                break;

            case "route-ignored":
                netsh.SetRouteIgnored = (name, _) => name == "以太网 2";
                break;

            default:
                Assert.Fail("未知故障：" + fault);
                break;
        }
    }

    /// <summary>
    /// 动系统之前就会失败的四种前置条件：读接口失败、读默认路由失败、首选网卡没有默认路由、网卡不存在。
    /// 这些路径必须报失败、不落恢复记录，也绝不发出任何 set 命令。
    /// </summary>
    [TestMethod]
    [DataRow("ipv4-show", "读取系统网卡跃点失败")]
    [DataRow("route-show", "读取不到系统默认路由")]
    [DataRow("no-default-route", "没有默认路由")]
    [DataRow("missing-adapter", "找不到")]
    public async Task ApplyPreferred_PreconditionFailureWritesNothing(string scenario, string expectedReason)
    {
        using var fixture = new ServiceFixture();
        PreparePrecondition(fixture.Netsh, scenario);
        string preferred = scenario == "missing-adapter" ? "以太网 9" : "以太网 2";

        AdapterPriorityOutcome outcome = await fixture.Service.ApplyPreferredAsync(preferred);

        Assert.IsFalse(outcome.Success);
        StringAssert.Contains(outcome.Message, expectedReason);
        Assert.IsFalse(fixture.Store.Exists, "读取或计划失败时不该产生恢复记录");
        Assert.IsFalse(
            fixture.Netsh.Commands.Any(command => command.Contains(" set ", StringComparison.Ordinal)),
            "计划不可用时不得发出任何写命令");
    }

    /// <summary>按场景准备假 netsh 的初始网卡表与故障开关。</summary>
    private static void PreparePrecondition(FakeNetsh netsh, string scenario)
    {
        switch (scenario)
        {
            case "ipv4-show":
                netsh.With("WLAN", 35);
                netsh.Ipv4ShowFails = true;
                break;

            case "route-show":
                netsh.With("以太网 2", 25).With("WLAN", 35);
                netsh.RouteShowFails = true;
                break;

            case "no-default-route":
                netsh.With("以太网 2", 25, route: false).With("WLAN", 35);
                break;

            case "missing-adapter":
                netsh.With("WLAN", 35);
                break;

            default:
                Assert.Fail("未知场景：" + scenario);
                break;
        }
    }

    [TestMethod]
    public async Task ApplyPreferred_WhenSnapshotCannotBeSavedDoesNotModifySystem()
    {
        using var dir = new TempDirectory();
        // 把「文件路径」指向一个已存在的目录：写快照必然失败，用来验证「先存快照再改系统」的顺序
        var store = new AdapterPrioritySnapshotStore(dir.Path);
        var netsh = new FakeNetsh().With("WLAN", 35);
        var log = new RecordingLogService();
        var service = new WindowsAdapterPriorityService(log, store, netsh.RunAsync);

        AdapterPriorityOutcome outcome = await service.ApplyPreferredAsync("WLAN");

        Assert.IsFalse(outcome.Success);
        StringAssert.Contains(outcome.Message, "写入恢复记录失败");
        Assert.AreEqual(35, netsh.MetricOf("WLAN"), "快照写不进去就不能改系统，否则失败后无从恢复");
        Assert.IsFalse(netsh.Commands.Any(c => c.Contains(" set ", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task ApplyPreferred_RollbackFailureKeepsSnapshotForRetry()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh
            .With("以太网 2", 25)
            .With("WLAN", 35);
        fixture.Netsh.SetFails = (name, metric) => name == "WLAN" || (name == "以太网 2" && metric == 25);

        AdapterPriorityOutcome outcome = await fixture.Service.ApplyPreferredAsync("以太网 2");

        Assert.IsFalse(outcome.Success);
        StringAssert.Contains(outcome.Message, "保留恢复记录");
        Assert.IsTrue(fixture.Store.Exists, "回滚失败时不能删恢复记录，否则用户再也回不到原值");
    }

    [TestMethod]
    public async Task ApplyPreferred_RepeatedApplyKeepsOriginalSnapshotValues()
    {
        using var fixture = new ServiceFixture();
        // 真机场景：用户已经应用过一次（接口 10/9000、路由 0/9000）但还没恢复，
        // 此时再点一次「设为系统首选网卡」，绝不能把当前值 10/9000 当成原始值记下来。
        fixture.Netsh
            .With("以太网 2", AdapterPriorityPlanner.PreferredMetric)
            .With("WLAN", AdapterPriorityPlanner.SecondaryMetric);

        // 让路由仍停在「需要改」的状态（25/0），确保本次 apply 走真正的写入路径而不是 no-op
        fixture.Netsh.SetRouteMetric("以太网 2", 25);
        fixture.Netsh.SetRouteMetric("WLAN", 0);

        var previous = SnapshotWithRoutes(
            "以太网 2",
            new[] { ("以太网 2", 25), ("WLAN", 35) },
            new[]
            {
                ("以太网 2", fixture.Netsh.GatewayOf("以太网 2"), 25),
                ("WLAN", fixture.Netsh.GatewayOf("WLAN"), 0),
            });
        fixture.Store.Save(previous);

        AdapterPriorityOutcome outcome = await fixture.Service.ApplyPreferredAsync("以太网 2");

        Assert.IsTrue(outcome.Success, outcome.Message);
        AdapterPrioritySnapshot saved = fixture.Store.Load()!;
        Assert.AreEqual(25, saved.Adapters.Single(a => a.Name == "以太网 2").Ipv4Metric, "重复 apply 必须保留最早的原值");
        Assert.AreEqual(35, saved.Adapters.Single(a => a.Name == "WLAN").Ipv4Metric);
        Assert.AreEqual(25, saved.RoutesOrEmpty.Single(r => r.AdapterName == "以太网 2").Metric);
        Assert.AreEqual(0, saved.RoutesOrEmpty.Single(r => r.AdapterName == "WLAN").Metric);
    }

    [TestMethod]
    public async Task ApplyPreferred_SecondApplyFailureRestoresPreviousSnapshotInsteadOfDeletingIt()
    {
        using var fixture = new ServiceFixture();
        // 第一次 apply 已成功：接口跃点已是 10/9000，但默认路由还停在 25/0（例如被系统重置），
        // 这样第二次 apply 仍会真正进入写入路径，而不是因为「无需修改」提前返回。
        fixture.Netsh
            .With("以太网 2", AdapterPriorityPlanner.PreferredMetric)
            .With("WLAN", AdapterPriorityPlanner.SecondaryMetric);
        fixture.Netsh.SetRouteMetric("以太网 2", 25);
        fixture.Netsh.SetRouteMetric("WLAN", 0);

        // 第一次 apply 之前留下的原始快照：接口 25/35、默认路由 25/0。
        var original = SnapshotWithRoutes(
            "以太网 2",
            new[] { ("以太网 2", 25), ("WLAN", 35) },
            new[]
            {
                ("以太网 2", fixture.Netsh.GatewayOf("以太网 2"), 25),
                ("WLAN", fixture.Netsh.GatewayOf("WLAN"), 0),
            });
        fixture.Store.Save(original);

        // 第二次 apply 的第一条路由写入就失败：此时系统仍停在「第一次 apply 后」的状态，
        // 回滚没有实际改动可撤，旧实现会因此把含最早原值的快照删掉。
        fixture.Netsh.SetRouteFails = (name, _) => name == "以太网 2";

        AdapterPriorityOutcome outcome = await fixture.Service.ApplyPreferredAsync("以太网 2");

        Assert.IsFalse(outcome.Success);
        StringAssert.Contains(outcome.Message, "回滚");
        Assert.IsTrue(
            fixture.Store.Exists,
            "第二次 apply 回滚成功只是回到第一次 apply 后的状态，最早的原始快照不能删");
        AdapterPrioritySnapshot kept = fixture.Store.Load()!;
        Assert.AreEqual("以太网 2", kept.PreferredName);
        Assert.AreEqual(25, kept.Adapters.Single(a => a.Name == "以太网 2").Ipv4Metric, "快照必须仍是第一次 apply 前的原值");
        Assert.AreEqual(35, kept.Adapters.Single(a => a.Name == "WLAN").Ipv4Metric);
        Assert.AreEqual(25, kept.RoutesOrEmpty.Single(r => r.AdapterName == "以太网 2").Metric);
        Assert.AreEqual(0, kept.RoutesOrEmpty.Single(r => r.AdapterName == "WLAN").Metric);

        // 系统回到第二次 apply 之前的状态（即第一次 apply 后的 10/9000、路由 25/0），而不是原始值
        Assert.AreEqual(AdapterPriorityPlanner.PreferredMetric, fixture.Netsh.MetricOf("以太网 2"));
        Assert.AreEqual(AdapterPriorityPlanner.SecondaryMetric, fixture.Netsh.MetricOf("WLAN"));
        Assert.AreEqual(25, fixture.Netsh.RouteMetricOf("以太网 2"));
        Assert.AreEqual(0, fixture.Netsh.RouteMetricOf("WLAN"));
    }

    // ===================== RestoreAsync =====================

    [TestMethod]
    public async Task Restore_RestoresOriginalMetricsAndDeletesSnapshot()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh
            .With("以太网 2", AdapterPriorityPlanner.PreferredMetric)
            .With("WLAN", AdapterPriorityPlanner.SecondaryMetric);
        fixture.Store.Save(Snapshot("以太网 2", ("以太网 2", 25), ("WLAN", 35)));
        Assert.IsTrue(fixture.Service.HasSnapshot);

        AdapterPriorityOutcome outcome = await fixture.Service.RestoreAsync();

        Assert.IsTrue(outcome.Success, outcome.Message);
        CollectionAssert.Contains(fixture.Netsh.Commands, "interface ipv4 set interface 以太网 2 metric=25");
        CollectionAssert.Contains(fixture.Netsh.Commands, "interface ipv4 set interface WLAN metric=35");
        Assert.AreEqual(25, fixture.Netsh.MetricOf("以太网 2"));
        Assert.AreEqual(35, fixture.Netsh.MetricOf("WLAN"));
        Assert.IsFalse(fixture.Store.Exists, "恢复成功后必须删除记录，避免重复恢复");
        Assert.IsFalse(fixture.Service.HasSnapshot);
        Assert.IsTrue(fixture.Log.Entries.Any(e => e.Level == LogLevel.Info && e.Category == "网络"));
    }

    [TestMethod]
    public async Task Restore_RestoresDefaultRouteMetricsFromSnapshot()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh
            .With("以太网 2", AdapterPriorityPlanner.PreferredMetric)
            .With("WLAN", AdapterPriorityPlanner.SecondaryMetric);
        fixture.Netsh.SetRouteMetric("以太网 2", AdapterPriorityPlanner.PreferredRouteMetric);
        fixture.Netsh.SetRouteMetric("WLAN", AdapterPriorityPlanner.SecondaryRouteMetric);

        fixture.Store.Save(SnapshotWithRoutes(
            "以太网 2",
            new[] { ("以太网 2", 25), ("WLAN", 35) },
            new[]
            {
                ("以太网 2", fixture.Netsh.GatewayOf("以太网 2"), 25),
                ("WLAN", fixture.Netsh.GatewayOf("WLAN"), 0),
            }));

        AdapterPriorityOutcome outcome = await fixture.Service.RestoreAsync();

        Assert.IsTrue(outcome.Success, outcome.Message);
        Assert.AreEqual(25, fixture.Netsh.RouteMetricOf("以太网 2"));
        Assert.AreEqual(0, fixture.Netsh.RouteMetricOf("WLAN"), "旧值 0 也必须原样写回");
        Assert.AreEqual(25, fixture.Netsh.MetricOf("以太网 2"));
        Assert.AreEqual(35, fixture.Netsh.MetricOf("WLAN"));
        StringAssert.Contains(outcome.Message, "默认路由");
        StringAssert.Contains(outcome.Message, "2 张");
        Assert.IsFalse(fixture.Store.Exists);
    }

    [TestMethod]
    public async Task Restore_SkipsDefaultRoutesOfDisconnectedAdapters()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh
            .With("以太网 2", AdapterPriorityPlanner.PreferredMetric)
            .With("WLAN", AdapterPriorityPlanner.SecondaryMetric)
            .With("以太网", AdapterPriorityPlanner.SecondaryMetric, connected: false);
        fixture.Netsh.SetRouteMetric("以太网 2", AdapterPriorityPlanner.PreferredRouteMetric);
        fixture.Netsh.SetRouteMetric("WLAN", AdapterPriorityPlanner.SecondaryRouteMetric);
        fixture.Netsh.SetRouteMetric("以太网", AdapterPriorityPlanner.SecondaryRouteMetric);

        fixture.Store.Save(SnapshotWithRoutes(
            "以太网 2",
            new[] { ("以太网 2", 25), ("WLAN", 35), ("以太网", 25) },
            new[]
            {
                ("以太网 2", fixture.Netsh.GatewayOf("以太网 2"), 25),
                ("WLAN", fixture.Netsh.GatewayOf("WLAN"), 0),
                ("以太网", fixture.Netsh.GatewayOf("以太网"), 25),
            }));

        AdapterPriorityOutcome outcome = await fixture.Service.RestoreAsync();

        Assert.IsTrue(outcome.Success, outcome.Message);
        Assert.IsFalse(
            fixture.Netsh.Invocations.Any(args => args.Length == 9 && args[5] == "以太网"),
            "断开网卡的路由不写回（路由是 store=active，重启后由系统重建，不会留脏数据）");
        Assert.AreEqual(9000, fixture.Netsh.RouteMetricOf("以太网"), "断开网卡的路由保持当前值");
        Assert.AreEqual(25, fixture.Netsh.RouteMetricOf("以太网 2"));
        Assert.AreEqual(0, fixture.Netsh.RouteMetricOf("WLAN"), "已连接网卡的旧值必须原样写回");
        Assert.IsTrue(fixture.Store.Exists, "断开网卡的路由还没恢复，记录必须留着，等它重新接入");
        StringAssert.Contains(outcome.Message, "未能恢复");
        Assert.IsTrue(fixture.Log.Contains("跳过 1 条断开网卡的默认路由", LogLevel.Info));
    }

    [TestMethod]
    public async Task Restore_OldSnapshotWithoutRoutesOnlyRestoresInterfaces()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh
            .With("以太网 2", AdapterPriorityPlanner.PreferredMetric)
            .With("WLAN", AdapterPriorityPlanner.SecondaryMetric);
        // 旧版本快照没有路由字段：只恢复接口跃点，不报错、也不该去写路由
        fixture.Store.Save(Snapshot("以太网 2", ("以太网 2", 25), ("WLAN", 35)));

        AdapterPriorityOutcome outcome = await fixture.Service.RestoreAsync();

        Assert.IsTrue(outcome.Success, outcome.Message);
        Assert.AreEqual(25, fixture.Netsh.MetricOf("以太网 2"));
        Assert.AreEqual(35, fixture.Netsh.MetricOf("WLAN"));
        Assert.AreEqual(AdapterPriorityPlanner.PreferredMetric, fixture.Netsh.RouteMetricOf("以太网 2"),
            "旧快照不含路由时不应改默认路由跃点");
        Assert.IsFalse(fixture.Netsh.Commands.Any(c => c.Contains(" set route ", StringComparison.Ordinal)));
        Assert.IsFalse(fixture.Store.Exists);
    }

    [TestMethod]
    public async Task Restore_WithoutSnapshotReportsFailureAndRunsNothing()
    {
        using var fixture = new ServiceFixture();

        AdapterPriorityOutcome outcome = await fixture.Service.RestoreAsync();

        Assert.IsFalse(outcome.Success);
        StringAssert.Contains(outcome.Message, "没有可恢复的记录");
        Assert.AreEqual(0, fixture.Netsh.Commands.Count, "没有记录时不该执行任何 netsh");
    }

    [TestMethod]
    public async Task Restore_PartiallyMissingAdaptersRestoresRemainingOnes()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh.With("以太网 2", AdapterPriorityPlanner.PreferredMetric);
        fixture.Store.Save(Snapshot("以太网 2", ("以太网 2", 25), ("旧网卡", 60)));

        AdapterPriorityOutcome outcome = await fixture.Service.RestoreAsync();

        Assert.IsTrue(outcome.Success, outcome.Message);
        StringAssert.Contains(outcome.Message, "1 张", "只恢复还存在的网卡，并在消息里说明数量");
        Assert.AreEqual(25, fixture.Netsh.MetricOf("以太网 2"));
        // 接口跃点是持久设置：「旧网卡」可能带着被改过的跃点重新出现，记录删了就再也回不去
        Assert.IsTrue(fixture.Store.Exists, "消失的网卡还没恢复，记录必须留着");
        StringAssert.Contains(outcome.Message, "未能恢复");
    }

    [TestMethod]
    public async Task Restore_AllRecordedAdaptersMissingReportsFailureAndKeepsSnapshot()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh.With("WLAN", 35);
        fixture.Store.Save(Snapshot("以太网 2", ("以太网 2", 25)));

        AdapterPriorityOutcome outcome = await fixture.Service.RestoreAsync();

        Assert.IsFalse(outcome.Success);
        StringAssert.Contains(outcome.Message, "都已不存在");
        Assert.IsTrue(fixture.Store.Exists, "没恢复任何东西时记录应保留，便于用户排查");
        Assert.IsFalse(fixture.Netsh.Commands.Any(c => c.Contains(" set interface ", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task Restore_WhenAlreadyOriginalJustDeletesSnapshot()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh.With("以太网 2", 25);
        fixture.Store.Save(Snapshot("以太网 2", ("以太网 2", 25)));

        AdapterPriorityOutcome outcome = await fixture.Service.RestoreAsync();

        Assert.IsTrue(outcome.Success, outcome.Message);
        StringAssert.Contains(outcome.Message, "无需修改");
        Assert.IsFalse(fixture.Store.Exists);
        Assert.IsFalse(fixture.Netsh.Commands.Any(c => c.Contains(" set ", StringComparison.Ordinal)));
    }

    /// <summary>
    /// 恢复阶段的写入故障（命令失败 / 回读未生效）都要整单回滚，并保留恢复记录供重试。
    /// </summary>
    [TestMethod]
    [DataRow("command", "恢复记录保留")]
    [DataRow("ignored", "未生效")]
    public async Task Restore_WriteFaultRollsBackAndKeepsSnapshot(string fault, string expectedReason)
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh
            .With("以太网 2", AdapterPriorityPlanner.PreferredMetric)
            .With("WLAN", AdapterPriorityPlanner.SecondaryMetric);
        fixture.Store.Save(Snapshot("以太网 2", ("以太网 2", 25), ("WLAN", 35)));
        if (fault == "command")
        {
            fixture.Netsh.SetFails = (name, _) => name == "WLAN";
        }
        else
        {
            fixture.Netsh.SetIgnored = (name, _) => name == "以太网 2";
        }

        AdapterPriorityOutcome outcome = await fixture.Service.RestoreAsync();

        Assert.IsFalse(outcome.Success);
        StringAssert.Contains(outcome.Message, "恢复记录保留");
        StringAssert.Contains(outcome.Message, expectedReason);
        Assert.AreEqual(AdapterPriorityPlanner.PreferredMetric, fixture.Netsh.MetricOf("以太网 2"),
            "已尝试恢复的网卡要回滚回本次恢复前的值");
        Assert.AreEqual(AdapterPriorityPlanner.SecondaryMetric, fixture.Netsh.MetricOf("WLAN"));
        Assert.IsTrue(fixture.Store.Exists, "恢复失败必须保留记录，用户才能重试");
        Assert.IsTrue(fixture.Log.Contains("恢复系统自动跃点失败", LogLevel.Error));
    }

    [TestMethod]
    public async Task ApplyPreferredAsync_NeverTouchesLoopbackInterface()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh.With("Loopback Pseudo-Interface 1", 75).With("以太网", 25);

        AdapterPriorityOutcome outcome = await fixture.Service.ApplyPreferredAsync("以太网");

        Assert.IsTrue(outcome.Success);
        Assert.AreEqual(75, fixture.Netsh.MetricOf("Loopback Pseudo-Interface 1"), "回环接口跃点必须保持原值");
        Assert.AreEqual(75, fixture.Netsh.RouteMetricOf("Loopback Pseudo-Interface 1"), "回环路由跃点也不能被改");
        Assert.IsFalse(
            fixture.Netsh.Commands.Any(command => command.Contains("Loopback", StringComparison.Ordinal)),
            "不应给回环接口发 set 命令");
        Assert.IsTrue(fixture.Service.HasSnapshot, "快照仍记录全部网卡，恢复时回环值没变就不会被写");
    }

    [TestMethod]
    public async Task ApplyPreferredAsync_RejectsLoopbackAsPreferred()
    {
        using var fixture = new ServiceFixture();
        fixture.Netsh.With("Loopback Pseudo-Interface 1", 75).With("以太网", 25);

        AdapterPriorityOutcome outcome = await fixture.Service.ApplyPreferredAsync("Loopback Pseudo-Interface 1");

        Assert.IsFalse(outcome.Success);
        StringAssert.Contains(outcome.Message, "回环");
        Assert.IsFalse(
            fixture.Netsh.Commands.Any(command => command.Contains(" set ", StringComparison.Ordinal)),
            "被拒绝的计划不能发出任何写命令");
        Assert.IsFalse(fixture.Service.HasSnapshot);
    }

    [TestMethod]
    public async Task ApplyPreferredAsync_WhileAnotherWriteInProgress_ReturnsBusyWithoutTouchingSystem()
    {
        // 托盘菜单与网络工具页是两个入口，改的是同一套系统跃点：服务内必须串行
        using var fixture = new ServiceFixture();
        fixture.Netsh.With("以太网 2", 25).With("WLAN", 35);

        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int calls = 0;
        fixture.Netsh.BeforeCommand = () =>
        {
            // 只卡住第一次调用，让第一个操作停在命令执行阶段
            if (Interlocked.Increment(ref calls) == 1)
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            }
        };

        Task<AdapterPriorityOutcome> first = Task.Run(() => fixture.Service.ApplyPreferredAsync("以太网 2"));
        Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)), "第一个操作应已进入命令执行阶段");

        AdapterPriorityOutcome second = await fixture.Service.ApplyPreferredAsync("WLAN");

        Assert.IsFalse(second.Success, "写闸被占用时不应并行执行第二个操作");
        StringAssert.Contains(second.Message, "尚未完成");

        release.Set();
        AdapterPriorityOutcome firstResult = await first;
        Assert.IsTrue(firstResult.Success, firstResult.Message);
    }

    // ===================== 测试替身 =====================

    /// <summary>按给定网卡表生成旧式快照（不含默认路由记录）；IPv6 一律按缺失约定记 -1。</summary>
    private static AdapterPrioritySnapshot Snapshot(string preferredName, params (string Name, int Metric)[] adapters)
        => SnapshotWithRoutes(preferredName, adapters, routes: null);

    /// <summary>生成含默认路由记录的快照（新版本格式）。</summary>
    private static AdapterPrioritySnapshot SnapshotWithRoutes(
        string preferredName,
        (string Name, int Metric)[] adapters,
        (string Name, string NextHop, int Metric)[]? routes)
        => new(
            preferredName,
            adapters
                .Select(adapter => new AdapterMetricState(
                    adapter.Name,
                    adapter.Metric,
                    WindowsAdapterPriorityService.MissingIpv6Metric,
                    Connected: true))
                .ToArray(),
            DateTimeOffset.Now,
            routes?
                .Select(route => new AdapterRouteState(route.Name, route.NextHop, route.Metric))
                .ToArray());

    /// <summary>服务 + 假 netsh + 临时快照目录的组合，析构时清理临时目录。</summary>
    private sealed class ServiceFixture : IDisposable
    {
        public ServiceFixture()
        {
            Store = new AdapterPrioritySnapshotStore(Dir.File(AdapterPrioritySnapshotStore.FileName));
            Service = new WindowsAdapterPriorityService(Log, Store, Netsh.RunAsync);
        }

        public TempDirectory Dir { get; } = new();

        public FakeNetsh Netsh { get; } = new();

        public RecordingLogService Log { get; } = new();

        public AdapterPrioritySnapshotStore Store { get; }

        public WindowsAdapterPriorityService Service { get; }

        public void Dispose() => Dir.Dispose();
    }

    /// <summary>
    /// 假 netsh：维护一份内存网卡表与默认路由表，按真实 netsh 的表格格式渲染 show 输出，
    /// 并解析 set interface / set route（绝不启动真实进程）。可配置某次 set 失败或「假成功」。
    /// <para>
    /// 接口跃点与路由跃点互不联动：真机上它们是两套独立设置，只改接口不会带改默认路由，
    /// 测试必须复现这一点，否则测不出「只改接口导致系统仍走原网卡」的问题。
    /// </para>
    /// </summary>
    private sealed class FakeNetsh
    {
        private readonly List<FakeAdapter> _adapters = new();
        private readonly List<FakeRoute> _routes = new();
        private readonly Dictionary<string, int> _ipv6Metrics = new(StringComparer.OrdinalIgnoreCase);
        private int _nextIndex = 1;

        /// <summary>执行过的命令（参数以空格拼成一行，便于断言）。</summary>
        public List<string> Commands { get; } = new();

        /// <summary>执行过的命令参数原始列表，用于确认「带空格的接口名是一个 argv」。</summary>
        public List<string[]> Invocations { get; } = new();

        /// <summary>每条命令执行前的钩子：用于验证写闸（卡住第一个操作，观察第二个操作的行为）。</summary>
        public Action? BeforeCommand { get; set; }

        public bool Ipv4ShowFails { get; set; }

        public bool Ipv6ShowFails { get; set; }

        public bool RouteShowFails { get; set; }

        /// <summary>返回 true 表示清空目标缓存以非 0 退出码失败（模拟不带管理员令牌）。</summary>
        public bool DestinationCacheFails { get; set; }

        /// <summary>返回 true 表示这次 set interface 以非 0 退出码失败。</summary>
        public Func<string, int, bool>? SetFails { get; set; }

        /// <summary>返回 true 表示这次 set interface 退出码为 0 但设置不生效（用于验证回读校验）。</summary>
        public Func<string, int, bool>? SetIgnored { get; set; }

        /// <summary>返回 true 表示这次 set route 以非 0 退出码失败。</summary>
        public Func<string, int, bool>? SetRouteFails { get; set; }

        /// <summary>返回 true 表示这次 set route 退出码为 0 但设置不生效。</summary>
        public Func<string, int, bool>? SetRouteIgnored { get; set; }

        /// <summary>
        /// 加入一张网卡。<paramref name="route"/> 为 true 时自动附带一条指向它的默认路由
        /// （网关用 10.0.N.1 模拟，跃点默认等于接口跃点，可用 <paramref name="routeMetric"/> 单独指定）。
        /// </summary>
        public FakeNetsh With(
            string name,
            int metric,
            bool connected = true,
            int ipv6 = WindowsAdapterPriorityService.MissingIpv6Metric,
            bool route = true,
            int? routeMetric = null)
        {
            int index = _nextIndex++;
            _adapters.Add(new FakeAdapter(name, metric, connected, index));
            if (ipv6 != WindowsAdapterPriorityService.MissingIpv6Metric)
            {
                _ipv6Metrics[name] = ipv6;
            }

            if (route)
            {
                _routes.Add(new FakeRoute(
                    WindowsAdapterPriorityService.DefaultRoutePrefix,
                    index,
                    $"10.0.{index}.1",
                    routeMetric ?? metric));
            }

            return this;
        }

        public int MetricOf(string name)
            => _adapters.First(adapter => string.Equals(adapter.Name, name, StringComparison.OrdinalIgnoreCase)).Metric;

        /// <summary>该网卡当前默认路由的跃点。</summary>
        public int RouteMetricOf(string name)
            => DefaultRouteOf(name).Metric;

        /// <summary>该网卡默认路由的下一跳网关。</summary>
        public string GatewayOf(string name)
            => DefaultRouteOf(name).Gateway;

        /// <summary>测试准备阶段直接改路由跃点（模拟真机上历史遗留的 25 / 0 等值）。</summary>
        public void SetRouteMetric(string name, int metric)
        {
            int index = IndexOf(name);
            int routeIndex = _routes.FindIndex(route =>
                route.Index == index
                && string.Equals(route.Prefix, WindowsAdapterPriorityService.DefaultRoutePrefix, StringComparison.Ordinal));
            Assert.IsTrue(routeIndex >= 0, $"假 netsh 里没有「{name}」的默认路由");
            _routes[routeIndex] = _routes[routeIndex] with { Metric = metric };
        }

        public Task<ProcessOutcome> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken)
        {
            BeforeCommand?.Invoke();

            if (!string.Equals(fileName, "netsh.exe", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"被测服务只应执行 netsh.exe，实际为 {fileName}");
            }

            string[] args = arguments.ToArray();
            Invocations.Add(args);
            string command = string.Join(" ", args);
            Commands.Add(command);

            if (command == ShowIpv4)
            {
                return Task.FromResult(Ipv4ShowFails
                    ? new ProcessOutcome(1, string.Empty, "请求的操作需要提升。")
                    : new ProcessOutcome(0, RenderTable(_adapters.Select(ToRow)), string.Empty));
            }

            if (command == ShowIpv6)
            {
                if (Ipv6ShowFails)
                {
                    return Task.FromResult(new ProcessOutcome(1, string.Empty, "IPv6 组件未安装。"));
                }

                IEnumerable<(int Index, string Name, int Metric, bool Connected)> rows = _adapters
                    .Where(adapter => _ipv6Metrics.ContainsKey(adapter.Name))
                    .Select(adapter => (
                        adapter.Index,
                        adapter.Name,
                        Metric: _ipv6Metrics[adapter.Name],
                        adapter.Connected));
                return Task.FromResult(new ProcessOutcome(0, RenderTable(rows), string.Empty));
            }

            if (command == ShowRoute)
            {
                return Task.FromResult(RouteShowFails
                    ? new ProcessOutcome(1, string.Empty, "请求的操作需要提升。")
                    : new ProcessOutcome(0, RenderRouteTable(), string.Empty));
            }

            if (command == FlushDestinationCache)
            {
                return Task.FromResult(DestinationCacheFails
                    ? new ProcessOutcome(1, string.Empty, "请求的操作需要提升(作为管理员运行)。")
                    : new ProcessOutcome(0, string.Empty, string.Empty));
            }

            if (args.Length == 6
                && args[0] == "interface"
                && args[1] == "ipv4"
                && args[2] == "set"
                && args[3] == "interface"
                && args[5].StartsWith("metric=", StringComparison.Ordinal))
            {
                string name = args[4];
                int target = int.Parse(args[5]["metric=".Length..], CultureInfo.InvariantCulture);

                if (SetFails?.Invoke(name, target) == true)
                {
                    return Task.FromResult(new ProcessOutcome(1, string.Empty, "拒绝访问。"));
                }

                if (SetIgnored?.Invoke(name, target) == true)
                {
                    // 命令成功但系统值不变：真实环境里偶发（组策略/驱动拒绝），必须靠回读发现
                    return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
                }

                int index = _adapters.FindIndex(
                    adapter => string.Equals(adapter.Name, name, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                {
                    return Task.FromResult(new ProcessOutcome(1, string.Empty, "找不到接口。"));
                }

                _adapters[index] = _adapters[index] with { Metric = target };
                return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
            }

            // 改默认路由：interface ipv4 set route 0.0.0.0/0 <接口名> <下一跳> metric=<n> store=active
            if (args.Length == 9
                && args[0] == "interface"
                && args[1] == "ipv4"
                && args[2] == "set"
                && args[3] == "route"
                && args[4] == WindowsAdapterPriorityService.DefaultRoutePrefix
                && args[7].StartsWith("metric=", StringComparison.Ordinal)
                && args[8] == "store=active")
            {
                string name = args[5];
                string nextHop = args[6];
                int target = int.Parse(args[7]["metric=".Length..], CultureInfo.InvariantCulture);

                if (SetRouteFails?.Invoke(name, target) == true)
                {
                    return Task.FromResult(new ProcessOutcome(1, string.Empty, "拒绝访问。"));
                }

                if (SetRouteIgnored?.Invoke(name, target) == true)
                {
                    return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
                }

                int index = _adapters.FindIndex(
                    adapter => string.Equals(adapter.Name, name, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                {
                    return Task.FromResult(new ProcessOutcome(1, string.Empty, "找不到接口。"));
                }

                int routeIndex = _routes.FindIndex(route =>
                    route.Index == _adapters[index].Index
                    && string.Equals(route.Prefix, WindowsAdapterPriorityService.DefaultRoutePrefix, StringComparison.Ordinal)
                    && string.Equals(route.Gateway, nextHop, StringComparison.OrdinalIgnoreCase));
                if (routeIndex < 0)
                {
                    return Task.FromResult(new ProcessOutcome(1, string.Empty, "找不到路由。"));
                }

                _routes[routeIndex] = _routes[routeIndex] with { Metric = target };
                return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
            }

            return Task.FromResult(new ProcessOutcome(87, string.Empty, "参数错误。"));
        }

        private int IndexOf(string name)
            => _adapters.First(adapter => string.Equals(adapter.Name, name, StringComparison.OrdinalIgnoreCase)).Index;

        private FakeRoute DefaultRouteOf(string name)
        {
            int index = IndexOf(name);
            return _routes.First(route =>
                route.Index == index
                && string.Equals(route.Prefix, WindowsAdapterPriorityService.DefaultRoutePrefix, StringComparison.Ordinal));
        }

        private static (int Index, string Name, int Metric, bool Connected) ToRow(FakeAdapter adapter)
            => (adapter.Index, adapter.Name, adapter.Metric, adapter.Connected);

        /// <summary>按真实 netsh 的列宽渲染接口表（表头同样是本地化中文 + 虚线分隔行）。</summary>
        private static string RenderTable(IEnumerable<(int Index, string Name, int Metric, bool Connected)> rows)
        {
            var builder = new System.Text.StringBuilder();
            builder.AppendLine("Idx Met MTU 状态 名称");
            builder.AppendLine("--- ---------- ---------- ------------ ---------------------------");
            foreach ((int index, string name, int metric, bool connected) in rows)
            {
                string state = connected ? "connected" : "disconnected";
                builder.AppendLine($"{index,3} {metric,11} {1500,10}  {state,-12} {name}");
            }

            return builder.ToString();
        }

        /// <summary>
        /// 按真实 netsh 的列宽渲染路由表（Publish Type Met Prefix Idx Gateway/Interface Name）。
        /// 故意用中文系统的本地化表头与「否 手动」两列，因为真机就是中文系统，
        /// 早期实现只认英文 No/Manual 导致真机一条路由都读不到。
        /// </summary>
        private string RenderRouteTable()
        {
            var builder = new System.Text.StringBuilder();
            builder.AppendLine("发布 类型 跃点数 前缀 索引 网关/接口名称");
            builder.AppendLine("---- ---- ----- -------- --- ----------------");
            foreach (FakeRoute route in _routes)
            {
                builder.AppendLine($"否 手动 {route.Metric} {route.Prefix} {route.Index} {route.Gateway}");
            }

            return builder.ToString();
        }

        private sealed record FakeAdapter(string Name, int Metric, bool Connected, int Index);

        private sealed record FakeRoute(string Prefix, int Index, string Gateway, int Metric);
    }
}
