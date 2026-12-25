using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using AutoLoginNet.Diagnostics;

namespace AutoLoginNet.SniFix;

/// <summary>
/// SNI 修复代理：本机 TCP 透明转发 + ClientHello 分片。
/// <para>
/// hosts 把需要修复的域名指向 <see cref="SniFixTargets.ListenAddress"/>，客户端连到这里后，
/// 代理读出第一条 TLS record，解析 ClientHello 的 SNI，按域名表选中上游地址；
/// 命中表的域名把 ClientHello 从域名正中间切成两条 record 再转发，其余流量原样透传。
/// 全程不做证书替换，TLS 仍是端到端透传，客户端看到的仍是官方证书。
/// </para>
/// </summary>
public sealed class SniFragmentProxy : IAsyncDisposable
{
    /// <summary>日志分类。</summary>
    private const string LogCategory = "SNI修复";

    /// <summary>连接上游的超时时间。</summary>
    private static readonly TimeSpan UpstreamConnectTimeout = TimeSpan.FromSeconds(8);

    /// <summary>上游端口：透明代理保持原始 HTTPS 端口。</summary>
    private const int UpstreamPort = SniFixTargets.ListenPort;

    /// <summary>转发缓冲区大小。</summary>
    private const int BufferSize = 16384;

    /// <summary>同时处理的连接上限：超过后直接断开，避免异常客户端耗尽句柄与缓冲。</summary>
    private const int MaxConcurrentConnections = 256;

