using System.Buffers.Binary;
using System.Runtime.InteropServices;
using AutoLoginNet.Diagnostics;

namespace AutoLoginNet.SniFix;

/// <summary>UU 私有协议的伪装参数。</summary>
public sealed record UuDisguiseOptions
{
    /// <summary>TCP 首包拆分粒度（字节）。实测 10 字节能绕过内容匹配，100 字节不能。</summary>
    public int TcpChunkSize { get; init; } = 10;

    /// <summary>每个 TCP 分段之间的等待（毫秒）。留空会让系统把几段合并成一个 TCP 段，失去拆分意义。</summary>
    public int TcpChunkDelayMs { get; init; } = 15;

    /// <summary>UU 节点探测使用的 UDP 目标端口。</summary>
    public int UdpProbePort { get; init; } = 9999;

    /// <summary>需要拆分的 TCP 目标端口（UU 私有协议）。</summary>
    public IReadOnlyList<int> TcpPorts { get; init; } = new[] { 8764, 8080 };

    /// <summary>
    /// 这些 IP 的 443 端口跑的是 UU 私有协议而不是 TLS，同样需要拆分。
    /// 服务器地址可能变化，长期运行应改为按「首包不是 TLS 握手」判断。
    /// </summary>
    public IReadOnlyList<string> HostIps { get; init; } = new[]
    {
        "42.186.111.140",
        "42.186.111.111",
        "42.186.78.193",
        "42.186.225.91",
        "42.186.118.60",
        "59.111.44.23",
    };
}

/// <summary>
/// UU 私有协议与节点探测的协议伪装层。
/// <para>
/// 解决 TLS 分片够不着的两类封锁：
/// </para>
/// <list type="number">
/// <item>
/// TCP 私有协议（8764/8080/部分 443）：按报文内容匹配后注入 RST。对策是把每个连接的
/// 首包拆成多个小段依次发出——与 TLS 不同，这里的分段不会被 DPI 重组。
/// </item>
/// <item>
/// UDP 节点探测（9999）：按报文前 6 字节特征静默丢弃。对策是翻转 payload 末字节，
/// 但绝不改变报文长度：长度一变，系统的 UDP 连接跟踪就失效，回包会被上游防火墙驱动
/// 当作无主包丢弃（表现为抓包能看到回包、应用层收不到）。服务端是 echo 服务，入站再翻回来即可。
/// </item>
/// </list>
/// <para>
/// 依赖 WinDivert 驱动，需要管理员权限；安全软件可能拦截驱动加载，此时由
/// <see cref="WinDivertDriverLoader"/> 给出可操作的说明。
/// </para>
/// </summary>
public sealed class UuProtocolDisguiser : IAsyncDisposable
{
    private const string LogCategory = "SNI修复";
    private const int AddressSize = WinDivertNative.AddressSize;

    /// <summary>UDP payload 末字节的翻转掩码。</summary>
    private const byte UdpFlipMask = 0xFF;

    /// <summary>
    /// 允许拆分的首包上限；超过则原样转发。实测 UU 私有协议首包约 110 字节，
    /// 超长首包不可能是需要拆分的握手，而按 10B/段拆 256B 已要阻塞约 375ms。
    /// </summary>
    private const int MaxFragmentedPayloadBytes = 256;

    /// <summary>
    /// 单个首包允许的分段阻塞上限（毫秒）。分段只能同步睡眠：出站循环是唯一的拦截线程，
    /// 睡眠期间整机报文停止转发，所以总等待必须卡在数百毫秒内，超出就原样转发。
    /// </summary>
    private const int MaxFragmentDelayMs = 400;

    /// <summary>连接表清理间隔：只用于判断「是否首包」，陈旧项可以安全丢弃。</summary>
    private static readonly TimeSpan SeenConnectionRetention = TimeSpan.FromMinutes(2);

    private readonly ILogService _log;
    private readonly UuDisguiseOptions _options;
    private readonly string _outFilter;
    private readonly string _inFilter;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private IntPtr _outHandle = IntPtr.Zero;
    private IntPtr _inHandle = IntPtr.Zero;
    private CancellationTokenSource? _cts;
    private Thread? _outThread;
    private Thread? _inThread;
    private volatile bool _running;

    private long _tcpFragmented;
    private long _udpOut;
    private long _udpIn;
    private long _sendFailures;

