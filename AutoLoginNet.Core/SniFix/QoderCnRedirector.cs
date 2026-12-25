using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using AutoLoginNet.Diagnostics;

namespace AutoLoginNet.SniFix;

/// <summary>
/// Qoder CN 的入口重定向器：用 WinDivert 把发往被阻断 GA 入口的 HTTPS 流量改写到同实例的可达入口。
/// <para>
/// Qoder CN 的解析器会自己把域名固定到 47.116.142.188、8.153.206.47，再直接按 IP 建连；
/// 在 TCP SYN 阶段被静默丢弃时，hosts 与分片代理都无效。本重定向器在网络层改写目的 IP，
/// 回包再按源端口映射把源 IP 改回原目的 IP，Qoder CN 客户端无需修改 DNS、hosts 或代理设置。
/// </para>
/// <para>
/// 只处理已完成配置验证的 Qoder CN 入口 IP 与 443 端口；其它流量原样放行。
/// 依赖 WinDivert 驱动，需要管理员权限；驱动不可用时返回带说明的错误。
/// </para>
/// </summary>
public sealed class QoderCnRedirector : IAsyncDisposable
{
    private const string LogCategory = "SNI修复";
    private const int AddressSize = WinDivertNative.AddressSize;
    private const int TcpProtocol = 6;
    private const int TcpMinimumHeaderLength = 20;
    private const byte TcpFlagFin = 0x01;
    private const byte TcpFlagSyn = 0x02;
    private const byte TcpFlagRst = 0x04;
    private const long IdleRetentionMs = 30_000;

    /// <summary>默认被阻断的 Qoder CN GA 入口（2026-12-25 实测本机 DNS 返回）。</summary>
    public static IReadOnlyList<string> DefaultBlockedAddresses { get; } = new[] { "47.116.142.188", "8.153.206.47" };

    /// <summary>默认可达的 Qoder CN GA 入口（同实例、证书匹配、已验证接口返回 200）。</summary>
    public const string DefaultTargetAddress = "120.24.46.217";

    private readonly ILogService _log;
    private readonly byte[] _target;
    private readonly IReadOnlyList<byte[]> _blocked;
    private readonly string _outFilter;
    private readonly string _inFilter;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<ConnectionKey, RedirectSession> _connections = new();

    private IntPtr _outHandle = IntPtr.Zero;
    private IntPtr _inHandle = IntPtr.Zero;
    private CancellationTokenSource? _cts;
    private Thread? _outThread;
    private Thread? _inThread;
    private volatile bool _running;

    private long _rewrittenOutbound;
    private long _rewrittenInbound;
    private long _sendFailures;

    /// <summary>创建重定向器；默认把两个被阻断入口改写为 <see cref="DefaultTargetAddress"/>。</summary>
    /// <param name="log">日志服务。</param>
    /// <param name="targetIp">可达 GA 入口 IPv4。</param>
    /// <param name="blockedIps">需要改写的被阻断入口 IPv4 集合；为空时使用默认值。</param>
    /// <param name="port">目标 TCP 端口，目前只支持 443。</param>
    public QoderCnRedirector(
        ILogService log,
        string targetIp = DefaultTargetAddress,
        IEnumerable<string>? blockedIps = null,
        int port = 443)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        if (port is <= 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        _target = ParseIpv4(targetIp, nameof(targetIp));
        IReadOnlyList<string> blocked = blockedIps?.ToArray() ?? DefaultBlockedAddresses;
        if (blocked.Count == 0)
        {
            throw new ArgumentException("至少需要一个被阻断入口", nameof(blockedIps));
        }

        _blocked = blocked.Select(ip => ParseIpv4(ip, nameof(blockedIps))).ToArray();
        if (_blocked.Any(bytes => bytes.AsSpan().SequenceEqual(_target)))
        {
            throw new ArgumentException("可达入口不能同时是被阻断入口", nameof(blockedIps));
        }

        string targetText = FormatIpv4(_target);
        string blockedText = string.Join(" or ", _blocked.Select(bytes => $"ip.DstAddr == {FormatIpv4(bytes)}"));
        _outFilter = $"outbound and ip and tcp and tcp.DstPort == {port} and ({blockedText})";
        _inFilter = $"inbound and ip and tcp and tcp.SrcPort == {port} and ip.SrcAddr == {targetText}";
    }

    /// <summary>是否正在拦截并重定向。</summary>
    public bool IsRunning => _running;

    /// <summary>启动失败的原因（成功时为 null）。</summary>
    public string? LastError { get; private set; }

    /// <summary>已改写目的地址的出站报文数。</summary>
    public long RewrittenOutboundPackets => Interlocked.Read(ref _rewrittenOutbound);

    /// <summary>已还原源地址的入站报文数。</summary>
    public long RewrittenInboundPackets => Interlocked.Read(ref _rewrittenInbound);

    /// <summary>开始拦截；重复调用安全。</summary>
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
            _connections.Clear();
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            CancellationToken token = _cts.Token;
            _running = true;