    private readonly Dictionary<string, SniFixDomain> _targets;
    private readonly ILogService _log;
    private readonly string _listenAddress;
    private readonly int _listenPort;
    private readonly IDnsAResolver _resolver;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);

    /// <summary>连接并发槽位；每个被接受的连接占一个，结束时归还。</summary>
    private readonly SemaphoreSlim _connectionSlots = new(MaxConcurrentConnections, MaxConcurrentConnections);

    /// <summary>在途连接任务（id → task）；StopAsync 用它等待连接收敛。</summary>
    private readonly ConcurrentDictionary<int, Task> _connections = new();

    private int _connectionSequence;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private int _running;
    private int _boundPort;
    private long _acceptedConnections;
    private long _fragmentedConnections;
    private long _failedConnections;

    /// <summary>没有 SNI 时使用的默认上游：域名表里第一个带兜底 IP 的目标。</summary>
    private readonly IPAddress? _defaultUpstreamAddress;

    /// <summary>用域名表、日志服务与监听、DNS 解析参数构造分片代理。</summary>
    /// <param name="targets">需要分片修复的域名表；域名匹配不区分大小写。</param>
    /// <param name="log">日志服务。</param>
    /// <param name="listenAddress">监听地址，默认 127.0.0.2（整个 127.0.0.0/8 都是回环网段）。</param>
    /// <param name="listenPort">监听端口，传 0 表示由系统分配，实际端口见 <see cref="BoundPort"/>。</param>
    /// <param name="resolver">A 记录解析器；为空时按后面的 DNS 参数构造 <see cref="UdpAddressResolver"/>。</param>
    /// <param name="dnsServers">UDP DNS 服务器地址；为空时使用内置的 223.5.5.5 与 114.114.114.114。仅在 <paramref name="resolver"/> 为空时生效。</param>
    /// <param name="dnsTimeoutMs">单台 DNS 服务器查询超时（毫秒）。仅在 <paramref name="resolver"/> 为空时生效。</param>
    /// <param name="dnsCacheSeconds">DNS 缓存上限（秒）。仅在 <paramref name="resolver"/> 为空时生效。</param>
    public SniFragmentProxy(
        IReadOnlyList<SniFixDomain> targets,
        ILogService log,
        string listenAddress = SniFixTargets.ListenAddress,
        int listenPort = SniFixTargets.ListenPort,
        IDnsAResolver? resolver = null,
        IReadOnlyList<string>? dnsServers = null,
        int dnsTimeoutMs = UdpAddressResolver.DefaultTimeoutMs,
        int dnsCacheSeconds = UdpAddressResolver.DefaultCacheSeconds)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(log);

        _targets = new Dictionary<string, SniFixDomain>(StringComparer.OrdinalIgnoreCase);
        foreach (SniFixDomain target in targets)
        {
            if (!string.IsNullOrWhiteSpace(target.Host))
            {
                _targets[target.Host] = target;
            }
        }

        _log = log;
        _listenAddress = listenAddress;
        _listenPort = listenPort;
        _resolver = resolver ?? new UdpAddressResolver(dnsServers, dnsTimeoutMs, dnsCacheSeconds);

        foreach (SniFixDomain domain in _targets.Values)
        {
            if (IPAddress.TryParse(domain.FallbackIp, out IPAddress? fallback)
                && fallback.AddressFamily == AddressFamily.InterNetwork)
            {
                _defaultUpstreamAddress = fallback;
                break;
            }
        }
    }

    /// <summary>是否正在监听。</summary>
    public bool IsRunning => Volatile.Read(ref _running) != 0;

    /// <summary>实际监听端口（<see cref="StartAsync"/> 之后有效）。</summary>
    public int BoundPort => Volatile.Read(ref _boundPort);

    /// <summary>已接受的客户端连接数。</summary>
    public long AcceptedConnections => Interlocked.Read(ref _acceptedConnections);

    /// <summary>已做 ClientHello 分片的连接数。</summary>
    public long FragmentedConnections => Interlocked.Read(ref _fragmentedConnections);

    /// <summary>失败关闭的连接数（非 TLS、无 SNI、域名未登记、上游失败等）。</summary>
    public long FailedConnections => Interlocked.Read(ref _failedConnections);

    /// <summary>实际使用的 A 记录解析器；内部可见以便单元测试断言构造参数已生效。</summary>
    internal IDnsAResolver Resolver => _resolver;

    /// <summary>
    /// 开始监听。重复调用是安全的：已在运行时直接返回。
    /// </summary>
    /// <param name="cancellationToken">
    /// 取消后监听循环随之退出（<see cref="IsRunning"/> 变为 false）。
    /// 若只需要启动，不关心生命周期，可传 <see cref="CancellationToken.None"/>。
    /// </param>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsRunning)
            {
                return;
            }

            if (!IPAddress.TryParse(_listenAddress, out IPAddress? address)
                || address.AddressFamily != AddressFamily.InterNetwork)
            {
                throw new ArgumentException($"监听地址「{_listenAddress}」不是合法的 IPv4 地址", nameof(_listenAddress));
            }

            var listener = new TcpListener(address, _listenPort);
            try
            {
                listener.Start();
            }
            catch (Exception ex)
            {
                _log.Error($"SNI 修复代理启动失败（{_listenAddress}:{_listenPort}）：{ex.Message}", LogCategory);
                throw;
            }

            _listener = listener;
            Volatile.Write(ref _boundPort, ((IPEndPoint)listener.LocalEndpoint).Port);
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Volatile.Write(ref _running, 1);
            _acceptTask = AcceptLoopAsync(listener, _cts.Token);

            _log.Info(
                $"SNI 修复代理已启动，监听 {_listenAddress}:{BoundPort}，目标域名 {_targets.Count} 个",
                LogCategory);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>停止监听并断开进行中的连接。未启动时直接返回。</summary>
    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            Task? acceptTask = _acceptTask;
            CancellationTokenSource? cts = _cts;
            TcpListener? listener = _listener;
            _acceptTask = null;
            _cts = null;
            _listener = null;

            if (acceptTask is null && listener is null)
            {
                return;
            }

            Volatile.Write(ref _running, 0);

            try
            {
                cts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 已经释放过，忽略
            }

            try
            {
                listener?.Stop();
            }
            catch (SocketException)
            {
                // 停止失败不影响后续释放
            }

            if (acceptTask is not null)
            {
                try
                {
                    await acceptTask.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 监听循环退出的异常不影响停止流程
                }
            }

            // 等待在途连接收敛（最多 5 秒）：否则 StopAsync 返回后仍有连接在跑，
            // 端口释放与连接计数会出现时间窗偏差。
            Task[] pending = _connections.Values.ToArray();
            if (pending.Length > 0)
            {
                try
                {
                    await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 超时或单个连接的异常不影响停止流程
                }
            }

            cts?.Dispose();
            _log.Info("SNI 修复代理已停止", LogCategory);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _lifecycle.Dispose();
    }

    /// <summary>接受连接循环：每个连接一个独立任务处理。</summary>
    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (SocketException ex)
                {
                    _log.Warn($"SNI 修复代理接受连接失败：{ex.SocketErrorCode}", LogCategory);
                    break;
                }

                Interlocked.Increment(ref _acceptedConnections);
                if (!_connectionSlots.Wait(0))
                {
                    Interlocked.Increment(ref _failedConnections);
                    _log.Warn($"SNI 修复代理连接数已达上限（{MaxConcurrentConnections}），已拒绝新连接", LogCategory);
                    client.Dispose();
                    continue;
                }

                int connectionId = Interlocked.Increment(ref _connectionSequence);
                Task connectionTask = HandleClientTrackedAsync(client, cancellationToken);
                _connections[connectionId] = connectionTask;

                // 先登记再挂 continuation：即使任务此刻已经完成，ContinueWith 也会同步执行并移除登记，
                // 不会留下永远不回收的条目。
                _ = connectionTask.ContinueWith(
                    completed => _connections.TryRemove(connectionId, out _),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    /// <summary>带并发槽位的连接处理：无论成功失败都归还槽位。</summary>
    private async Task HandleClientTrackedAsync(TcpClient client, CancellationToken cancellationToken)
    {
        try
        {
            await HandleClientAsync(client, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _connectionSlots.Release();
        }
    }

    /// <summary>
    /// 是否对这条连接做 TLS 分片：只有命中域名表、且握手数据完整时才改写首包。
    /// <para>
    /// 未登记域名（hosts 残留、端口被手动指向本机代理的其他程序）必须原样透传：
    /// 对它们做分片既没有收益，又会改变不属于本功能管辖的流量。
    /// </para>
    /// </summary>
    internal static bool ShouldFragment(bool isRegisteredTarget, ClientHelloReadResult hello)
        => isRegisteredTarget && hello.IsHandshakeComplete && hello.ExtraByteCount == 0;

    /// <summary>处理一条客户端连接：读 ClientHello、选上游、按需分片、双向转发。</summary>
    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        TcpClient? upstream = null;
        try
        {
            client.NoDelay = true;
            NetworkStream clientStream = client.GetStream();

            // 首包可能被拆成多条 TLS record，先拼出完整 ClientHello 再解析
            ClientHelloReadResult hello = await TlsClientHelloReader.ReadAsync(client, cancellationToken).ConfigureAwait(false);
            switch (hello.Status)
            {
                case ClientHelloReadStatus.Closed:
                    CountFailure("客户端在首包前断开", warning: false);
                    return;
                case ClientHelloReadStatus.NotTlsHandshake:
                    // 目标客户端若在接管之后才启动，它启动阶段的私有协议会落到这里：
                    // 代理只认 TLS，没法按域名选上游，只能断开，客户端看起来就是"连不上服务器"。
                    CountFailure(
                        $"首包不是 TLS 握手记录（首字节 0x{hello.FirstByte:X2}），已断开；若这是目标客户端在接管之后才启动，请先启动客户端再开启接管",
                        warning: false);
                    return;
                case ClientHelloReadStatus.InvalidLength:
                    CountFailure("TLS 记录长度非法", warning: false);
                    return;
                case ClientHelloReadStatus.Timeout:
                    CountFailure(
                        $"客户端在 {TlsClientHelloReader.FirstRecordWait.TotalSeconds:0} 秒内没有发来完整的 ClientHello，已断开（防止空闲连接长期占用槽位）",
                        warning: false);
                    return;
            }

            SniInfo? sni = hello.Sni;

            // 本条连接自己的上游地址：只在本连接内选定与使用，不与其他连接共享
            IPAddress? upstreamAddress;

            // 只有命中 SNI 修复域名表的连接才分片：未登记域名原样透传，避免对正常流量做无谓改写。
            bool shouldFragment = false;

            if (sni is null)
            {
                // 客户端没带 SNI 时既无法按域名选上游、也无从分片；原样转发即可
                // （没有 SNI 就不会命中基于 SNI 的阻断，实测服务端接受这种连接）
                upstreamAddress = _defaultUpstreamAddress;
                if (upstreamAddress is null)
                {
                    CountFailure(
                        $"ClientHello 中没有可用的 SNI，且没有可用的默认上游（已读 {hello.RecordCount} 条 record、{hello.RawBytes.Length} 字节，开头 {DescribeBytes(hello.RawBytes)}）",
                        warning: false);
                    return;
                }

            }
            else if (!_targets.TryGetValue(sni.HostName, out SniFixDomain? target) || target is null)
            {
                // hosts 里残留的域名或别的组：按域名自己解析后原样透传，避免把正常连接掐断
                upstreamAddress = await ResolveUpstreamAsync(sni.HostName, null, preferFallbackIp: false, cancellationToken).ConfigureAwait(false);
                if (upstreamAddress is null)
                {
                    CountFailure($"域名 {sni.HostName} 不在 SNI 修复列表，且无法解析", warning: false);
                    return;
                }

            }
            else
            {
                // 上游地址：默认先做 A 记录查询、失败退回兜底 IP；固定入口的域名直接使用兜底 IP
                upstreamAddress = await ResolveUpstreamAsync(target.Host, target.FallbackIp, target.PreferFallbackIp, cancellationToken).ConfigureAwait(false);
                if (upstreamAddress is null)
                {
                    CountFailure($"无法解析 {target.Host}，且没有可用的兜底地址", warning: true);
                    return;
                }

                shouldFragment = true;
            }

            upstream = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            try
            {
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                connectCts.CancelAfter(UpstreamConnectTimeout);
                await upstream.ConnectAsync(upstreamAddress, UpstreamPort, connectCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException)
            {
                CountFailure($"连接上游 {sni?.HostName ?? "默认上游"}（{upstreamAddress}）失败：{ex.Message}", warning: true);
                return;
            }

            NetworkStream upstreamStream = upstream.GetStream();

            // 命中域名表的连接才分片；握手数据不完整或后面还跟着别的数据时原样透传
            byte[]? fragmented = ShouldFragment(shouldFragment, hello)
                ? TlsRecordFragmenter.TryFragmentHandshake(hello.RecordVersionMajor, hello.RecordVersionMinor, hello.HandshakePayload)
                : null;
            if (fragmented is not null)
            {
                await upstreamStream.WriteAsync(fragmented, cancellationToken).ConfigureAwait(false);
                Interlocked.Increment(ref _fragmentedConnections);
                _log.Debug(
                    $"已分片 {sni?.HostName ?? "(无 SNI)"}：{hello.HandshakePayload.Length} 字节 → {fragmented.Length} 字节，上游 {upstreamAddress}",
                    LogCategory);
            }
            else
            {
                await upstreamStream.WriteAsync(hello.RawBytes, cancellationToken).ConfigureAwait(false);
                _log.Debug(
                    $"未分片 {sni?.HostName ?? "(无 SNI)"}：握手不完整或带额外数据（{hello.RawBytes.Length} 字节）",
                    LogCategory);
            }

            Task clientToUpstream = PumpAsync(clientStream, upstreamStream, cancellationToken);
            Task upstreamToClient = PumpAsync(upstreamStream, clientStream, cancellationToken);
            await Task.WhenAny(clientToUpstream, upstreamToClient).ConfigureAwait(false);

            // 任一方向结束就关闭两端，让另一个方向的 pump 也退出
            CloseQuietly(client);
            CloseQuietly(upstream);
            await Task.WhenAll(clientToUpstream, upstreamToClient).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 代理停止时取消，属于正常退出
        }
        catch (Exception ex)
        {
            CountFailure($"转发连接时异常：{ex.Message}", warning: true);
        }
        finally
        {
            CloseQuietly(client);
            CloseQuietly(upstream);
        }
    }

    /// <summary>
    /// 解析上游地址：<paramref name="preferFallbackIp"/> 为 true 且兜底地址是合法 IPv4 时直接使用兜底 IP；
    /// 否则优先 A 记录查询，失败后用兜底 IP。
    /// </summary>
    private async Task<IPAddress?> ResolveUpstreamAsync(string host, string? fallbackIp, bool preferFallbackIp, CancellationToken cancellationToken)
    {
        if (preferFallbackIp
            && IPAddress.TryParse(fallbackIp, out IPAddress? preferred)
            && preferred.AddressFamily == AddressFamily.InterNetwork)
        {
            return preferred;
        }

        try
        {
            IPAddress? resolved = await _resolver.ResolveAsync(host, cancellationToken).ConfigureAwait(false);
            if (resolved is not null)
            {
                return resolved;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 解析异常继续尝试兜底地址
        }

        if (IPAddress.TryParse(fallbackIp, out IPAddress? fallback)
            && fallback.AddressFamily == AddressFamily.InterNetwork)
        {
            return fallback;
        }

        return null;
    }

    /// <summary>把字节数组开头转成十六进制，供诊断日志使用。</summary>
    private static string DescribeBytes(byte[] data)
    {
        const int MaxBytes = 16;
        if (data.Length == 0)
        {
            return "(空)";
        }

        int take = Math.Min(MaxBytes, data.Length);
        string hex = Convert.ToHexString(data.AsSpan(0, take));
        return data.Length > take ? hex + "..." : hex;
    }

    /// <summary>计数器 + 日志：只统计失败数，不改变连接流程。</summary>
    private void CountFailure(string reason, bool warning)
    {
        Interlocked.Increment(ref _failedConnections);
        if (warning)
        {
            _log.Warn($"SNI 修复连接失败：{reason}", LogCategory);
        }
    }

    /// <summary>把一个流的数据原样搬到另一个流，直到任一方结束。</summary>
    private static async Task PumpAsync(Stream source, Stream destination, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[BufferSize];
        try
        {
            while (true)
            {
                int read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 代理停止
        }
        catch (IOException)
        {
            // 对端关闭
        }
        catch (SocketException)
        {
            // 对端重置
        }
        catch (ObjectDisposedException)
        {
            // 连接已被另一端关闭
        }
    }

    /// <summary>关闭连接，忽略关闭过程中的异常。</summary>
    private static void CloseQuietly(TcpClient? client)
    {
        if (client is null)
        {
            return;
        }

        try
        {
            client.Close();
        }
        catch
        {
            // 关闭失败无需处理
        }
    }
}
