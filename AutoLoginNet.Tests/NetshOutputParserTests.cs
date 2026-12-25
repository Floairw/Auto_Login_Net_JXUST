using AutoLoginNet.Network;
using AutoLoginNet.Processes;
using AutoLoginNet.Windows;

namespace AutoLoginNet.Tests;

/// <summary>
/// <see cref="NetshOutputParser"/> 的回归测试：用真实的中英文 netsh 输出样本验证字段解析，
/// 覆盖接口表、IPv4 默认路由表，以及 DNS 的静态 / DHCP / 无配置三种形态。
/// </summary>
[TestClass]
public sealed class NetshOutputParserTests
{
    [TestMethod]
    public void ParseInterfaceTable_ChineseOutput_ParsesIdxMetricStateAndName()
    {
        const string output = """
            Idx Met MTU 状态 名称
            --- ---------- ---------- ------------ ---------------------------
              9          35        1500  connected     WLAN
             60          25        1500  connected     以太网 2
             13        5000        1500  connected     vEthernet (Default Switch)
            """;

        IReadOnlyList<NetshOutputParser.NetshInterfaceRow> rows = NetshOutputParser.ParseInterfaceTable(output);

        Assert.AreEqual(3, rows.Count);
        Assert.AreEqual("WLAN", rows[0].Name);
        Assert.AreEqual(35, rows[0].Metric);
        Assert.AreEqual(9, rows[0].Index);
        Assert.IsTrue(rows[0].Connected);
        Assert.AreEqual("以太网 2", rows[1].Name, "名称里的空格必须原样保留");
        Assert.AreEqual(60, rows[1].Index);
        Assert.AreEqual("vEthernet (Default Switch)", rows[2].Name, "名称里的括号必须原样保留");
        Assert.AreEqual(5000, rows[2].Metric);
    }

    [TestMethod]
    public void ParseInterfaceTable_EnglishOutput_MapsDisconnectedState()
    {
        const string output = """
            Idx Met MTU State         Name
            --- ---------- ---------- ------------- ---------------------------
              1          25        1500  connected     Ethernet
              2          35        1500  disconnected  Wi-Fi
            """;

        IReadOnlyList<NetshOutputParser.NetshInterfaceRow> rows = NetshOutputParser.ParseInterfaceTable(output);

        Assert.AreEqual(2, rows.Count);
        Assert.IsTrue(rows[0].Connected);
        Assert.AreEqual("Ethernet", rows[0].Name);
        Assert.IsFalse(rows[1].Connected, "disconnected 必须解析为未连接，否则会给掉线网卡写跃点");
        Assert.AreEqual("Wi-Fi", rows[1].Name);
    }

    [TestMethod]
    public void ParseInterfaceTable_ChineseConnectedStateWords_AreRecognized()
    {
        const string output = """
            Idx Met MTU 状态 名称
            --- ---------- ---------- ------------ ---------------------------
              9          35        1500  已连接       WLAN
             60          25        1500  已断开       以太网 2
            """;

        IReadOnlyList<NetshOutputParser.NetshInterfaceRow> rows = NetshOutputParser.ParseInterfaceTable(output);

        Assert.IsTrue(rows[0].Connected);
        Assert.IsFalse(rows[1].Connected);
    }

    [TestMethod]
    public void ParseRouteTable_EnglishOutput_KeepsOnlyDefaultRoutesWithIpv4Gateway()
    {
        const string output = """
            Publish  Type      Met  Prefix                    Idx  Gateway/Interface Name
            -------  --------  ----  ------------------------  ---  ---------------------------
            No       Manual    0     0.0.0.0/0                   9  10.48.164.237
            No       Manual    25    0.0.0.0/0                  60  10.31.126.19
            No       System    256   10.31.126.0/24             60  Ethernet 2
            No       Manual    0     127.0.0.0/8                 1  On-link
            """;

        IReadOnlyList<NetshOutputParser.NetshRouteRow> rows = NetshOutputParser.ParseRouteTable(output);

        Assert.AreEqual(2, rows.Count, "非默认前缀与 On-link 网关都不该被当成可修改的默认路由");
        Assert.AreEqual(9, rows[0].Index);
        Assert.AreEqual("10.48.164.237", rows[0].Gateway);
        Assert.AreEqual(0, rows[0].Metric);
        Assert.AreEqual(60, rows[1].Index);
        Assert.AreEqual(25, rows[1].Metric);
    }

    [TestMethod]
    public void ParseRouteTable_ChineseOutput_IgnoresLocalizedPublishAndTypeColumns()
    {
        // 中文系统的 Publish/Type 是「否 手动」：解析不能依赖这两列的文字
        const string output = """
            发布 类型 跃点数 前缀 索引 网关/接口名称
            --- ---- ------ -------- --- ----------------
            否   手动 0    0.0.0.0/0    4   10.22.128.1
            否   手动 25   0.0.0.0/0   60   10.31.126.19
            否   手动 0     127.0.0.0/8    1   On-link
            """;

        IReadOnlyList<NetshOutputParser.NetshRouteRow> rows = NetshOutputParser.ParseRouteTable(output);

        Assert.AreEqual(2, rows.Count);
        Assert.AreEqual(4, rows[0].Index);
        Assert.AreEqual("10.22.128.1", rows[0].Gateway);
        Assert.AreEqual(60, rows[1].Index);
        Assert.AreEqual(25, rows[1].Metric);
    }

