using System.Net;
using System.Net.Sockets;
using System.Text;
using AutoLoginNet.Configuration;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.SniFix;

namespace AutoLoginNet.Tests;

/// <summary>
/// SNI 修复核心层的测试：ClientHello 解析、TLS Record 分片、域名表与 hosts 生成、代理启停。
/// 全部用例使用合成的字节流，不依赖真实网络与真实证书。
/// </summary>
[TestClass]
public sealed class SniFixTests
{
    /// <summary>测试用固定 A 记录解析器：返回回环地址，避免真实 DNS 查询。</summary>
    private sealed class FixedDnsResolver : IDnsAResolver
    {
        public Task<IPAddress?> ResolveAsync(string host, CancellationToken cancellationToken = default)
            => Task.FromResult<IPAddress?>(IPAddress.Loopback);
    }

    /// <summary>测试用固定 A 记录解析器：总是返回指定地址，用来模拟「按域名解析出一个上游」。</summary>
    private sealed class StaticDnsResolver : IDnsAResolver
    {
        private readonly IPAddress _address;

        public StaticDnsResolver(IPAddress address) => _address = address;

        public Task<IPAddress?> ResolveAsync(string host, CancellationToken cancellationToken = default)
            => Task.FromResult<IPAddress?>(_address);
    }

    /// <summary>合成一条带（或不带）SNI 的 ClientHello TLS record。</summary>
    /// <param name="hostName">SNI 域名；传 null 表示扩展块里没有 server_name。</param>
    /// <param name="extraExtensionPayloadLength">server_name 之前再塞一个扩展，负载长度给定，用来验证跳过其它扩展。</param>
    /// <param name="nameOffsetInRecord">域名在整条 record 中的字节偏移（含 5 字节 record 头）。</param>
    private static byte[] BuildClientHello(string? hostName, int extraExtensionPayloadLength, out int nameOffsetInRecord)
    {
        var handshake = new List<byte>
        {
            0x01, 0x00, 0x00, 0x00, // handshake 类型与占位长度
            0x03, 0x03,             // version TLS 1.2
        };

        // 32 字节 random，故意填充有规律的内容
        for (int i = 0; i < 32; i++)
        {
            handshake.Add((byte)(0xA0 + (i % 16)));
        }

        handshake.Add(0x00);                         // session_id 长度 0
        handshake.Add(0x00); handshake.Add(0x02);    // cipher_suites 长度 2
        handshake.Add(0x13); handshake.Add(0x01);    // TLS_AES_128_GCM_SHA256
        handshake.Add(0x01); handshake.Add(0x00);    // compression_methods：长度 1，null

        var extensions = new List<byte>();
        if (extraExtensionPayloadLength > 0)
        {
            extensions.Add(0x00); extensions.Add(0x0A); // 扩展类型 0x000A（supported_groups）
            extensions.Add((byte)(extraExtensionPayloadLength >> 8));
            extensions.Add((byte)(extraExtensionPayloadLength & 0xFF));
            for (int i = 0; i < extraExtensionPayloadLength; i++)
            {
                extensions.Add(0x42);
            }
        }

        int handshakeNameOffset = -1;
        if (hostName is not null)
        {
            byte[] nameBytes = Encoding.ASCII.GetBytes(hostName);
            int listLength = 1 + 2 + nameBytes.Length;
            int extensionLength = 2 + listLength;

            extensions.Add(0x00); extensions.Add(0x00); // 扩展类型 0x0000（server_name）
            extensions.Add((byte)(extensionLength >> 8));
            extensions.Add((byte)(extensionLength & 0xFF));
            extensions.Add((byte)(listLength >> 8));
            extensions.Add((byte)(listLength & 0xFF));
            extensions.Add(0x00); // name_type = host_name
            extensions.Add((byte)(nameBytes.Length >> 8));
            extensions.Add((byte)(nameBytes.Length & 0xFF));

            // 扩展块前面还要写 2 字节总长度，偏移必须把它算进去
            handshakeNameOffset = handshake.Count + 2 + extensions.Count;
            extensions.AddRange(nameBytes);
        }

        // 扩展块总长度
        handshake.Add((byte)(extensions.Count >> 8));
        handshake.Add((byte)(extensions.Count & 0xFF));
        handshake.AddRange(extensions);

        // 回填 handshake 体长度（不含 4 字节 handshake 头）
        int bodyLength = handshake.Count - 4;
        handshake[1] = (byte)(bodyLength >> 16);
        handshake[2] = (byte)(bodyLength >> 8);
        handshake[3] = (byte)(bodyLength & 0xFF);

        byte[] record = new byte[5 + handshake.Count];
        record[0] = 0x16; // handshake
        record[1] = 0x03; // 版本沿用 record 版本
        record[2] = 0x01;
        record[3] = (byte)(handshake.Count >> 8);
        record[4] = (byte)(handshake.Count & 0xFF);
        handshake.CopyTo(record, 5);

        nameOffsetInRecord = handshakeNameOffset < 0 ? -1 : 5 + handshakeNameOffset;
        return record;
    }

