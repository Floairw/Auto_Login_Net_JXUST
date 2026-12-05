using AutoLoginNet.Configuration;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Network;

namespace AutoLoginNet.Tests;

[TestClass]
public sealed class NetworkDetectorTests
{
    [TestMethod]
    [DataRow(true, false, AuthRequirement.Required)]
    [DataRow(true, true, AuthRequirement.NotRequired)]
    [DataRow(false, true, AuthRequirement.NotRequired)]
    [DataRow(false, false, AuthRequirement.Unknown)]
    public void Evaluate_MapsProbeResultsToRequirement(bool campus, bool external, AuthRequirement expected)
        => Assert.AreEqual(expected, NetworkDetector.Evaluate(campus, external));

    [TestMethod]
    public async Task DetectAsync_ReturnsSnapshotFromProbe()
    {
        var probe = new FakeProbe
        {
            HttpResult = new ProbeResult("10.17.8.18", true, TimeSpan.FromMilliseconds(12), "HTTP 200", "HTTP"),
            PingResult = new ProbeResult("baidu.com", false, TimeSpan.FromSeconds(1), "超时", "ICMP"),
        };

        var detector = new NetworkDetector(NewOptions(), probe, new RecordingLogService());
        NetworkSnapshot snapshot = await detector.DetectAsync();

        Assert.AreEqual(AuthRequirement.Required, snapshot.Requirement);
        Assert.IsFalse(snapshot.IsOnline);
        Assert.IsTrue(snapshot.Campus.Reachable);
        Assert.IsFalse(snapshot.External.Reachable);
    }

    [TestMethod]
    public async Task DetectAsync_ProbeThrows_ReturnsUnknownSnapshotInsteadOfThrowing()
    {
        var probe = new FakeProbe { ThrowOnPing = true };
        var detector = new NetworkDetector(NewOptions(), probe, new RecordingLogService());

        NetworkSnapshot snapshot = await detector.DetectAsync();

        Assert.AreEqual(AuthRequirement.Unknown, snapshot.Requirement);
    }

