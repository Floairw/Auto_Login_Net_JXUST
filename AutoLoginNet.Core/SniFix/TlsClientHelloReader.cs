using System.Net.Sockets;

namespace AutoLoginNet.SniFix;

/// <summary>首包读取结果的状态。</summary>
public enum ClientHelloReadStatus
{
    /// <summary>读到了一条合法的 TLS 握手记录。</summary>
    Ok,

    /// <summary>客户端在首包读完前断开。</summary>
    Closed,

    /// <summary>首包不是 TLS 握手记录（类型不是 0x16 或主版本不是 0x03）。</summary>
    NotTlsHandshake,

    /// <summary>TLS 记录头里的长度非法。</summary>
    InvalidLength,

    /// <summary>首条 record 在等待上限内没有读完（对端连上后不发或只发极少量数据）。</summary>
    Timeout
}

/// <summary>客户端 ClientHello 的读取结果。</summary>
/// <param name="Status">读取状态。</param>
/// <param name="FirstByte">首包第一个字节，用于诊断日志。</param>
/// <param name="RawBytes">已从连接读出的全部原始字节（含每条 record 的头），用于原样转发。</param>
/// <param name="HandshakePayload">各条 record 载荷拼接后的 handshake 数据（只保留 handshake 消息本身）。</param>
/// <param name="Sni">解析出的 SNI；没有或结构非法时为 null。</param>
/// <param name="RecordVersionMajor">首条 record 的版本主号，重建 record 时沿用。</param>
/// <param name="RecordVersionMinor">首条 record 的版本次号。</param>
/// <param name="IsHandshakeComplete">是否已经读满整个 handshake 消息。</param>
/// <param name="RecordCount">读了几条 record。</param>
/// <param name="ExtraByteCount">读出的字节里，属于 handshake 之后数据的字节数。</param>
public sealed record ClientHelloReadResult(
    ClientHelloReadStatus Status,
    byte FirstByte,
    byte[] RawBytes,
    byte[] HandshakePayload,
    SniInfo? Sni,
    byte RecordVersionMajor,
    byte RecordVersionMinor,
    bool IsHandshakeComplete,
    int RecordCount,
    int ExtraByteCount);

/// <summary>
/// 读取客户端首个 ClientHello：一条 record 装不下时会把后续 record 的载荷拼起来再解析。
/// 有的客户端会把 ClientHello 拆成多条 TLS Record 发送，只看第一条会解析失败。
/// </summary>
public static class TlsClientHelloReader
{
    /// <summary>最多读取的 record 条数，避免异常客户端把连接拖住。</summary>
    public const int MaxRecords = 8;

    /// <summary>handshake 数据上限（含 4 字节 handshake 头）。</summary>
    public const int MaxHandshakeLength = 65536;

    /// <summary>等待后续 record 出现的时间：数据一般已在缓冲区里，短暂轮询即可。</summary>
    private static readonly TimeSpan NextRecordWait = TimeSpan.FromMilliseconds(1500);

    /// <summary>
    /// 首条 record 的等待上限。客户端连上后一个字节都不发会永久占用一个连接槽位，
    /// 槽位占满后所有接管域名的连接都会被拒绝且不会自愈，因此首包必须有超时。
    /// </summary>
    public static readonly TimeSpan FirstRecordWait = TimeSpan.FromSeconds(5);

    /// <summary>轮询间隔。</summary>
    private const int PollIntervalMilliseconds = 10;

