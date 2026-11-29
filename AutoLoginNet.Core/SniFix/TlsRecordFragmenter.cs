namespace AutoLoginNet.SniFix;

/// <summary>
/// TLS 记录分片器：把 ClientHello 的 SNI 域名从正中间切成两条合法的 TLS Record。
/// 两条 Record 之间必然夹着 5 字节 record 头，只做 TCP 流重组的检测设备就拼不出完整域名。
/// </summary>
public static class TlsRecordFragmenter
{
    /// <summary>TLS record 头长度：类型 1 + 版本 2 + 长度 2。</summary>
    public const int RecordHeaderLength = 5;

    /// <summary>单条 TLS record 允许的最大明文长度。</summary>
    public const int MaxRecordPayload = 16384;

    /// <summary>record 类型：handshake。</summary>
    private const byte HandshakeContentType = 0x16;

    /// <summary>handshake 头长度：类型 1 + 长度 3。</summary>
    private const int HandshakeHeaderLength = 4;

    /// <summary>SNI 太短（少于 4 字节）时分片没有意义。</summary>
    private const int MinSniNameLength = 4;

    /// <summary>
    /// 判断 5 字节 record 头是否像 TLS 握手记录。
    /// 只做最小判断（类型 0x16、版本主号 0x03），具体结构由后续解析校验。
    /// </summary>
    public static bool LooksLikeTlsHandshake(ReadOnlySpan<byte> header)
        => header.Length >= RecordHeaderLength
            && header[0] == HandshakeContentType
            && header[1] == 0x03;

    /// <summary>读取 record 头里的载荷长度；头不足 5 字节时返回 -1。</summary>
    public static int ReadPayloadLength(ReadOnlySpan<byte> header)
    {
        if (header.Length < RecordHeaderLength)
        {
            return -1;
        }

        return (header[3] << 8) | header[4];
    }

    // 2026-11-29：生产代码零引用（仅单元测试使用），按要求注释保留，需要时取消注释即可。
    //     /// <summary>
    //     /// 尝试把一条完整的 TLS record（5 字节头 + ClientHello 载荷）切成两条 record。
    //     /// 切点在域名正中间：split = 域名在载荷内的偏移 + 域名长度 / 2。
    //     /// 不是 ClientHello、没有 SNI、域名短于 4 字节或结构非法时返回 null。
    //     /// </summary>
    //     public static byte[]? TryFragment(ReadOnlySpan<byte> record)
    //     {
    //         if (record.Length < RecordHeaderLength || !LooksLikeTlsHandshake(record))
    //         {
    //             return null;
    //         }
    //
    //         int payloadLength = ReadPayloadLength(record);
    //         if (payloadLength <= 0 || payloadLength > MaxRecordPayload)
    //         {
    //             return null;
    //         }
    //
    //         if (record.Length < RecordHeaderLength + payloadLength)
    //         {
    //             return null;
    //         }
    //
    //         ReadOnlySpan<byte> payload = record.Slice(RecordHeaderLength, payloadLength);
    //         return TryFragmentHandshake(record[1], record[2], payload);
    //     }

    /// <summary>
    /// 把完整的 ClientHello handshake 数据（可来自多条 record 的拼接）切成两条 record。
    /// 切点仍在域名正中间，<paramref name="handshakePayload"/> 需包含 4 字节 handshake 头。
    /// </summary>
    /// <param name="versionMajor">原 record 的版本主号。</param>
    /// <param name="versionMinor">原 record 的版本次号。</param>
    /// <param name="handshakePayload">完整的 ClientHello handshake 消息。</param>
    public static byte[]? TryFragmentHandshake(byte versionMajor, byte versionMinor, ReadOnlySpan<byte> handshakePayload)
    {
        SniInfo? sni = ClientHelloSni.TryParse(handshakePayload);
        if (sni is null || sni.NameLength < MinSniNameLength)
        {
            return null;
        }

        // SniInfo 的偏移不含 handshake 头，换算到 handshake 数据内的实际位置
        int split = HandshakeHeaderLength + sni.NameOffsetInHandshake + sni.NameLength / 2;
        if (split <= 0 || split >= handshakePayload.Length)
        {
            return null;
        }

        byte[] first = BuildRecord(versionMajor, versionMinor, handshakePayload.Slice(0, split));
        byte[] second = BuildRecord(versionMajor, versionMinor, handshakePayload.Slice(split));

        byte[] result = new byte[first.Length + second.Length];
        first.CopyTo(result, 0);
        second.CopyTo(result, first.Length);
        return result;
    }

    /// <summary>构造一条 handshake record。</summary>
    private static byte[] BuildRecord(byte versionMajor, byte versionMinor, ReadOnlySpan<byte> payload)
    {
        byte[] record = new byte[RecordHeaderLength + payload.Length];
        record[0] = HandshakeContentType;
        record[1] = versionMajor;
        record[2] = versionMinor;
        record[3] = (byte)(payload.Length >> 8);
        record[4] = (byte)(payload.Length & 0xFF);
        payload.CopyTo(record.AsSpan(RecordHeaderLength));
        return record;
    }
}