    [TestMethod]
    public void ParseDnsConfiguration_StaticServers_PrefersStaticSection()
    {
        const string output = """
        Configuration for interface "Ethernet"
            Statically Configured DNS Servers:    114.114.114.114
                                                  223.5.5.5
            DNS servers configured through DHCP:  10.16.1.3
            Register with which suffix:           Primary only
        """;

        DnsPair? dns = NetshOutputParser.ParseDnsConfiguration(output);

        Assert.IsNotNull(dns);
        Assert.IsTrue(dns!.Value.IsStatic, "静态小节存在时必须优先采用静态配置");
        Assert.AreEqual("114.114.114.114", dns.Value.Primary);
        Assert.AreEqual("223.5.5.5", dns.Value.Backup);
        Assert.AreEqual("手动设置", dns.Value.SourceText, "静态配置的来源文案应标明手动设置");
    }

    [TestMethod]
    public void ParseDnsConfiguration_DhcpServers_WhenStaticSectionIsNone()
    {
        // 「改回自动获取」之后的真实输出形态：静态小节为 None，地址在 DHCP 小节
        const string output = """
        Configuration for interface "Ethernet"
            Statically Configured DNS Servers:    None
            DNS servers configured through DHCP:  10.16.1.3
                                                  10.16.1.2
            Register with which suffix:           Primary only
        """;

        DnsPair? dns = NetshOutputParser.ParseDnsConfiguration(output);

        Assert.IsNotNull(dns, "自动获取时也应能读出实际生效的 DNS");
        Assert.IsFalse(dns!.Value.IsStatic);
        Assert.AreEqual("10.16.1.3", dns.Value.Primary);
        Assert.AreEqual("10.16.1.2", dns.Value.Backup);
        Assert.AreEqual("自动获取(DHCP)", dns.Value.SourceText, "DHCP 下发的来源文案应标明自动获取");
    }

    [TestMethod]
    public void ParseDnsConfiguration_ChineseOutput_ParsesDhcpSection()
    {
        const string output = "接口 \"以太网\" 的配置\r\n    静态配置的 DNS 服务器:    None\r\n    通过 DHCP 配置的 DNS 服务器:  10.16.1.3\r\n                                  10.16.1.2\r\n    用哪个后缀注册:            仅主后缀\r\n";

        DnsPair? dns = NetshOutputParser.ParseDnsConfiguration(output);

        Assert.IsNotNull(dns);
        Assert.IsFalse(dns!.Value.IsStatic);
        Assert.AreEqual("10.16.1.3", dns.Value.Primary);
        Assert.AreEqual("10.16.1.2", dns.Value.Backup);
    }

    [TestMethod]
    public void ParseDnsConfiguration_NonEnglishLocalizedOutput_DistinguishesStaticAndDhcpByStructure()
    {
        // 非中英系统（示例为德语）既有中英标题都识别不到：按「含 DNS 的标签: 值」结构兜底区分静态与 DHCP 小节
        const string staticOutput = """
            Konfiguration für Schnittstelle "Ethernet"
                Statisch konfigurierte DNS-Server:    114.114.114.114
                                                       223.5.5.5
                Durch DHCP konfigurierte DNS-Server:  Keine
                Mit welchem Suffix registrieren:      Nur primär
            """;

        DnsPair? staticDns = NetshOutputParser.ParseDnsConfiguration(staticOutput);

        Assert.IsNotNull(staticDns);
        Assert.IsTrue(staticDns!.Value.IsStatic, "标签不含 DHCP 的 DNS 小节应归为静态配置");
        Assert.AreEqual("114.114.114.114", staticDns.Value.Primary);
        Assert.AreEqual("223.5.5.5", staticDns.Value.Backup);

        // 静态小节为 None 类占位时，同一结构下 DHCP 小节应识别为自动获取，而不是误判为静态或无配置
        const string dhcpOutput = """
            Konfiguration für Schnittstelle "Ethernet"
                Statisch konfigurierte DNS-Server:    Keine
                Durch DHCP konfigurierte DNS-Server:  10.16.1.3
                                                       10.16.1.2
                Mit welchem Suffix registrieren:      Nur primär
            """;

        DnsPair? dhcpDns = NetshOutputParser.ParseDnsConfiguration(dhcpOutput);

        Assert.IsNotNull(dhcpDns);
        Assert.IsFalse(dhcpDns!.Value.IsStatic, "标签含 DHCP 的 DNS 小节应归为自动获取");
        Assert.AreEqual("10.16.1.3", dhcpDns.Value.Primary);
        Assert.AreEqual("10.16.1.2", dhcpDns.Value.Backup);
    }