            _outThread = new Thread(() => RunOutboundLoop(token)) { IsBackground = true, Name = "QoderRedirect-Out" };
            _inThread = new Thread(() => RunInboundLoop(token)) { IsBackground = true, Name = "QoderRedirect-In" };
            _outThread.Start();
            _inThread.Start();

            _log.Info(
                $"Qoder CN 入口重定向已启动：{string.Join("、", _blocked.Select(FormatIpv4))}:443 → {FormatIpv4(_target)}:443",
                LogCategory);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>停止拦截并关闭句柄，释放驱动引用。</summary>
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

            CloseHandle(ref _outHandle);
            CloseHandle(ref _inHandle);

            Thread? outThread = _outThread;
            Thread? inThread = _inThread;
            _outThread = null;
            _inThread = null;
            outThread?.Join(TimeSpan.FromSeconds(2));
            inThread?.Join(TimeSpan.FromSeconds(2));

            _cts?.Dispose();
            _cts = null;
            _connections.Clear();
            _log.Info("Qoder CN 入口重定向已停止", LogCategory);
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

    private IntPtr OpenHandle(string filter, string direction)
    {
        IntPtr handle = WinDivertNative.WinDivertOpen(filter, WinDivertNative.LayerNetwork, 0, 0);
        if (handle != IntPtr.Zero && handle != WinDivertNative.InvalidHandle)
        {
            return handle;
        }

        int error = Marshal.GetLastWin32Error();
        if (error == 2 && WinDivertDriverLoader.TryCleanupStaleService(_log))
        {
            handle = WinDivertNative.WinDivertOpen(filter, WinDivertNative.LayerNetwork, 0, 0);
            if (handle != IntPtr.Zero && handle != WinDivertNative.InvalidHandle)
            {
                return handle;
            }

            error = Marshal.GetLastWin32Error();
        }

        string message = $"Qoder CN 入口重定向{direction}拦截启动失败：{WinDivertDriverLoader.DescribeFailure(error)}";
        LastError = message;
        _log.Error(message, LogCategory);
        throw new InvalidOperationException(message);
    }

    private static void CloseHandle(ref IntPtr handle)
    {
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

    private void RunOutboundLoop(CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[65535];
        IntPtr address = Marshal.AllocHGlobal(AddressSize);
        long lastPrune = Environment.TickCount64;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (!WinDivertNative.WinDivertRecv(_outHandle, buffer, (uint)buffer.Length, out uint length, address))
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        _log.Warn($"Qoder CN 入口重定向出站报文接收失败（Win32 错误 {Marshal.GetLastWin32Error()}），循环退出", LogCategory);
                    }

                    break;
                }

                int total = (int)length;
                int ipHeaderLength = total >= 20 && (buffer[0] >> 4) == 4 ? (buffer[0] & 0x0F) * 4 : 0;
                if (total < 10 || buffer[9] != TcpProtocol || ipHeaderLength < 20 || total < ipHeaderLength + TcpMinimumHeaderLength)
                {
                    Send(_outHandle, buffer, (uint)total, address, tcpChecksum: false);
                    continue;
                }