    /// <summary>读取一条 record 的载荷长度。</summary>
    private static int PayloadLength(byte[] record, int offset = 0)
        => (record[offset + 3] << 8) | record[offset + 4];

    /// <summary>轮询等待条件成立，超时后断言失败。</summary>
    private static async Task WaitUntilAsync(Func<bool> condition, string message, int timeoutMs = 3000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(20);
        }

        Assert.Fail(message);
    }

    [TestMethod]
    [DataRow("www.example.com", 0)]
    [DataRow("win.uu.163.com", 7)]
    [DataRow("API.NRD.NIE.163.COM", 0)]
    public void TryParse_ValidClientHello_ReturnsHostNameLengthAndOffset(string host, int extraExtensionPayloadLength)
    {
        byte[] record = BuildClientHello(host, extraExtensionPayloadLength, out int nameOffsetInRecord);

        SniInfo? info = ClientHelloSni.TryParse(record.AsSpan(TlsRecordFragmenter.RecordHeaderLength));

        Assert.IsNotNull(info);
        Assert.AreEqual(host, info.HostName, "解析出的域名必须与报文逐字一致（含大小写）");
        Assert.AreEqual(Encoding.ASCII.GetByteCount(host), info.NameLength, "域名长度应等于报文字节数");

        // SniInfo 的偏移不含 record 头（5）与 handshake 头（4）
        Assert.AreEqual(
            nameOffsetInRecord - TlsRecordFragmenter.RecordHeaderLength - 4,
            info.NameOffsetInHandshake,
            "偏移必须指向报文里真实的域名首字节");
    }

    /// <summary>非法或缺失 SNI 的报文构造场景；每个场景对应一条独立的解析失败分支。</summary>
    public enum BadClientHello
    {
        /// <summary>扩展块里没有 server_name。</summary>
        NoServerName,

        /// <summary>record 被截断。</summary>
        Truncated,

        /// <summary>handshake 类型不是 ClientHello。</summary>
        NotClientHello,

        /// <summary>域名含非法字符。</summary>
        IllegalHostName,

        /// <summary>server_name 扩展体长度超出扩展块。</summary>
        ExtensionLengthBeyondBlock,
    }

    [TestMethod]
    [DataRow(BadClientHello.NoServerName)]
    [DataRow(BadClientHello.Truncated)]
    [DataRow(BadClientHello.NotClientHello)]
    [DataRow(BadClientHello.IllegalHostName)]
    [DataRow(BadClientHello.ExtensionLengthBeyondBlock)]
    public void TryParse_BrokenClientHello_ReturnsNull(BadClientHello scenario)
    {
        byte[] record = scenario switch
        {
            BadClientHello.NoServerName => BuildClientHello(null, 5, out _),
            BadClientHello.Truncated => BuildClientHello("www.example.com", 0, out _)[..^3],
            BadClientHello.NotClientHello => BreakHandshakeType(),
            BadClientHello.IllegalHostName => BuildClientHello("bad_host!.example.com", 0, out _),
            _ => BreakExtensionLength(),
        };

        Assert.IsNull(
            ClientHelloSni.TryParse(record.AsSpan(TlsRecordFragmenter.RecordHeaderLength)),
            $"场景 {scenario} 不应解析出 SNI");

        static byte[] BreakHandshakeType()
        {
            byte[] broken = BuildClientHello("www.example.com", 0, out _);
            broken[TlsRecordFragmenter.RecordHeaderLength] = 0x02; // handshake 类型改成 ServerHello
            return broken;
        }

        static byte[] BreakExtensionLength()
        {
            byte[] broken = BuildClientHello("www.example.com", 0, out int nameOffsetInRecord);

            // 长度字段在域名前面：extType(2) + extLen(2) + listLen(2) + nameType(1) + nameLen(2)
            int extensionLengthOffset = nameOffsetInRecord - 7;
            broken[extensionLengthOffset] = 0x7F;
            broken[extensionLengthOffset + 1] = 0xFF;
            return broken;
        }
    }

    [TestMethod]
    public void BuildHostsEntries_AllGroups_RedirectsEveryDomainToLoopback()
    {
        var options = new AppOptions();

        IReadOnlyList<AutoLoginNet.Hosts.HostsEntry> entries = SniFixTargets.BuildHostsEntries(options.SniFix, SniFixTargets.AllGroups);

        // 数量随配置里的域名表调整而变，这里断言的是「与域名表一致且没有重复」而非固定数字
        int expected = options.SniFix.GetDomains(SniFixTargets.AllGroups).Count;
        Assert.AreEqual(expected, entries.Count);
        Assert.AreEqual(expected, entries.Select(e => e.HostName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.IsTrue(entries.All(e => e.IpAddress == SniFixTargets.ListenAddress));
        Assert.IsTrue(entries.All(e => e.Comment.Contains("SNI 修复", StringComparison.Ordinal)));
        Assert.IsTrue(entries.Any(e => e.HostName == "api.nrd.nie.163.com"));
        Assert.IsTrue(entries.Any(e => e.HostName == "dns.qq.com"));
        Assert.IsTrue(entries.Any(e => e.HostName == "win.uu.163.com"));
        Assert.IsTrue(entries.Any(e => e.HostName == "baike.uu.163.com"));
    }

    [TestMethod]
    public void BuildHostsEntries_NoGroups_ReturnsEmpty()
    {
        Assert.AreEqual(0, SniFixTargets.BuildHostsEntries(new AppOptions().SniFix, Array.Empty<SniFixGroup>()).Count);
    }

    [TestMethod]
    public void BuildHostsEntries_CustomDomainTable_UsesConfiguredDomainsAndFallbackIp()
    {
        var options = new SniFixOptions
        {
            Groups = new Dictionary<string, SniFixGroupOptions>
            {
                [SniFixTargets.ToKey(SniFixGroup.UuRemote)] = new()
                {
                    Enabled = true,
                    Domains = new List<SniFixDomain> { new("custom.example.com", "10.0.0.9") },
                },
            },
        };

        IReadOnlyList<AutoLoginNet.Hosts.HostsEntry> entries = SniFixTargets.BuildHostsEntries(
            options,
            new[] { SniFixGroup.UuRemote });

        // hosts 里只出现配置的域名，并统一指向本机监听地址
        Assert.AreEqual(1, entries.Count);
        Assert.AreEqual("custom.example.com", entries[0].HostName);
        Assert.AreEqual(SniFixTargets.ListenAddress, entries[0].IpAddress);

        // 兜底地址取自配置，供分片代理解析失败时直连
        Assert.AreEqual("10.0.0.9", options.GetDomains(SniFixGroup.UuRemote)[0].FallbackIp);
    }

    [TestMethod]
    public async Task Proxy_StartAndStop_BindsLoopbackAndReportsPort()
    {
        var log = new RecordingLogService();
        var proxy = new SniFragmentProxy(
            new AppOptions().SniFix.GetDomains(SniFixGroup.UuRemote),
            log,
            SniFixTargets.ListenAddress,
            0,
            new FixedDnsResolver());

        try
        {
            await proxy.StartAsync();

            Assert.IsTrue(proxy.IsRunning);
            Assert.IsTrue(proxy.BoundPort > 0);

            await proxy.StopAsync();

            Assert.IsFalse(proxy.IsRunning);
            Assert.IsTrue(log.Contains("已启动", LogLevel.Info), "启动后应记录启动日志");
            Assert.IsTrue(log.Contains("已停止", LogLevel.Info), "停止后应记录停止日志");
        }
        finally
        {
            await proxy.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task Proxy_StartAsync_IsIdempotent()
    {
        var log = new RecordingLogService();
        var proxy = new SniFragmentProxy(
            new AppOptions().SniFix.GetDomains(SniFixGroup.TencentHttpDns),
            log,
            SniFixTargets.ListenAddress,
            0,
            new FixedDnsResolver());

        try
        {
            await proxy.StartAsync();
            int boundPort = proxy.BoundPort;

            await proxy.StartAsync();

            Assert.AreEqual(boundPort, proxy.BoundPort);
            Assert.IsTrue(proxy.IsRunning);
        }
        finally
        {
            await proxy.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task Proxy_NonTlsClient_CountsAsFailedConnection()
    {
        var log = new RecordingLogService();
        var proxy = new SniFragmentProxy(
            new AppOptions().SniFix.GetDomains(SniFixGroup.UuRemote),
            log,
            SniFixTargets.ListenAddress,
            0,
            new FixedDnsResolver());

        try
        {
            await proxy.StartAsync();

            using (var client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Parse(SniFixTargets.ListenAddress), proxy.BoundPort);
                NetworkStream stream = client.GetStream();
                byte[] garbage = "GET / HTTP/1.1\r\nHost: x\r\n\r\n"u8.ToArray();
                await stream.WriteAsync(garbage);
                await stream.FlushAsync();
            }

            await WaitUntilAsync(() => proxy.FailedConnections > 0, "非 TLS 连接应被计为失败连接");

            // 只发了一条连接：接受与失败各计 1 次，计数更大说明统计点被重复触发
            Assert.AreEqual(1L, proxy.AcceptedConnections, "一条连接只应计一次接受");
            Assert.AreEqual(1L, proxy.FailedConnections, "一条非 TLS 连接只应计一次失败");
        }
        finally
        {
            await proxy.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task Proxy_NoSniConnection_DoesNotReusePreviousConnectionsUpstream()
    {
        // 复现跨连接串线：第一条连接带 SNI、命中域名表，按域名解析出上游 127.0.0.9；
        // 第二条连接没有 SNI，且域名表里没有可用的兜底地址，因此没有默认上游。
        // 修复前第二条会复用第一条选中的 127.0.0.9，修复后必须直接按失败关闭。
        var log = new RecordingLogService();
        var proxy = new SniFragmentProxy(
            new[] { new SniFixDomain("leak.example.com", string.Empty) },
            log,
            SniFixTargets.ListenAddress,
            0,
            new StaticDnsResolver(IPAddress.Parse("127.0.0.9")));

        try
        {
            await proxy.StartAsync();

            using (var first = new TcpClient())
            {
                await first.ConnectAsync(IPAddress.Parse(SniFixTargets.ListenAddress), proxy.BoundPort);
                byte[] helloWithSni = BuildClientHello("leak.example.com", 0, out _);
                NetworkStream firstStream = first.GetStream();
                await firstStream.WriteAsync(helloWithSni);
                await firstStream.FlushAsync();

                // 第一条连接选定上游后一定会留下带该地址的日志：连接失败记警告，连接成功记分片调试日志。
                await WaitUntilAsync(
                    () => log.Contains("127.0.0.9"),
                    "第一条连接应先按域名选中上游 127.0.0.9",
                    timeoutMs: 5000);

                long failuresBefore = proxy.FailedConnections;

                using var second = new TcpClient();
                await second.ConnectAsync(IPAddress.Parse(SniFixTargets.ListenAddress), proxy.BoundPort);
                byte[] helloWithoutSni = BuildClientHello(null, 5, out _);
                NetworkStream secondStream = second.GetStream();
                await secondStream.WriteAsync(helloWithoutSni);
                await secondStream.FlushAsync();

                // 没有 SNI 又没有默认上游：这条连接只能按失败关闭处理
                await WaitUntilAsync(
                    () => proxy.FailedConnections > failuresBefore,
                    "无 SNI 且没有默认上游的连接应计为失败连接");

                // 无 SNI 的连接不得回退到上一条连接的上游：不应出现「连接上游 默认上游（地址）」这样的尝试
                Assert.IsFalse(
                    log.Contains("连接上游 默认上游（"),
                    "无 SNI 的连接使用了上一条连接的上游地址，跨连接串线仍然存在");
            }
        }
        finally
        {
            await proxy.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task Proxy_InvalidListenAddress_ThrowsArgumentException()
    {
        var log = new RecordingLogService();
        var proxy = new SniFragmentProxy(
            Array.Empty<SniFixDomain>(),
            log,
            "300.300.300.300",
            0,
            new FixedDnsResolver());

        try
        {
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => proxy.StartAsync());
            Assert.IsFalse(proxy.IsRunning);
        }
        finally
        {
            await proxy.DisposeAsync();
        }
    }

    [TestMethod]
    public void UdpAddressResolver_ConfiguredValues_AreApplied()
    {
        var resolver = new UdpAddressResolver(
            new[] { " 9.9.9.9 ", "9.9.9.9", "不是IP", "8.8.8.8" },
            timeoutMs: 1500,
            cacheSeconds: 0);

        CollectionAssert.AreEqual(
            new[] { IPAddress.Parse("9.9.9.9"), IPAddress.Parse("8.8.8.8") },
            resolver.Servers.ToArray());
        Assert.AreEqual(1500, resolver.TimeoutMs);
        Assert.AreEqual(0, resolver.CacheSeconds);
    }

    [TestMethod]
    public void Proxy_CustomDnsSettings_ArePassedToResolver()
    {
        var log = new RecordingLogService();
        var proxy = new SniFragmentProxy(
            Array.Empty<SniFixDomain>(),
            log,
            dnsServers: new[] { "1.1.1.1" },
            dnsTimeoutMs: 1234,
            dnsCacheSeconds: 60);

        var resolver = (UdpAddressResolver)proxy.Resolver;

        CollectionAssert.AreEqual(new[] { IPAddress.Parse("1.1.1.1") }, resolver.Servers.ToArray());
        Assert.AreEqual(1234, resolver.TimeoutMs);
        Assert.AreEqual(60, resolver.CacheSeconds);
    }

    [TestMethod]
    public void Proxy_DefaultCtor_KeepsLegacyResolverDefaults()
    {
        var log = new RecordingLogService();
        var proxy = new SniFragmentProxy(Array.Empty<SniFixDomain>(), log);

        var resolver = (UdpAddressResolver)proxy.Resolver;

        CollectionAssert.AreEqual(
            new[] { IPAddress.Parse("223.5.5.5"), IPAddress.Parse("114.114.114.114") },
            resolver.Servers.ToArray());
        Assert.AreEqual(2000, resolver.TimeoutMs, "默认构造行为不应随配置化改变");
        Assert.AreEqual(300, resolver.CacheSeconds);
    }

    /// <summary>用一段载荷合成一条 handshake record。</summary>
    private static byte[] BuildRecordFromPayload(byte[] payload)
    {
        byte[] record = new byte[TlsRecordFragmenter.RecordHeaderLength + payload.Length];
        record[0] = 0x16;
        record[1] = 0x03;
        record[2] = 0x01;
        record[3] = (byte)(payload.Length >> 8);
        record[4] = (byte)(payload.Length & 0xFF);
        payload.CopyTo(record, TlsRecordFragmenter.RecordHeaderLength);
        return record;
    }

    /// <summary>起一个只回发固定字节的本地服务端，返回连上的客户端。</summary>
    /// <param name="responseBytes">服务端写回的字节。</param>
    /// <param name="holdMilliseconds">写完后保持连接的时间；验证读超时需要大于被测超时。</param>
    private static async Task<TcpClient> ConnectToScriptedServerAsync(byte[] responseBytes, int holdMilliseconds = 500)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        _ = Task.Run(async () =>
        {
            try
            {
                using TcpClient server = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                NetworkStream stream = server.GetStream();
                await stream.WriteAsync(responseBytes).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
                await Task.Delay(holdMilliseconds).ConfigureAwait(false);
            }
            catch
            {
                // 测试辅助线程，异常无需上报
            }
            finally
            {
                listener.Stop();
            }
        });

        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port).ConfigureAwait(false);
        return client;
    }

    [TestMethod]
    public async Task Reader_SingleRecord_ReturnsCompleteHandshakeWithSni()
    {
        byte[] record = BuildClientHello("win.uu.163.com", 0, out _);
        using TcpClient client = await ConnectToScriptedServerAsync(record);

        ClientHelloReadResult result = await TlsClientHelloReader.ReadAsync(client, CancellationToken.None);

        Assert.AreEqual(ClientHelloReadStatus.Ok, result.Status);
        Assert.AreEqual(1, result.RecordCount);
        Assert.IsTrue(result.IsHandshakeComplete);
        Assert.AreEqual(0, result.ExtraByteCount);
        Assert.IsNotNull(result.Sni);
        Assert.AreEqual("win.uu.163.com", result.Sni!.HostName);
        CollectionAssert.AreEqual(record, result.RawBytes);
    }

    [TestMethod]
    public async Task Reader_ClientHelloSplitAcrossRecords_StillFindsSni()
    {
        // 客户端把 ClientHello 拆成两条 record：只看第一条会解析不到 SNI
        byte[] record = BuildClientHello("win.uu.163.com", 9, out _);
        int payloadLength = PayloadLength(record);
        byte[] payload = record.AsSpan(TlsRecordFragmenter.RecordHeaderLength, payloadLength).ToArray();
        int firstPart = payloadLength / 3;

        byte[] first = BuildRecordFromPayload(payload.AsSpan(0, firstPart).ToArray());
        byte[] second = BuildRecordFromPayload(payload.AsSpan(firstPart).ToArray());
        byte[] wire = new byte[first.Length + second.Length];
        first.CopyTo(wire, 0);
        second.CopyTo(wire, first.Length);

        using TcpClient client = await ConnectToScriptedServerAsync(wire);
        ClientHelloReadResult result = await TlsClientHelloReader.ReadAsync(client, CancellationToken.None);

        Assert.AreEqual(ClientHelloReadStatus.Ok, result.Status);
        Assert.AreEqual(2, result.RecordCount);
        Assert.IsTrue(result.IsHandshakeComplete);
        Assert.AreEqual(0, result.ExtraByteCount);
        Assert.IsNotNull(result.Sni);
        Assert.AreEqual("win.uu.163.com", result.Sni!.HostName);

        // 重组后的 handshake 数据应与原始 handshake 完全一致，且能正常分片
        byte[] fragmented = TlsRecordFragmenter.TryFragmentHandshake(
            result.RecordVersionMajor,
            result.RecordVersionMinor,
            result.HandshakePayload)!;
        Assert.IsNotNull(fragmented);
        Assert.AreEqual(
            record.Length - TlsRecordFragmenter.RecordHeaderLength + 2 * TlsRecordFragmenter.RecordHeaderLength,
            fragmented.Length);
    }

    [TestMethod]
    public async Task Reader_NonTlsPayload_ReportsNotTlsHandshake()
    {
        byte[] garbage = "GET / HTTP/1.1\r\nHost: x\r\n\r\n"u8.ToArray();
        using TcpClient client = await ConnectToScriptedServerAsync(garbage);

        ClientHelloReadResult result = await TlsClientHelloReader.ReadAsync(client, CancellationToken.None);

        Assert.AreEqual(ClientHelloReadStatus.NotTlsHandshake, result.Status);
        Assert.IsNull(result.Sni);
    }

    [TestMethod]
    public async Task Reader_ClientSendsNothing_ReportsTimeout()
    {
        // 连上后一个字节都不发：不能无限等待，否则会永久占用代理连接槽位
        using TcpClient client = await ConnectToScriptedServerAsync(Array.Empty<byte>());

        ClientHelloReadResult result = await TlsClientHelloReader.ReadAsync(
            client,
            CancellationToken.None,
            TimeSpan.FromMilliseconds(200));

        Assert.AreEqual(ClientHelloReadStatus.Timeout, result.Status);
        Assert.AreEqual(0, result.RecordCount);
        Assert.IsNull(result.Sni);
    }

    [TestMethod]
    public async Task Reader_PartialSecondRecord_DoesNotHang()
    {
        // 第一条 record 完整、第二条只发半个包头就停住：后续 record 的读取同样必须有时间上限，
        // 否则客户端只要发一次合法首包再停住，就能永久占住一个连接槽位。
        byte[] record = BuildClientHello("win.uu.163.com", 9, out _);
        int payloadLength = PayloadLength(record);
        byte[] payload = record.AsSpan(TlsRecordFragmenter.RecordHeaderLength, payloadLength).ToArray();
        int firstPart = payloadLength / 3;

        byte[] first = BuildRecordFromPayload(payload.AsSpan(0, firstPart).ToArray());
        byte[] wire = new byte[first.Length + 3];
        first.CopyTo(wire, 0);
        wire[first.Length] = 0x16;
        wire[first.Length + 1] = 0x03;
        wire[first.Length + 2] = 0x03;

        // 服务端保持连接足够久，确保先触发的是读取超时而不是对端关闭
        using TcpClient client = await ConnectToScriptedServerAsync(wire, holdMilliseconds: 5000);

        Task<ClientHelloReadResult> read = TlsClientHelloReader.ReadAsync(client, CancellationToken.None);
        Task finished = await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(10)));

        Assert.AreSame(read, finished, "后续 record 只发半个包头时不能无限等待");
        ClientHelloReadResult result = await read;
        Assert.AreEqual(ClientHelloReadStatus.Ok, result.Status, "已有完整首条 record 时按现有数据继续");
        Assert.AreEqual(1, result.RecordCount);
        CollectionAssert.AreEqual(wire, result.RawBytes, "第二条 record 已读的半个包头不能丢");
        Assert.AreEqual(3, result.ExtraByteCount, "未完整尾部应计入额外字节，禁止再走分片重写");
        Assert.IsFalse(SniFragmentProxy.ShouldFragment(isRegisteredTarget: true, result));
    }

    [TestMethod]
    public async Task Reader_SecondRecordPayloadTimeout_KeepsReadHeaderAndPartialPayload()
    {
        byte[] record = BuildClientHello("win.uu.163.com", 9, out _);
        int payloadLength = PayloadLength(record);
        byte[] payload = record.AsSpan(TlsRecordFragmenter.RecordHeaderLength, payloadLength).ToArray();
        int firstPart = payloadLength / 3;

        byte[] first = BuildRecordFromPayload(payload.AsSpan(0, firstPart).ToArray());
        byte[] second = BuildRecordFromPayload(payload.AsSpan(firstPart).ToArray());
        const int partialPayloadBytes = 4;
        byte[] wire = new byte[first.Length + TlsRecordFragmenter.RecordHeaderLength + partialPayloadBytes];
        first.CopyTo(wire, 0);
        Array.Copy(second, 0, wire, first.Length, TlsRecordFragmenter.RecordHeaderLength);
        Array.Copy(
            second,
            TlsRecordFragmenter.RecordHeaderLength,
            wire,
            first.Length + TlsRecordFragmenter.RecordHeaderLength,
            partialPayloadBytes);

        // 服务端保持连接，确保先触发后续 record 的读取超时而不是对端关闭；超时前已收到的头与部分载荷都必须保留。
        using TcpClient client = await ConnectToScriptedServerAsync(wire, holdMilliseconds: 5000);

        Task<ClientHelloReadResult> read = TlsClientHelloReader.ReadAsync(client, CancellationToken.None);
        Task finished = await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(10)));

        Assert.AreSame(read, finished, "后续 record 载荷只发一部分时不能无限等待");
        ClientHelloReadResult result = await read;
        Assert.AreEqual(ClientHelloReadStatus.Ok, result.Status);
        Assert.AreEqual(1, result.RecordCount, "未读完的第二条 record 不应计入完整记录数");
        CollectionAssert.AreEqual(wire, result.RawBytes, "第二条 record 的完整包头与已读载荷不能丢");
        Assert.AreEqual(
            TlsRecordFragmenter.RecordHeaderLength + partialPayloadBytes,
            result.ExtraByteCount,
            "未完整第二条 record 的头和载荷尾部都要计入额外字节");
        Assert.IsFalse(SniFragmentProxy.ShouldFragment(isRegisteredTarget: true, result));
    }

    [TestMethod]
    public async Task Reader_SecondRecordClosedMidPayload_KeepsReadBytes()
    {
        byte[] record = BuildClientHello("win.uu.163.com", 9, out _);
        int payloadLength = PayloadLength(record);
        byte[] payload = record.AsSpan(TlsRecordFragmenter.RecordHeaderLength, payloadLength).ToArray();
        int firstPart = payloadLength / 3;

        byte[] first = BuildRecordFromPayload(payload.AsSpan(0, firstPart).ToArray());
        byte[] second = BuildRecordFromPayload(payload.AsSpan(firstPart).ToArray());
        const int partialPayloadBytes = 3;
        byte[] wire = new byte[first.Length + TlsRecordFragmenter.RecordHeaderLength + partialPayloadBytes];
        first.CopyTo(wire, 0);
        Array.Copy(second, 0, wire, first.Length, TlsRecordFragmenter.RecordHeaderLength);
        Array.Copy(
            second,
            TlsRecordFragmenter.RecordHeaderLength,
            wire,
            first.Length + TlsRecordFragmenter.RecordHeaderLength,
            partialPayloadBytes);

        // 对端在第二条 record 载荷中途断开：此前读到的包头与部分载荷仍必须原样交给代理转发。
        using TcpClient client = await ConnectToScriptedServerAsync(wire, holdMilliseconds: 100);

        ClientHelloReadResult result = await TlsClientHelloReader.ReadAsync(client, CancellationToken.None);

        Assert.AreEqual(ClientHelloReadStatus.Ok, result.Status);
        Assert.AreEqual(1, result.RecordCount);
        CollectionAssert.AreEqual(wire, result.RawBytes, "断开前读到的第二条 record 头与部分载荷不能丢");
        Assert.AreEqual(
            TlsRecordFragmenter.RecordHeaderLength + partialPayloadBytes,
            result.ExtraByteCount);
        Assert.IsFalse(SniFragmentProxy.ShouldFragment(isRegisteredTarget: true, result));
    }

    [TestMethod]
    public void ShouldFragment_OnlyForRegisteredTargetWithCompleteHandshake()
    {
        ClientHelloReadResult complete = new(
            ClientHelloReadStatus.Ok, 0x16, Array.Empty<byte>(), Array.Empty<byte>(), null,
            RecordVersionMajor: 3, RecordVersionMinor: 3, IsHandshakeComplete: true, RecordCount: 1, ExtraByteCount: 0);

        ClientHelloReadResult incomplete = complete with { IsHandshakeComplete = false };
        ClientHelloReadResult withExtra = complete with { ExtraByteCount = 4 };

        Assert.IsTrue(SniFragmentProxy.ShouldFragment(isRegisteredTarget: true, complete));
        Assert.IsFalse(SniFragmentProxy.ShouldFragment(isRegisteredTarget: false, complete), "未登记域名必须原样透传");
        Assert.IsFalse(SniFragmentProxy.ShouldFragment(isRegisteredTarget: true, incomplete));
        Assert.IsFalse(SniFragmentProxy.ShouldFragment(isRegisteredTarget: true, withExtra));
    }
}