    [TestMethod]
    public void ParseDnsConfiguration_NoneOnly_ReturnsNull()
    {
        const string output = """
        Configuration for interface "vEthernet"
            Statically Configured DNS Servers:    None
            DNS servers configured through DHCP:  None
            Register with which suffix:           None
        """;

        Assert.IsNull(NetshOutputParser.ParseDnsConfiguration(output), "两个小节都没有地址时必须是「无配置」");
    }

    [TestMethod]
    public void ParseDnsServerAddresses_StaticServers_ReturnAll()
    {
        // 写入前会清空全部静态配置：只记前两条会让第 3 条在回滚时永久丢失
        const string output = """
        Configuration for interface "Ethernet"
            Statically Configured DNS Servers:    114.114.114.114
                                                  223.5.5.5
                                                  119.29.29.29
            Register with which suffix:           Primary only
        """;

        IReadOnlyList<string> addresses = NetshOutputParser.ParseDnsServerAddresses(output);

        CollectionAssert.AreEqual(
            new[] { "114.114.114.114", "223.5.5.5", "119.29.29.29" },
            addresses.ToArray());
    }

    [TestMethod]
    public void ParseDnsServerAddresses_DhcpServers_ReturnAll()
    {
        const string output = """
        Configuration for interface "Ethernet"
            Statically Configured DNS Servers:    None
            DNS servers configured through DHCP:  10.16.1.3
                                                  10.16.1.2
                                                  10.16.1.4
            Register with which suffix:           Primary only
        """;

        CollectionAssert.AreEqual(
            new[] { "10.16.1.3", "10.16.1.2", "10.16.1.4" },
            NetshOutputParser.ParseDnsServerAddresses(output).ToArray());
    }

    [TestMethod]
    public void ParseDnsServerAddresses_NoServers_ReturnsEmpty()
        => Assert.AreEqual(0, NetshOutputParser.ParseDnsServerAddresses(string.Empty).Count);

    [TestMethod]
    public void ParseAll_EmptyOrGarbageInput_ReturnsEmpty()
    {
        Assert.AreEqual(0, NetshOutputParser.ParseInterfaceTable("   \r\n\r\n").Count);
        Assert.AreEqual(0, NetshOutputParser.ParseRouteTable("   \r\n\r\n").Count);
        Assert.IsNull(NetshOutputParser.ParseDnsConfiguration(string.Empty));
    }

    /// <summary>表格中间混入 netsh 错误文本与空行时，只跳过噪声行，有效行照常解析。</summary>
    [TestMethod]
    public void ParseTables_SkipErrorTextAndBlankLines()
    {
        const string interfaceOutput = """
            Idx Met MTU 状态 名称
            --- ---------- ---------- ------------ ---------------------------
              9          35        1500  connected     WLAN
            netsh 出错：请求的操作需要提升。
             60          25        1500  connected     以太网 2

            """;

        IReadOnlyList<NetshOutputParser.NetshInterfaceRow> interfaces =
            NetshOutputParser.ParseInterfaceTable(interfaceOutput);

        Assert.AreEqual(2, interfaces.Count, "表头、虚线、空行与错误文本都不该被当成网卡");
        Assert.AreEqual("WLAN", interfaces[0].Name);
        Assert.AreEqual(9, interfaces[0].Index);
        Assert.AreEqual("以太网 2", interfaces[1].Name);

        const string routeOutput = """
            Publish  Type      Met  Prefix                    Idx  Gateway/Interface Name
            -------  --------  ----  ------------------------  ---  ---------------------------
            netsh 出错：请求的操作需要提升。
            No       Manual    0     0.0.0.0/0                   9  10.48.164.237
            No       Manual    0     0.0.0.0/0                   1  On-link

            """;

        IReadOnlyList<NetshOutputParser.NetshRouteRow> routes =
            NetshOutputParser.ParseRouteTable(routeOutput);

        Assert.AreEqual(1, routes.Count, "网关是 On-link 的默认路由没法用 set route 定位，必须跳过");
        Assert.AreEqual("10.48.164.237", routes[0].Gateway);
    }

    [TestMethod]
    public async Task RealNetshOutput_DefaultProcessRunner_DecodesInterfaceTable()
    {
        ProcessOutcome outcome = await AutoLoginNet.Processes.ProcessRunner.RunAsync(
            "netsh.exe",
            new[] { "interface", "ipv4", "show", "interfaces" },
            10000);
        if (outcome.ExitCode != 0)
        {
            Assert.Inconclusive("当前测试宿主无法执行 netsh：" + outcome.Diagnostic);
        }

        IReadOnlyList<NetshOutputParser.NetshInterfaceRow> rows =
            NetshOutputParser.ParseInterfaceTable(outcome.StdOut);

        Assert.IsTrue(rows.Count > 0, "真实 netsh 输出的中文表头与网卡状态必须能正常解析，默认解码不能用 GBK 把 UTF-8 输出解乱");
    }
}