                HandleOutboundTcp(buffer, total, ipHeaderLength, address);
                long now = Environment.TickCount64;
                if (now - lastPrune >= 5000)
                {
                    PruneIdleSessions(now);
                    lastPrune = now;
                }
            }
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                _log.Warn($"Qoder CN 入口重定向出站循环异常退出：{ex.Message}", LogCategory);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(address);
            HandleLoopExit("出站");
        }
    }

    private void HandleOutboundTcp(byte[] packet, int total, int ipHeaderLength, IntPtr address)
    {
        int localPort = (packet[ipHeaderLength] << 8) | packet[ipHeaderLength + 1];
        ReadOnlySpan<byte> destination = packet.AsSpan(16, 4);
        var key = new ConnectionKey(BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(12, 4)), localPort);
        byte flags = packet[ipHeaderLength + 13];

        byte[] original = destination.ToArray();
        long now = Environment.TickCount64;
        bool isSyn = (flags & TcpFlagSyn) != 0;
        if (isSyn || !_connections.TryGetValue(key, out RedirectSession? session))
        {
            session = new RedirectSession(original, now);
            _connections[key] = session;
        }
        else
        {
            session.Touch(original, now);
        }

        if ((flags & TcpFlagFin) != 0)
        {
            session.MarkFin(outbound: true);
        }

        _target.CopyTo(packet.AsSpan(16, 4));
        Interlocked.Increment(ref _rewrittenOutbound);
        Send(_outHandle, packet, (uint)total, address, tcpChecksum: true);

        if ((flags & TcpFlagRst) != 0 || ((flags & TcpFlagFin) != 0 && session.BothFin))
        {
            _connections.TryRemove(key, out _);
        }
    }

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
                        _log.Warn($"Qoder CN 入口重定向入站报文接收失败（Win32 错误 {Marshal.GetLastWin32Error()}），循环退出", LogCategory);
                    }

                    break;
                }

                int total = (int)length;
                int ipHeaderLength = total >= 20 && (buffer[0] >> 4) == 4 ? (buffer[0] & 0x0F) * 4 : 0;
                if (total >= 10 && buffer[9] == TcpProtocol && ipHeaderLength >= 20 && total >= ipHeaderLength + TcpMinimumHeaderLength)
                {
                    int localPort = (buffer[ipHeaderLength + 2] << 8) | buffer[ipHeaderLength + 3];
                    var key = new ConnectionKey(BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(16, 4)), localPort);
                    if (_connections.TryGetValue(key, out RedirectSession? session))
                    {
                        byte[] original = session.OriginalAddress;
                        original.CopyTo(buffer.AsSpan(12, 4));
                        session.Touch(original, Environment.TickCount64);
                        Interlocked.Increment(ref _rewrittenInbound);
                        byte flags = buffer[ipHeaderLength + 13];
                        if ((flags & TcpFlagFin) != 0)
                        {
                            session.MarkFin(outbound: false);
                        }

                        if ((flags & TcpFlagRst) != 0 || ((flags & TcpFlagFin) != 0 && session.BothFin))
                        {
                            _connections.TryRemove(key, out _);
                        }
                    }
                }

                Send(_inHandle, buffer, (uint)total, address, tcpChecksum: true);
            }
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                _log.Warn($"Qoder CN 入口重定向入站循环异常退出：{ex.Message}", LogCategory);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(address);
            HandleLoopExit("入站");
        }
    }

    private void PruneIdleSessions(long now)
    {
        foreach (KeyValuePair<ConnectionKey, RedirectSession> pair in _connections)
        {
            if (now - pair.Value.LastSeen > IdleRetentionMs)
            {
                _connections.TryRemove(pair.Key, out _);
            }
        }
    }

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
        _log.Error("Qoder CN 入口重定向" + direction + "循环意外退出，拦截已停止；请关闭后重新开启", LogCategory);
        CloseHandle(ref _outHandle);
        CloseHandle(ref _inHandle);
    }

    private void Send(IntPtr handle, byte[] packet, uint length, IntPtr address, bool tcpChecksum)
    {
        if (handle == IntPtr.Zero || packet.Length == 0)
        {
            return;
        }

        WinDivertNative.Address packetAddress = WinDivertNative.Address.Read(address);
        packetAddress.Flags |= WinDivertNative.Address.FlagIpChecksum;
        if (tcpChecksum)
        {
            packetAddress.Flags |= WinDivertNative.Address.FlagTcpChecksum;
        }

        packetAddress.Write(address);
        // 地址改写后显式重算校验和，不依赖驱动对地址标志位的解析。
        WinDivertNative.WinDivertHelperCalcChecksums(packet, length, address, 0);
        if (!WinDivertNative.WinDivertSend(handle, packet, length, out _, address))
        {
            long failures = Interlocked.Increment(ref _sendFailures);
            if (failures <= 3 || failures % 1000 == 0)
            {
                _log.Warn($"Qoder CN 入口重定向注入报文失败（累计 {failures} 次，Win32 错误 {Marshal.GetLastWin32Error()}）", LogCategory);
            }
        }
    }

    private static byte[] ParseIpv4(string? text, string parameterName)
    {
        if (!IPAddress.TryParse(text?.Trim(), out IPAddress? address) || address.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new ArgumentException("必须是合法 IPv4 地址", parameterName);
        }

        return address.GetAddressBytes();
    }

    private static string FormatIpv4(byte[] address)
        => new IPAddress(address).ToString();

    /// <summary>重定向连接的键：本机源/目的 IP 与本地端口；入站时对应目的 IP 与目的端口。</summary>
    private readonly record struct ConnectionKey(uint LocalAddress, int LocalPort);

    private sealed class RedirectSession
    {
        private byte[] _originalAddress;
        private long _lastSeen;
        private int _finSeen;

        public RedirectSession(byte[] originalAddress, long now)
        {
            _originalAddress = originalAddress;
            _lastSeen = now;
        }

        public byte[] OriginalAddress => Volatile.Read(ref _originalAddress);

        public long LastSeen => Volatile.Read(ref _lastSeen);

        public void Touch(byte[] originalAddress, long now)
        {
            Volatile.Write(ref _originalAddress, originalAddress);
            Volatile.Write(ref _lastSeen, now);
        }

        /// <summary>记录某个方向已收到 FIN；出入两个方向都 FIN 后连接才算结束。</summary>
        public void MarkFin(bool outbound)
            => Volatile.Write(ref _finSeen, Volatile.Read(ref _finSeen) | (outbound ? 1 : 2));

        /// <summary>是否收齐出站与入站两个方向的 FIN。</summary>
        public bool BothFin => (Volatile.Read(ref _finSeen) & 3) == 3;
    }
}
