using AutoLoginNet.SniFix;
using System.Buffers.Binary;

namespace AutoLoginNet.Tests;

/// <summary>
/// UU 协议伪装层的测试：只覆盖不依赖驱动与真实网络的纯逻辑（选项默认值、filter 生成、错误码文案）。
/// 驱动加载与报文改写需要管理员权限和真实网卡，放到手工验证。
/// </summary>
[TestClass]
public sealed class UuDisguiseTests
{
    /// <summary>默认参数应当与实测有效的数值一致，改错会导致绕过失效。</summary>
    [TestMethod]
    public void Options_Defaults_MatchValidatedValues()
    {
        var options = new UuDisguiseOptions();

        // 实测 10 字节能绕过内容匹配，100 字节不能
        Assert.AreEqual(10, options.TcpChunkSize);
        // 不留间隔时系统会把多段合并成一个 TCP 段，失去拆分意义
        Assert.AreEqual(15, options.TcpChunkDelayMs);
        Assert.AreEqual(9999, options.UdpProbePort);
        CollectionAssert.AreEquivalent(new[] { 8764, 8080 }, options.TcpPorts.ToArray());
        // 服务器 IP 表直接决定哪些 443 流量会被拆分，改错会让伪装漏做
        CollectionAssert.AreEqual(
            new[]
            {
                "42.186.111.140",
                "42.186.111.111",
                "42.186.78.193",
                "42.186.225.91",
                "42.186.118.60",
                "59.111.44.23",
            },
            options.HostIps.ToArray());
    }

    /// <summary>
    /// 出站 filter 必须同时覆盖两类目标：
    /// 按端口的 TCP 私有协议，以及跑在 443 上的 UU 服务器 IP。
    /// </summary>
    [TestMethod]
    public void BuildOutboundFilter_CoversTcpPortsAndHostIps()
    {
        var options = new UuDisguiseOptions
        {
            TcpPorts = new[] { 8764, 8080 },
            HostIps = new[] { "42.186.111.140", "59.111.44.23" },
            UdpProbePort = 9999,
        };

        string filter = UuProtocolDisguiser.BuildOutboundFilter(options);

        StringAssert.Contains(filter, "outbound");
        StringAssert.Contains(filter, "tcp.DstPort == 8764");
        StringAssert.Contains(filter, "tcp.DstPort == 8080");
        StringAssert.Contains(filter, "ip.DstAddr == 42.186.111.140");
        StringAssert.Contains(filter, "ip.DstAddr == 59.111.44.23");
        StringAssert.Contains(filter, "tcp.DstPort == 443");
        StringAssert.Contains(filter, "udp.DstPort == 9999");
        // 必须先限定 IPv4：报文改写按 IPv4 头偏移计算，IPv6 包混进来会被写坏
        StringAssert.Contains(filter, "outbound and ip and");
    }

    /// <summary>没有服务器 IP 时不应生成空的 IP 条件（会变成非法 filter）。</summary>
    [TestMethod]
    public void BuildOutboundFilter_WithoutHostIps_OmitsIpClause()
    {
        var options = new UuDisguiseOptions
        {
            TcpPorts = new[] { 8764 },
            HostIps = Array.Empty<string>(),
            UdpProbePort = 9999,
        };

        string filter = UuProtocolDisguiser.BuildOutboundFilter(options);

        Assert.IsFalse(filter.Contains("ip.DstAddr", StringComparison.Ordinal));
        StringAssert.Contains(filter, "tcp.DstPort == 8764");
    }

    /// <summary>入站 filter 同样必须限定 IPv4，避免把 IPv6 的 UDP 包截进来做末字节还原。</summary>
    [TestMethod]
    public void BuildInboundFilter_RestrictsToIpv4Udp()
    {
        var options = new UuDisguiseOptions { UdpProbePort = 9999 };

        string filter = UuProtocolDisguiser.BuildInboundFilter(options);

        StringAssert.Contains(filter, "inbound and ip and udp");
        StringAssert.Contains(filter, "udp.SrcPort == 9999");
    }

    /// <summary>
    /// 错误码文案要能直接指导用户操作：1450 是安全软件拦截（最容易被误判成资源不足），
    /// 2 是残留服务，5 是权限不足；未知错误码也要带上原始码，不能只给一句空话。
    /// </summary>
    [TestMethod]
    [DataRow(1450, "安全软件")]
    [DataRow(2, "残留")]
    [DataRow(5, "管理员")]
    [DataRow(12345, "12345")]
    public void DescribeFailure_ReturnsActionableText(int errorCode, string expectedFragment)
        => StringAssert.Contains(
            WinDivertDriverLoader.DescribeFailure(errorCode),
            expectedFragment,
            $"错误码 {errorCode} 的提示缺少「{expectedFragment}」");

    /// <summary>
    /// 分片识别必须只命中真正的分片：漏判 MF 或分片偏移会按错误位置翻转字节，
    /// 把 DF 当成「分片」又会跳过所有正常报文。
    /// </summary>
    [TestMethod]
    public void IsIpv4Fragment_OnlyMatchesActuallyFragmentedPackets()
    {
        static bool Detect(ushort flagsAndOffset)
        {
            byte[] header = new byte[20];
            header[0] = 0x45;
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(6), flagsAndOffset);
            return UuProtocolDisguiser.IsIpv4Fragment(header);
        }

        Assert.IsFalse(Detect(0x0000), "普通报文不是分片");
        Assert.IsFalse(Detect(0x4000), "DF 置位、无偏移时不是分片");
        Assert.IsTrue(Detect(0x2000), "MF 置位说明后面还有分片");
        Assert.IsTrue(Detect(0x0001), "分片偏移非零说明是后续分片");
        Assert.IsTrue(Detect(0x2001), "MF + 偏移同样是分片");
        Assert.IsFalse(UuProtocolDisguiser.IsIpv4Fragment(new byte[4]), "报文短于 IP 头时按非分片处理，不能越界读取");
    }

    /// <summary>
    /// 拆分首包中途失败时只有尚未发出任何分段才允许补发完整原包；
    /// 已发出分段后再补发会让上游收到重复字节。
    /// </summary>
    [TestMethod]
    public void ShouldSendOriginalAfterFragmentFailure_OnlyWhenNoSegmentWasSent()
    {
        Assert.IsTrue(UuProtocolDisguiser.ShouldSendOriginalAfterFragmentFailure(0), "尚未发出分段时应补发原包兜底");
        Assert.IsFalse(UuProtocolDisguiser.ShouldSendOriginalAfterFragmentFailure(1), "已发出 1 段后不得再补发原包");
        Assert.IsFalse(UuProtocolDisguiser.ShouldSendOriginalAfterFragmentFailure(2), "已发出多段后不得再补发原包");
    }
}
