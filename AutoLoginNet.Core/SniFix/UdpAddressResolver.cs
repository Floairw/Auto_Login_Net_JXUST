using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using AutoLoginNet.Network;

namespace AutoLoginNet.SniFix;

/// <summary>把域名解析为 IPv4 地址。</summary>
public interface IDnsAResolver
{
    /// <summary>解析 A 记录。失败、超时或取消时返回 null，不向调用方抛异常。</summary>
    Task<IPAddress?> ResolveAsync(string host, CancellationToken cancellationToken = default);
}

/// <summary>
/// 手写的 UDP DNS A 记录解析器。
/// 刻意不使用 Dns.GetHostAddresses：SNI 修复会把域名写进 hosts 指向 127.0.0.2，
/// 系统解析器会直接返回回环地址，让代理连回自己。
/// </summary>
public sealed class UdpAddressResolver : IDnsAResolver
{
    private const int DnsPort = 53;
    private const int DnsHeaderLength = 12;

    /// <summary>默认 DNS 服务器地址（配置未提供有效地址时使用）。</summary>
    public static IReadOnlyList<string> DefaultServers { get; } = new[] { "223.5.5.5", "114.114.114.114" };

    /// <summary>默认单台服务器查询超时（毫秒）。</summary>
    public const int DefaultTimeoutMs = 2000;

    /// <summary>默认缓存上限（秒）。</summary>
    public const int DefaultCacheSeconds = 300;

    /// <summary>
    /// 缓存条目数上限。
    /// <para>
    /// 缓存的键来自客户端 ClientHello 里的 SNI：未登记域名走「按域名自己解析后原样透传」，
    /// 域名完全由连接方决定。不设上限的话，随机子域就能把这份缓存无限撑大。
    /// </para>
    /// </summary>
    public const int MaxCacheEntries = 256;

    // 查询 ID 用原子自增：并发解析时两个请求拿到同一个 ID，应答会被误判为无效。
    private static int _queryId = Random.Shared.Next(1, ushort.MaxValue);

    private readonly IPAddress[] _servers;
    private readonly int _timeoutMs;
    private readonly int _cacheSeconds;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>实际使用的 DNS 服务器地址；内部可见以便单元测试断言构造参数。</summary>
    internal IReadOnlyList<IPAddress> Servers => _servers;

    /// <summary>单台服务器查询超时（毫秒）；内部可见以便单元测试断言构造参数。</summary>
    internal int TimeoutMs => _timeoutMs;

    /// <summary>缓存上限（秒）；内部可见以便单元测试断言构造参数。</summary>
    internal int CacheSeconds => _cacheSeconds;

    /// <summary>用 DNS 服务器列表、查询超时与缓存上限构造解析器。</summary>
    /// <param name="servers">DNS 服务器地址列表；为空时使用默认的 223.5.5.5 与 114.114.114.114。</param>
    /// <param name="timeoutMs">单台服务器查询超时（毫秒）。</param>
    /// <param name="cacheSeconds">缓存最长保留秒数；与实际应答 TTL 取小值。</param>
    public UdpAddressResolver(
        IReadOnlyList<string>? servers = null,
        int timeoutMs = DefaultTimeoutMs,
        int cacheSeconds = DefaultCacheSeconds)
    {
        _timeoutMs = timeoutMs > 0 ? timeoutMs : DefaultTimeoutMs;
        _cacheSeconds = Math.Max(0, cacheSeconds);

        var parsed = new List<IPAddress>();
        foreach (string server in servers ?? DefaultServers)
        {
            if (IPAddress.TryParse(server, out IPAddress? address)
                && address.AddressFamily == AddressFamily.InterNetwork
                && !parsed.Contains(address))
            {
                parsed.Add(address);
            }
        }

        _servers = parsed.Count > 0
            ? parsed.ToArray()
            : DefaultServers.Select(IPAddress.Parse).ToArray();
    }

    /// <inheritdoc />
    public async Task<IPAddress?> ResolveAsync(string host, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return null;
        }

        string name = host.Trim().TrimEnd('.');
        if (name.Length == 0)
        {
            return null;
        }

        // 已经是 IPv4 字面量就不必查询
        if (IPAddress.TryParse(name, out IPAddress? literal))
        {
            return literal.AddressFamily == AddressFamily.InterNetwork ? literal : null;
        }

        if (TryGetCached(name, out IPAddress? cached))
        {
            return cached;
        }

        ushort queryId = NextQueryId();
        byte[] query;
        try
        {
            query = UdpDnsLatencyProbe.BuildQuery(queryId, name);
        }
        catch (ArgumentException)
        {
            return null;
        }

        foreach (IPAddress server in _servers)
        {
            (IPAddress Address, int TtlSeconds)? answer =
                await QueryServerAsync(server, query, queryId, cancellationToken).ConfigureAwait(false);
            if (answer is { } result)
            {
                Cache(name, result.Address, result.TtlSeconds);
                return result.Address;
            }
        }