    /// <summary>
    /// 从连接读取首包。只读取解析 ClientHello 所必需的数据，把已读字节一并返回给调用方原样转发。
    /// </summary>
    /// <param name="firstRecordWait">首条 record 的等待上限；测试可传入更短的值。</param>
    public static async Task<ClientHelloReadResult> ReadAsync(
        TcpClient client,
        CancellationToken cancellationToken,
        TimeSpan? firstRecordWait = null)
    {
        ArgumentNullException.ThrowIfNull(client);

        TimeSpan wait = firstRecordWait ?? FirstRecordWait;
        NetworkStream stream = client.GetStream();
        Socket socket = client.Client;
        List<byte> raw = new(2048);
        List<byte> payload = new(2048);

        byte versionMajor = 0;
        byte versionMinor = 0;
        int recordCount = 0;
        int declaredHandshakeLength = 0;
        byte firstByte = 0;

        while (recordCount < MaxRecords && raw.Count < MaxHandshakeLength)
        {
            byte[] header = new byte[TlsRecordFragmenter.RecordHeaderLength];

            if (recordCount > 0 && !await WaitForMoreDataAsync(socket, cancellationToken).ConfigureAwait(false))
            {
                break;
            }

            // 每条 record 单独计时：对端连上后只发半个包头就停住时，无限等待会一直占着连接槽位。
            // 首条给较宽松的上限（客户端可能要等 DNS/连接建立后才发首包），
            // 后续 record 只给短暂的等待——它们通常和首包在同一次写入里到达。
            using CancellationTokenSource recordTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            recordTimeout.CancelAfter(recordCount == 0 ? wait : NextRecordWait);

            CancellationToken readToken = recordTimeout.Token;

            try
            {
                if (!await ReadExactAsync(stream, header, readToken).ConfigureAwait(false))
                {
                    return recordCount == 0
                        ? Build(ClientHelloReadStatus.Closed, firstByte, raw, payload, versionMajor, versionMinor, 0, 0)
                        : Build(ClientHelloReadStatus.Ok, firstByte, raw, payload, versionMajor, versionMinor, recordCount, declaredHandshakeLength);
                }

                if (recordCount == 0)
                {
                    firstByte = header[0];
                    if (!TlsRecordFragmenter.LooksLikeTlsHandshake(header))
                    {
                        return Build(ClientHelloReadStatus.NotTlsHandshake, firstByte, raw, payload, 0, 0, 0, 0);
                    }

                    versionMajor = header[1];
                    versionMinor = header[2];
                }

                int payloadLength = TlsRecordFragmenter.ReadPayloadLength(header);
                if (payloadLength <= 0 || payloadLength > TlsRecordFragmenter.MaxRecordPayload)
                {
                    return recordCount == 0
                        ? Build(ClientHelloReadStatus.InvalidLength, firstByte, raw, payload, versionMajor, versionMinor, 0, 0)
                        : Build(ClientHelloReadStatus.Ok, firstByte, raw, payload, versionMajor, versionMinor, recordCount, declaredHandshakeLength);
                }

                byte[] recordPayload = new byte[payloadLength];
                if (!await ReadExactAsync(stream, recordPayload, readToken).ConfigureAwait(false))
                {
                    return recordCount == 0
                        ? Build(ClientHelloReadStatus.Closed, firstByte, raw, payload, versionMajor, versionMinor, 0, 0)
                        : Build(ClientHelloReadStatus.Ok, firstByte, raw, payload, versionMajor, versionMinor, recordCount, declaredHandshakeLength);
                }

                raw.AddRange(header);
                raw.AddRange(recordPayload);
                payload.AddRange(recordPayload);
                recordCount++;

                if (declaredHandshakeLength == 0 && payload.Count >= 4)
                {
                    declaredHandshakeLength = 4 + ((payload[1] << 16) | (payload[2] << 8) | payload[3]);
                    if (declaredHandshakeLength < 4 || declaredHandshakeLength > MaxHandshakeLength)
                    {
                        // 长度显然不合理：不再继续读，按现有数据尝试解析
                        declaredHandshakeLength = 0;
                        break;
                    }
                }

                if (declaredHandshakeLength > 0 && payload.Count >= declaredHandshakeLength)
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // 等待超时：首条没读完按失败断开；后续 record 超时则用手上已有的数据继续
                // （客户端可能把剩下的 record 稍后才发，原样转发即可）。
                return recordCount == 0
                    ? Build(ClientHelloReadStatus.Timeout, firstByte, raw, payload, versionMajor, versionMinor, 0, 0)
                    : Build(ClientHelloReadStatus.Ok, firstByte, raw, payload, versionMajor, versionMinor, recordCount, declaredHandshakeLength);
            }
        }

        return Build(ClientHelloReadStatus.Ok, firstByte, raw, payload, versionMajor, versionMinor, recordCount, declaredHandshakeLength);
    }

    /// <summary>根据已读数据组装结果。</summary>
    private static ClientHelloReadResult Build(
        ClientHelloReadStatus status,
        byte firstByte,
        List<byte> raw,
        List<byte> payload,
        byte versionMajor,
        byte versionMinor,
        int recordCount,
        int declaredHandshakeLength)
    {
        int handshakeLength = declaredHandshakeLength > 0 ? declaredHandshakeLength : payload.Count;
        int usable = Math.Min(handshakeLength, payload.Count);
        byte[] handshake = payload.GetRange(0, usable).ToArray();
        int extra = payload.Count - usable;
        bool complete = declaredHandshakeLength > 0 && payload.Count >= declaredHandshakeLength;

        SniInfo? sni = handshake.Length > 0 ? ClientHelloSni.TryParse(handshake) : null;

        return new ClientHelloReadResult(
            status,
            firstByte,
            raw.ToArray(),
            handshake,
            sni,
            versionMajor,
            versionMinor,
            complete,
            recordCount,
            extra);
    }

    /// <summary>等待后续 record 到达；超过等待时间仍没有数据返回 false。</summary>
    private static async Task<bool> WaitForMoreDataAsync(Socket socket, CancellationToken cancellationToken)
    {
        long deadline = Environment.TickCount64 + (long)NextRecordWait.TotalMilliseconds;
        while (true)
        {
            try
            {
                if (socket.Available > 0)
                {
                    return true;
                }
            }
            catch (Exception)
            {
                return false;
            }

            if (Environment.TickCount64 >= deadline)
            {
                return false;
            }

            await Task.Delay(PollIntervalMilliseconds, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>读满指定字节数；对端提前关闭时返回 false。</summary>
    private static async Task<bool> ReadExactAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.Slice(total), cancellationToken).ConfigureAwait(false);
            if (read <= 0)
            {
                return false;
            }

            total += read;
        }

        return true;
    }
}