    public UuProtocolDisguiser(ILogService log, UuDisguiseOptions? options = null)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _options = options ?? new UuDisguiseOptions();
        _outFilter = BuildOutboundFilter(_options);
        _inFilter = BuildInboundFilter(_options);
    }

    /// <summary>是否正在拦截。</summary>
    public bool IsRunning => _running;

    /// <summary>已做首包拆分的 TCP 连接数。</summary>
    public long TcpFragmentedConnections => Interlocked.Read(ref _tcpFragmented);

    /// <summary>已伪装的 UDP 探测包数量。</summary>
    public long UdpProbesOut => Interlocked.Read(ref _udpOut);

    /// <summary>已还原的 UDP 回包数量。</summary>
    public long UdpRepliesIn => Interlocked.Read(ref _udpIn);

    /// <summary>启动失败的原因（成功时为 null）。</summary>
    public string? LastError { get; private set; }

    /// <summary>开始拦截。重复调用安全。</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_running)
            {
                return;
            }

            LastError = null;
            IntPtr outHandle = OpenHandle(_outFilter, "出站");
            IntPtr inHandle = IntPtr.Zero;

            try
            {
                inHandle = OpenHandle(_inFilter, "入站");
            }
            catch
            {
                if (outHandle != IntPtr.Zero)
                {
                    WinDivertNative.WinDivertClose(outHandle);
                }

                throw;
            }

            _outHandle = outHandle;
            _inHandle = inHandle;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            // 线程真正执行时才读 _cts 会与 StopAsync 置空/释放竞争：先把 token 取成局部变量
            CancellationToken token = _cts.Token;
            _running = true;

            _outThread = new Thread(() => RunOutboundLoop(token))
            {
                IsBackground = true,
                Name = "UuDisguise-Out",
            };
            _inThread = new Thread(() => RunInboundLoop(token))
            {
                IsBackground = true,
                Name = "UuDisguise-In",
            };
            _outThread.Start();
            _inThread.Start();

            _log.Info(
                $"UU 协议伪装已启动（TCP 首包拆分 {_options.TcpChunkSize}B/段，UDP {_options.UdpProbePort} 端口末字节翻转）",
                LogCategory);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>停止拦截并卸载驱动。</summary>
    public async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            bool hasRuntime = _running || _cts is not null || _outThread is not null || _inThread is not null
                || _outHandle != IntPtr.Zero || _inHandle != IntPtr.Zero;
            if (!hasRuntime)
            {
                return;
            }

            _running = false;

            try
            {
                _cts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 已经释放过，忽略
            }

            // 关闭句柄会让阻塞中的 WinDivertRecv 返回失败，线程随之退出。
            // 最后一个句柄关闭时驱动服务会被自动卸载。
            CloseOutHandle();
            CloseInHandle();

            Thread? outThread = _outThread;
            Thread? inThread = _inThread;
            _outThread = null;
            _inThread = null;

            outThread?.Join(TimeSpan.FromSeconds(2));
            inThread?.Join(TimeSpan.FromSeconds(2));

            _cts?.Dispose();
            _cts = null;

            _log.Info("UU 协议伪装已停止", LogCategory);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    /// <summary>构造出站 filter。内部可见以便单元测试直接断言生成的表达式。</summary>
    internal static string BuildOutboundFilter(UuDisguiseOptions options)
    {
        var tcpParts = new List<string>();
        foreach (int port in options.TcpPorts)
        {
            tcpParts.Add($"tcp.DstPort == {port}");
        }

        if (options.HostIps.Count > 0)
        {
            string ipPart = string.Join(" or ", options.HostIps.Select(ip => $"ip.DstAddr == {ip}"));
            tcpParts.Add($"(tcp.DstPort == 443 and ({ipPart}))");
        }

        string tcpFilter = $"tcp and tcp.PayloadLength > 0 and ({string.Join(" or ", tcpParts)})";
        string udpFilter = $"udp and udp.DstPort == {options.UdpProbePort} and udp.PayloadLength > 0";
        return $"outbound and ip and (({tcpFilter}) or ({udpFilter}))";
    }

    /// <summary>
    /// 构造入站 filter。必须限定 <c>ip</c>：报文改写全部按 IPv4 头偏移计算，
    /// WinDivert 的 <c>udp</c> 谓词同时匹配 IPv4 与 IPv6，不加限定会把 IPv6 包也截进来写坏。
    /// </summary>
    internal static string BuildInboundFilter(UuDisguiseOptions options)
        => $"inbound and ip and udp and udp.SrcPort == {options.UdpProbePort}";

    /// <summary>打开句柄；失败时尝试清理残留服务并重试一次，仍失败则抛出带说明的异常。</summary>
    private IntPtr OpenHandle(string filter, string direction)
    {
        IntPtr handle = WinDivertNative.WinDivertOpen(filter, WinDivertNative.LayerNetwork, 0, 0);
        if (handle != IntPtr.Zero && handle != WinDivertNative.InvalidHandle)
        {
            return handle;
        }

        int error = Marshal.GetLastWin32Error();

        // 残留服务（服务存在但驱动文件已丢失）会导致 FILE_NOT_FOUND，清理后重试
        if (error == 2 && WinDivertDriverLoader.TryCleanupStaleService(_log))
        {
            handle = WinDivertNative.WinDivertOpen(filter, WinDivertNative.LayerNetwork, 0, 0);
            if (handle != IntPtr.Zero && handle != WinDivertNative.InvalidHandle)
            {
                return handle;
            }

            error = Marshal.GetLastWin32Error();
        }

        string message = $"{direction}拦截启动失败：{WinDivertDriverLoader.DescribeFailure(error)}";
        LastError = message;
        _log.Error(message, LogCategory);
        throw new InvalidOperationException(message);
    }

    private void CloseOutHandle() => CloseHandleCore(ref _outHandle);

    private void CloseInHandle() => CloseHandleCore(ref _inHandle);

    private void CloseHandleCore(ref IntPtr handle)
    {
        // 置零与关闭必须原子：循环线程与 StopAsync 可能同时走到这里，
        // 重复 WinDivertClose 同一个句柄会破坏驱动内部引用计数。
        IntPtr current = Interlocked.Exchange(ref handle, IntPtr.Zero);
        if (current == IntPtr.Zero)
        {
            return;
        }

        try
        {
            WinDivertNative.WinDivertClose(current);
        }
        catch
        {
            // 关闭失败不影响退出流程
        }
    }

    /// <summary>出站循环：TCP 首包拆分、UDP 探测包翻转末字节。</summary>
    private void RunOutboundLoop(CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[65535];
        IntPtr address = Marshal.AllocHGlobal(AddressSize);
        var seenConnections = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        DateTimeOffset lastPrune = DateTimeOffset.Now;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (!WinDivertNative.WinDivertRecv(_outHandle, buffer, (uint)buffer.Length, out uint length, address))
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        _log.Warn($"出站报文接收失败（Win32 错误 {Marshal.GetLastWin32Error()}），出站循环退出", LogCategory);
                    }

                    break;
                }

                int total = (int)length;
                if (total < 20)
                {
                    Send(_outHandle, buffer, (uint)total, address);
                    continue;
                }

                // filter 已限定 ip，这里再按版本兜一层：非 IPv4 包原样放行，绝不能按 IPv4 偏移改写
                if ((buffer[0] >> 4) != 4)
                {
                    Send(_outHandle, buffer, (uint)total, address);
                    continue;
                }

                int ipHeaderLength = (buffer[0] & 0x0F) * 4;
                byte protocol = buffer[9];

                if (protocol == 17)
                {
                    HandleOutboundUdp(buffer, total, ipHeaderLength, address);
                    continue;
                }

                if (protocol == 6)
                {
                    DateTimeOffset now = DateTimeOffset.Now;

                    // 连接表只用于判断「是否首包」，不参与转发；定期清掉陈旧项，
                    // 否则长跑进程里每个新连接的键都会永久留下，内存单调增长。
                    if (now - lastPrune > SeenConnectionRetention)
                    {
                        PruneSeenConnections(seenConnections, now - SeenConnectionRetention);
                        lastPrune = now;
                    }

                    HandleOutboundTcp(buffer, total, ipHeaderLength, address, seenConnections, now);
                    continue;
                }

                Send(_outHandle, buffer, (uint)total, address);
            }
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                _log.Warn($"UU 协议伪装的出站循环异常退出：{ex.Message}", LogCategory);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(address);
            HandleLoopExit("出站");
        }
    }

    /// <summary>UDP 探测包：只翻末字节，长度不变。</summary>
    private void HandleOutboundUdp(byte[] packet, int total, int ipHeaderLength, IntPtr address)
    {
        // 分片报文的 UDP 头只存在于首个分片，按整包偏移会翻到错误字节，还原时也对不上：
        // 原样转发，且不计入伪装统计。
        if (IsIpv4Fragment(packet))
        {
            Send(_outHandle, packet, (uint)total, address);
            return;
        }

        int udpOffset = ipHeaderLength;
        int payloadOffset = udpOffset + 8;
        int payloadLength = total - payloadOffset;
        if (payloadLength < 1)
        {
            Send(_outHandle, packet, (uint)total, address);
            return;
        }

        byte[] disguised = new byte[total];
        Array.Copy(packet, disguised, total);
        disguised[payloadOffset + payloadLength - 1] ^= UdpFlipMask;

        Send(_outHandle, disguised, (uint)disguised.Length, address);
        Interlocked.Increment(ref _udpOut);
    }

    /// <summary>
    /// 判定 IPv4 分片：MF 置位或分片偏移非零。掩码必须排除 DF 位，否则未分片的常规报文会被误判。
    /// </summary>
    internal static bool IsIpv4Fragment(ReadOnlySpan<byte> packet)
        => packet.Length >= 8
            && (BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(6, 2)) & 0x3FFF) != 0;

    /// <summary>清掉超过保留时长的连接键：它们只用于首包判断，丢掉不影响协议伪装。</summary>
    private static void PruneSeenConnections(Dictionary<string, DateTimeOffset> seen, DateTimeOffset cutoff)
    {
        List<string>? stale = null;
        foreach (KeyValuePair<string, DateTimeOffset> pair in seen)
        {
            if (pair.Value < cutoff)
            {
                (stale ??= new List<string>()).Add(pair.Key);
            }
        }

        if (stale is null)
        {
            return;
        }

        foreach (string key in stale)
        {
            seen.Remove(key);
        }
    }

    /// <summary>TCP 首包拆成多段；同一连接的后续数据原样转发。</summary>
    private void HandleOutboundTcp(
        byte[] packet,
        int total,
        int ipHeaderLength,
        IntPtr address,
        Dictionary<string, DateTimeOffset> seenConnections,
        DateTimeOffset now)
    {
        int tcpOffset = ipHeaderLength;
        if (total < tcpOffset + 20)
        {
            Send(_outHandle, packet, (uint)total, address);
            return;
        }

        int payloadLength = total - tcpOffset - (((packet[tcpOffset + 12] >> 4) & 0x0F) * 4);
        if (payloadLength <= 0)
        {
            Send(_outHandle, packet, (uint)total, address);
            return;
        }

        int sourcePort = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(tcpOffset));
        int destinationPort = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(tcpOffset + 2));
        uint destinationIp = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(16));
        string key = $"{sourcePort}-{destinationIp}-{destinationPort}";

        if (seenConnections.ContainsKey(key))
        {
            Send(_outHandle, packet, (uint)total, address);
            return;
        }

        int chunkSize = Math.Max(1, _options.TcpChunkSize);
        int delayMs = Math.Max(0, _options.TcpChunkDelayMs);
        int segments = (payloadLength + chunkSize - 1) / chunkSize;

        // 分段之间要按协议节奏 sleep，而这条出站循环必须持续转发报文：单个首包最多阻塞 MaxFragmentDelayMs。
        // 超长首包、或分段配得过细导致总等待过长时，原样转发，宁可放弃伪装也不丢转发。
        if (payloadLength > MaxFragmentedPayloadBytes || (segments - 1L) * delayMs > MaxFragmentDelayMs)
        {
            seenConnections[key] = now;
            Send(_outHandle, packet, (uint)total, address);
            return;
        }

        seenConnections[key] = now;

        uint sequence = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(tcpOffset + 4));
        int payloadOffset = total - payloadLength;
        int sentSegments = 0;

        try
        {
            for (int offset = 0; offset < payloadLength; offset += chunkSize)
            {
                int chunkLength = Math.Min(chunkSize, payloadLength - offset);
                byte[] fragment = new byte[payloadOffset + chunkLength];
                Array.Copy(packet, fragment, payloadOffset);
                Array.Copy(packet, payloadOffset + offset, fragment, payloadOffset, chunkLength);

                // IP 总长度
                BinaryPrimitives.WriteUInt16BigEndian(fragment.AsSpan(2), (ushort)fragment.Length);
                // TCP 序号前移
                BinaryPrimitives.WriteUInt32BigEndian(fragment.AsSpan(tcpOffset + 4), sequence + (uint)offset);

                Send(_outHandle, fragment, (uint)fragment.Length, address);
                sentSegments++;

                if (delayMs > 0 && offset + chunkLength < payloadLength)
                {
                    Thread.Sleep(delayMs);
                }
            }

            Interlocked.Increment(ref _tcpFragmented);
        }
        catch (Exception ex)
        {
            if (ShouldSendOriginalAfterFragmentFailure(sentSegments))
            {
                _log.Warn($"拆分 TCP 首包失败，补发原包：{ex.Message}", LogCategory);
                Send(_outHandle, packet, (uint)total, address);
            }
            else
            {
                _log.Warn($"拆分 TCP 首包失败，已发出 {sentSegments} 段，不再补发原包：{ex.Message}", LogCategory);
            }
        }
    }

    /// <summary>
    /// 拆分首包中途抛异常时是否补发完整原包：只有尚未成功发出任何分段时才允许兜底；
    /// 已经发出至少一段时再补发原包会让上游收到重复字节。
    /// </summary>
    /// <param name="sentSegments">异常发生前已成功发出的分段数。</param>
    /// <returns>未发出任何分段时为 true。</returns>
    internal static bool ShouldSendOriginalAfterFragmentFailure(int sentSegments)
        => sentSegments == 0;

    /// <summary>入站循环：把出站翻转的末字节翻回来。</summary>
    private void RunInboundLoop(CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[65535];
        IntPtr address = Marshal.AllocHGlobal(AddressSize);

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (!WinDivertNative.WinDivertRecv(_inHandle, buffer, (uint)buffer.Length, out uint length, address))
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        _log.Warn($"入站报文接收失败（Win32 错误 {Marshal.GetLastWin32Error()}），入站循环退出", LogCategory);
                    }

                    break;
                }

                int total = (int)length;

                // 非 IPv4：原样放行，不做末字节还原（避免按 IPv4 偏移写坏 IPv6 包）
                if (total > 0 && (buffer[0] >> 4) != 4)
                {
                    Send(_inHandle, buffer, (uint)total, address);
                    continue;
                }

                // 分片回包没有完整 UDP 头，偏移不可信：原样放行，不计入统计
                if (IsIpv4Fragment(buffer))
                {
                    Send(_inHandle, buffer, (uint)total, address);
                    continue;
                }

                int ipHeaderLength = total > 0 ? (buffer[0] & 0x0F) * 4 : 0;
                int payloadOffset = ipHeaderLength + 8;
                int payloadLength = total - payloadOffset;
                if (payloadLength < 1)
                {
                    Send(_inHandle, buffer, (uint)total, address);
                    continue;
                }

                byte[] restored = new byte[total];
                Array.Copy(buffer, restored, total);
                restored[payloadOffset + payloadLength - 1] ^= UdpFlipMask;

                Send(_inHandle, restored, (uint)restored.Length, address);
                Interlocked.Increment(ref _udpIn);
            }
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                _log.Warn($"UU 协议伪装的入站循环异常退出：{ex.Message}", LogCategory);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(address);
            HandleLoopExit("入站");
        }
    }

    /// <summary>
    /// 拦截循环退出后的收尾：非用户主动停止时说明拦截已经失效，必须复位状态并关闭句柄。
    /// <para>
    /// 否则进程还活着、界面仍显示「运行中」，实际已经没有报文被拦截或改写，用户只会看到「网络又不行了」。
    /// </para>
    /// </summary>
    private void HandleLoopExit(string direction)
    {
        bool cancelled;
        try
        {
            cancelled = _cts?.IsCancellationRequested ?? true;
        }
        catch (ObjectDisposedException)
        {
            cancelled = true;
        }

        if (cancelled || !_running)
        {
            return;
        }

        _running = false;
        _log.Error(
            $"UU 协议伪装{direction}循环意外退出，拦截已停止；请关闭后重新开启。若反复出现，请检查安全软件是否拦截了 WinDivert 驱动",
            LogCategory);

        // 关掉两个句柄让另一个循环也退出，避免只剩半条拦截链继续跑
        CloseOutHandle();
        CloseInHandle();
    }

    /// <summary>注入报文，并按协议类型标记需要重算的校验和。</summary>
    private void Send(IntPtr handle, byte[] packet, uint length, IntPtr address)
    {
        if (handle == IntPtr.Zero || packet.Length == 0)
        {
            return;
        }

        WinDivertNative.Address packetAddress = WinDivertNative.Address.Read(address);
        packetAddress.Flags |= WinDivertNative.Address.FlagIpChecksum;

        if (packet.Length > 9)
        {
            switch (packet[9])
            {
                case 6:
                    packetAddress.Flags |= WinDivertNative.Address.FlagTcpChecksum;
                    break;
                case 17:
                    packetAddress.Flags |= WinDivertNative.Address.FlagUdpChecksum;
                    break;
            }
        }

        packetAddress.Write(address);

        if (!WinDivertNative.WinDivertSend(handle, packet, length, out _, address))
        {
            // 句柄关闭时注入必然失败，属于正常退出路径；其余失败要能看见，
            // 否则「驱动被拦、报文全部注入失败」看起来会和「没有流量」一模一样。
            long failures = Interlocked.Increment(ref _sendFailures);
            if (failures <= 3 || failures % 1000 == 0)
            {
                _log.Warn(
                    $"注入报文失败（累计 {failures} 次，Win32 错误 {Marshal.GetLastWin32Error()}）",
                    LogCategory);
            }
        }
    }
}