        return null;
    }

    /// <summary>向一台 DNS 服务器发 UDP 查询；超时、取消或应答无效都返回 null。</summary>
    private async Task<(IPAddress Address, int TtlSeconds)?> QueryServerAsync(
        IPAddress server,
        byte[] query,
        ushort queryId,
        CancellationToken cancellationToken)
    {
        try
        {
            using var client = new UdpClient(AddressFamily.InterNetwork);
            client.Connect(server, DnsPort);

            using var timeout = new CancellationTokenSource(_timeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

            await client.SendAsync(query, linked.Token).ConfigureAwait(false);
            UdpReceiveResult response = await client.ReceiveAsync(linked.Token).ConfigureAwait(false);

            return ParseResponse(response.Buffer, queryId);
        }
        catch (OperationCanceledException)
        {
            // 外部取消或本机超时都按「没有解析结果」处理
            return null;
        }
        catch (SocketException)
        {
            return null;
        }
    }

    /// <summary>解析 DNS 应答，取第一条 A 记录。名字可能是压缩指针，必须按结构逐段跳过。</summary>
    private static (IPAddress Address, int TtlSeconds)? ParseResponse(byte[] response, ushort expectedId)
    {
        if (response.Length < DnsHeaderLength)
        {
            return null;
        }

        if (BinaryPrimitives.ReadUInt16BigEndian(response) != expectedId)
        {
            return null;
        }

        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(2));
        bool isResponse = (flags & 0x8000) != 0;
        int rcode = flags & 0x000F;
        if (!isResponse || rcode != 0)
        {
            return null;
        }

        int answerCount = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(6));
        if (answerCount == 0)
        {
            return null;
        }

        // 跳过问题段的 QNAME + QTYPE + QCLASS
        int pos = DnsHeaderLength;
        if (!TrySkipName(response, ref pos) || pos + 4 > response.Length)
        {
            return null;
        }

        pos += 4;

        for (int i = 0; i < answerCount; i++)
        {
            if (!TrySkipName(response, ref pos) || pos + 10 > response.Length)
            {
                return null;
            }

            ushort recordType = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(pos));
            ushort recordClass = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(pos + 2));
            uint ttl = BinaryPrimitives.ReadUInt32BigEndian(response.AsSpan(pos + 4));
            int dataLength = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(pos + 8));
            pos += 10;

            if (pos + dataLength > response.Length)
            {
                return null;
            }

            if (recordType == 1 && recordClass == 1 && dataLength == 4)
            {
                var address = new IPAddress(response.AsSpan(pos, 4).ToArray());
                return (address, (int)Math.Min(ttl, int.MaxValue));
            }

            pos += dataLength;
        }

        return null;
    }

    /// <summary>跳过一段 DNS 名字（支持 0xC0 压缩指针），成功时 pos 指向名字之后。</summary>
    private static bool TrySkipName(byte[] data, ref int pos)
    {
        int guard = 0;
        while (pos < data.Length && guard++ < 128)
        {
            byte length = data[pos];
            if (length == 0)
            {
                pos++;
                return true;
            }

            if ((length & 0xC0) == 0xC0)
            {
                pos += 2;
                return pos <= data.Length;
            }

            if ((length & 0xC0) != 0)
            {
                return false;
            }

            pos += 1 + length;
            if (pos > data.Length)
            {
                return false;
            }
        }

        return false;
    }

    private bool TryGetCached(string name, out IPAddress? address)
    {
        address = null;
        if (_cacheSeconds <= 0 || !_cache.TryGetValue(name, out CacheEntry? entry))
        {
            return false;
        }

        if (entry.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            _cache.TryRemove(name, out _);
            return false;
        }

        address = entry.Address;
        return true;
    }

    private void Cache(string name, IPAddress address, int ttlSeconds)
    {
        if (_cacheSeconds <= 0)
        {
            return;
        }

        // 实际 TTL 与配置上限取小值；TTL 缺失时按上限缓存
        int effectiveSeconds = ttlSeconds > 0 ? Math.Min(ttlSeconds, _cacheSeconds) : _cacheSeconds;
        if (effectiveSeconds <= 0)
        {
            return;
        }

        if (_cache.Count >= MaxCacheEntries && !_cache.ContainsKey(name))
        {
            EvictForCapacity();
        }

        _cache[name] = new CacheEntry(address, DateTimeOffset.UtcNow.AddSeconds(effectiveSeconds));
    }

    /// <summary>腾出容量：先清掉已过期的条目，仍然超限就整份清空（缓存丢了只是多解析几次）。</summary>
    private void EvictForCapacity()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (KeyValuePair<string, CacheEntry> pair in _cache)
        {
            if (pair.Value.ExpiresAt <= now)
            {
                _cache.TryRemove(pair.Key, out _);
            }
        }

        if (_cache.Count >= MaxCacheEntries)
        {
            _cache.Clear();
        }
    }

    private static ushort NextQueryId()
    {
        int value = Interlocked.Increment(ref _queryId) & 0xFFFF;
        return (ushort)(value == 0 ? 1 : value);
    }

    private sealed record CacheEntry(IPAddress Address, DateTimeOffset ExpiresAt);
}