    [TestMethod]
    public async Task WaitForReadyAsync_RetriesConfiguredCountWhenNetworkStaysDown()
    {
        var options = NewOptions();
        options.Startup.NetworkReadyMaxRetries = 3;
        options.Startup.NetworkReadyRetryDelayMs = 1;

        int checks = 0;
        var log = new RecordingLogService();
        var detector = new NetworkDetector(options, new FakeProbe(), log, () =>
        {
            checks++;
            return false;
        });

        bool ready = await detector.WaitForReadyAsync();

        Assert.IsFalse(ready);
        Assert.AreEqual(3, checks, "重试次数必须等于配置值");
        Assert.IsTrue(log.Entries.Any(e => e.Message.Contains("等待网络就绪超时", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task WaitForReadyAsync_ReturnsTrueAsSoonAsNetworkAppears()
    {
        var options = NewOptions();
        options.Startup.NetworkReadyMaxRetries = 5;
        options.Startup.NetworkReadyRetryDelayMs = 1;

        int checks = 0;
        var detector = new NetworkDetector(options, new FakeProbe(), new RecordingLogService(), () =>
        {
            checks++;
            return checks == 3;
        });

        bool ready = await detector.WaitForReadyAsync();

        Assert.IsTrue(ready);
        Assert.AreEqual(3, checks, "网络出现后应立即返回，不再重试");
    }

    [TestMethod]
    public void NetworkSnapshot_IsOutsideCampus_OnlyWhenCampusDownAndInternetUp()
    {
        var campusDown = new ProbeResult("10.17.8.18", false, TimeSpan.Zero, "超时", "HTTP");
        var campusUp = campusDown with { Reachable = true };
        var externalUp = new ProbeResult("www.baidu.com", true, TimeSpan.Zero, string.Empty, "ICMP");

        Assert.IsTrue(
            new NetworkSnapshot(campusDown, externalUp, AuthRequirement.NotRequired, DateTimeOffset.Now).IsOutsideCampus,
            "外网可达且认证服务器不可达，说明不在校园网");

        Assert.IsFalse(
            new NetworkSnapshot(campusUp, externalUp, AuthRequirement.NotRequired, DateTimeOffset.Now).IsOutsideCampus,
            "认证服务器可达时仍在校园网内");

        Assert.IsFalse(
            new NetworkSnapshot(campusDown, campusDown, AuthRequirement.Unknown, DateTimeOffset.Now).IsOutsideCampus,
            "两边都不可达是断网，不能据此关闭功能");

        Assert.IsFalse(NetworkSnapshot.Failure("探测异常").IsOutsideCampus);
    }

    [TestMethod]
    public void ProbeResult_FormatsSummary()
    {
        var reachable = new ProbeResult("baidu.com", true, TimeSpan.FromMilliseconds(42), "1.2.3.4 延迟 42 ms", "ICMP");
        Assert.IsTrue(reachable.Summary.Contains("可达", StringComparison.Ordinal));
        Assert.IsTrue(reachable.Summary.Contains("42", StringComparison.Ordinal));

        var unreachable = new ProbeResult("baidu.com", false, TimeSpan.FromSeconds(1), "超时", "ICMP");
        Assert.IsTrue(unreachable.Summary.Contains("不可达", StringComparison.Ordinal));
    }

    [TestMethod]
    public void NetworkSnapshot_Conclusion_DiffersByRequirement()
    {
        var campus = new ProbeResult("c", true, TimeSpan.Zero, "", "HTTP");
        var external = new ProbeResult("e", false, TimeSpan.Zero, "", "ICMP");

        var required = new NetworkSnapshot(campus, external, AuthRequirement.Required, DateTimeOffset.Now);
        var notRequired = new NetworkSnapshot(campus, external with { Reachable = true }, AuthRequirement.NotRequired, DateTimeOffset.Now);
        var unknown = new NetworkSnapshot(campus with { Reachable = false }, external, AuthRequirement.Unknown, DateTimeOffset.Now);

        Assert.IsTrue(required.Conclusion.Contains("需要认证", StringComparison.Ordinal));
        Assert.IsTrue(notRequired.Conclusion.Contains("无需重复认证", StringComparison.Ordinal));
        Assert.IsTrue(unknown.Conclusion.Contains("未知", StringComparison.Ordinal));
    }

    private static AppOptions NewOptions()
    {
        var options = new AppOptions();
        options.Normalize();
        return options;
    }

    private sealed class FakeProbe : INetworkProbe
    {
        public ProbeResult HttpResult { get; set; } = new("campus", true, TimeSpan.Zero, "", "HTTP");

        public ProbeResult PingResult { get; set; } = new("external", true, TimeSpan.Zero, "", "ICMP");

        public bool ThrowOnPing { get; set; }

        public Task<ProbeResult> PingAsync(string host, int timeoutMs, int tcpFallbackPort = 0, CancellationToken cancellationToken = default)
            => ThrowOnPing
                ? Task.FromException<ProbeResult>(new InvalidOperationException("探测失败"))
                : Task.FromResult(PingResult);

        public Task<ProbeResult> ProbeHttpAsync(string url, int timeoutMs, CancellationToken cancellationToken = default)
            => ThrowOnPing
                ? Task.FromException<ProbeResult>(new InvalidOperationException("探测失败"))
                : Task.FromResult(HttpResult);
    }
}

[TestClass]
public sealed class WindowsDnsParsingTests
{
    // ---------- ParseDnsConfiguration：静态优先，其次 DHCP ----------

    [TestMethod]
    public void ParseDnsConfiguration_PrefersStaticServers()
    {
        const string output = """
        Configuration for interface "Ethernet"
            Statically Configured DNS Servers:    114.114.114.114
                                                  223.5.5.5
            Register with which suffix:           Primary only
        """;

        DnsPair? dns = WindowsDnsService.ParseDnsConfiguration(output);

        Assert.IsNotNull(dns);
        Assert.IsTrue(dns!.Value.IsStatic);
        Assert.AreEqual("114.114.114.114", dns.Value.Primary);
        Assert.AreEqual("223.5.5.5", dns.Value.Backup);
        Assert.AreEqual("手动设置", dns.Value.SourceText);
    }

    [TestMethod]
    public void ParseDnsConfiguration_ReadsDhcpServersWhenNoStaticConfigured()
    {
        // 这是「改回自动获取」之后的真实输出形态：静态小节为 None，地址在 DHCP 小节。
        // 旧实现只解析静态小节，因此会把这种情况误读成「没有 DNS」。
        const string output = """
        Configuration for interface "Ethernet"
            Statically Configured DNS Servers:    None
            DNS servers configured through DHCP:  10.16.1.3
                                                  10.16.1.2
            Register with which suffix:           Primary only
        """;

        DnsPair? dns = WindowsDnsService.ParseDnsConfiguration(output);

        Assert.IsNotNull(dns, "自动获取时也应能读出实际生效的 DNS");
        Assert.IsFalse(dns!.Value.IsStatic);
        Assert.AreEqual("10.16.1.3", dns.Value.Primary);
        Assert.AreEqual("10.16.1.2", dns.Value.Backup);
        Assert.AreEqual("自动获取(DHCP)", dns.Value.SourceText);
    }

    [TestMethod]
    public void ParseDnsConfiguration_ChineseDhcpServers()
    {
        const string output = "接口 \"以太网\" 的配置\r\n    静态配置的 DNS 服务器:    None\r\n    通过 DHCP 配置的 DNS 服务器:  10.16.1.3\r\n                                  10.16.1.2\r\n    用哪个后缀注册:            仅主后缀\r\n";

        DnsPair? dns = WindowsDnsService.ParseDnsConfiguration(output);

        Assert.IsNotNull(dns);
        Assert.IsFalse(dns!.Value.IsStatic);
        Assert.AreEqual("10.16.1.3", dns.Value.Primary);
    }

    [TestMethod]
    public void ParseDnsConfiguration_NoServersAtAll_ReturnsNull()
    {
        const string output = """
        Configuration for interface "vEthernet"
            Statically Configured DNS Servers:    None
            DNS servers configured through DHCP:  None
            Register with which suffix:           None
        """;

        Assert.IsNull(WindowsDnsService.ParseDnsConfiguration(output));
    }

    [TestMethod]
    public void AddressesMatch_ToleratesWhitespaceAndIpv4MappedPrefix()
    {
        Assert.IsTrue(WindowsDnsService.AddressesMatch("114.114.114.114", " 114.114.114.114 "));
        Assert.IsTrue(WindowsDnsService.AddressesMatch("::ffff:114.114.114.114", "114.114.114.114"));
        Assert.IsFalse(WindowsDnsService.AddressesMatch("114.114.114.114", "223.5.5.5"));
    }

    [TestMethod]
    public void DnsPair_ToString_IncludesSource()
    {
        Assert.AreEqual("手动设置：1.1.1.1 / 1.0.0.1", new DnsPair("1.1.1.1", "1.0.0.1").ToString());
        Assert.AreEqual("手动设置：1.1.1.1", new DnsPair("1.1.1.1", string.Empty).ToString());
        Assert.AreEqual("自动获取(DHCP)：10.0.0.1", new DnsPair("10.0.0.1", string.Empty, IsStatic: false).ToString());
    }
}

[TestClass]
public sealed class AdapterInfoTests
{
    [TestMethod]
    public void Display_IncludesNameAndAddress()
    {
        var adapter = new AdapterInfo(12, "以太网", "10.22.1.5");
        Assert.AreEqual("以太网（10.22.1.5）", adapter.Display);
    }

    [TestMethod]
    public void Name_IsPassedThroughVerbatim()
    {
        // 网卡名会直接作为 netsh 的接口参数；实测 netsh 的 show/set dnsservers
        // 只接受位置参数形式的名称，不接受 idx=，因此模型里不能夹带任何 netsh 语法。
        var adapter = new AdapterInfo(12, "以太网", "10.22.1.5");

        Assert.AreEqual("以太网", adapter.Name);
        Assert.IsFalse(adapter.Name.Contains("idx=", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(adapter.Name.Contains('"'));
    }
}

[TestClass]
public sealed class WindowsNetworkAdapterResolverTests
{
    [TestMethod]
    public async Task ResolveByRoutingAsync_ParsesIpv4SelectionFromJsonOutput()
    {
        var resolver = NewResolver("""{"ip":"10.22.0.5","idx":12,"alias":"以太网"}""");

        AdapterInfo? resolved = await resolver.ResolveByRoutingAsync("10.17.8.18");

        Assert.IsNotNull(resolved);
        AdapterInfo adapter = resolved!.Value;
        Assert.AreEqual(12, adapter.Index, "接口索引要用于 DnsClient 等按索引寻址的路径");
        Assert.AreEqual("以太网", adapter.Name, "网卡别名（中文名）必须原样保留");
        Assert.AreEqual("10.22.0.5", adapter.IPv4Address);
    }

    [TestMethod]
    public async Task ResolveByRoutingAsync_EmptyOutput_ReturnsNull()
    {
        var resolver = NewResolver(string.Empty);

        Assert.IsNull(
            await resolver.ResolveByRoutingAsync("10.17.8.18"),
            "PowerShell 没有输出（执行失败或路由表无结果）时应返回 null，交给默认网关回退");
    }

    [TestMethod]
    public async Task ResolveByRoutingAsync_InvalidJson_ReturnsNull()
    {
        var log = new RecordingLogService();
        var resolver = new WindowsNetworkAdapterResolver(
            log,
            (_, _, _, _) => Task.FromResult<string?>("这不是 JSON"));

        Assert.IsNull(await resolver.ResolveByRoutingAsync("10.17.8.18"), "非法输出不能抛异常，按解析失败处理");
    }

    [TestMethod]
    public async Task ResolveByRoutingAsync_NonIpv4Selection_ReturnsNull()
    {
        // Find-NetRoute 对 IPv6 目标会返回 IPv6 地址：不能当成 IPv4 网卡去改 DNS
        var resolver = NewResolver("""{"ip":"fe80::1","idx":12,"alias":"以太网"}""");

        Assert.IsNull(await resolver.ResolveByRoutingAsync("2001:4860:4860::8888"));
    }

    [TestMethod]
    public async Task ResolveByRoutingAsync_MissingIp_ReturnsNull()
    {
        var resolver = NewResolver("""{"idx":12,"alias":"以太网"}""");

        Assert.IsNull(await resolver.ResolveByRoutingAsync("10.17.8.18"), "缺少 ip 字段的 JSON 不是有效选路结果");
    }

    [TestMethod]
    public async Task ResolveByRoutingAsync_IllegalDestination_DoesNotRunPowerShell()
    {
        // 目标地址来自配置：非法字符必须在执行前拦掉，且脚本正文与命令行都不含地址
        string? executedScript = null;
        IReadOnlyDictionary<string, string>? executedEnvironment = null;
        var log = new RecordingLogService();
        var resolver = new WindowsNetworkAdapterResolver(
            log,
            (script, environment, _, _) =>
            {
                executedScript = script;
                executedEnvironment = environment;
                return Task.FromResult<string?>(null);
            });

        Assert.IsNull(await resolver.ResolveByRoutingAsync("1.1.1.1');calc;('"), "非法目标地址应直接判定解析失败");
        Assert.IsNull(executedScript, "非法目标地址不得执行 PowerShell");
        Assert.IsNull(executedEnvironment);
        Assert.IsTrue(log.Contains("目标地址含非法字符", LogLevel.Warning));
    }

    [TestMethod]
    public async Task ResolveByRoutingAsync_PassesDestinationThroughEnvironment()
    {
        // 消除拼接：Find-NetRoute 的目标地址经环境变量传入，脚本正文固定
        string? executedScript = null;
        IReadOnlyDictionary<string, string>? executedEnvironment = null;
        var resolver = new WindowsNetworkAdapterResolver(
            new RecordingLogService(),
            (script, environment, _, _) =>
            {
                executedScript = script;
                executedEnvironment = environment;
                return Task.FromResult<string?>(null);
            });

        await resolver.ResolveByRoutingAsync("10.17.8.18");

        Assert.IsNotNull(executedScript, "合法目标地址应执行 PowerShell");
        Assert.IsFalse(
            executedScript!.Contains("10.17.8.18", StringComparison.Ordinal),
            "目标地址不得拼进脚本正文");
        Assert.IsNotNull(executedEnvironment);
        Assert.AreEqual("10.17.8.18", executedEnvironment!["ALN_ROUTE_TARGET"]);
    }

    [TestMethod]
    [DataRow("1.1.1.1", "1.1.1.1")]
    [DataRow(" 10.17.8.18 ", "10.17.8.18")]
    [DataRow("auth.jxust.edu.cn", "auth.jxust.edu.cn")]
    [DataRow("2001:4860:4860::8888", "2001:4860:4860::8888")]
    public void TryNormalizeDestination_AcceptsIpLiteralAndHostName(string input, string expected)
    {
        Assert.IsTrue(WindowsNetworkAdapterResolver.TryNormalizeDestination(input, out string normalized));
        Assert.AreEqual(expected, normalized);
    }

    [TestMethod]
    [DataRow("1.1.1.1');calc;('")]
    [DataRow("a b")]
    [DataRow("-bad.example.com")]
    [DataRow("")]
    [DataRow("   ")]
    public void TryNormalizeDestination_RejectsIllegalInput(string input)
        => Assert.IsFalse(WindowsNetworkAdapterResolver.TryNormalizeDestination(input, out _));

    /// <summary>用预置 JSON 构造解析器：不触发真实 Find-NetRoute，也不进入默认网关回退。</summary>
    private static WindowsNetworkAdapterResolver NewResolver(string? json)
        => new(new RecordingLogService(), (_, _, _, _) => Task.FromResult(json));

    [TestMethod]
    public async Task ResolveAsync_ReturnsAdapterWithIntactLocalizedName()
    {
        var resolver = new WindowsNetworkAdapterResolver(new RecordingLogService());

        // 以校园网认证服务器为目标：应解析出实际承载它的网卡
        AdapterInfo? adapter = await resolver.ResolveAsync("10.17.8.18");

        if (adapter is null)
        {
            Assert.Inconclusive("当前环境没有可用网卡（例如离线运行），跳过该断言");
            return;
        }

        Assert.IsTrue(adapter.Value.Index >= 0, "应解析出接口索引");
        Assert.IsTrue(System.Net.IPAddress.TryParse(adapter.Value.IPv4Address, out _), "应解析出合法的 IPv4 地址");
        Assert.IsFalse(
            adapter.Value.Name.Contains('\uFFFD'),
            $"网卡名称不应出现替换字符（编码问题）：{adapter.Value.Name}");

        // 中文系统上名称应是可读中文；同时绝不能是「�」这类乱码
        Assert.IsFalse(string.IsNullOrWhiteSpace(adapter.Value.Name));
    }
}
