using System.Buffers.Binary;
using System.Text;

namespace AutoLoginNet.SniFix;

/// <summary>从 ClientHello 中解析出的 SNI 信息。</summary>
/// <param name="HostName">SNI 主机名（保持原始大小写）。</param>
/// <param name="NameOffsetInHandshake">域名在 handshake 内容中的偏移（不含 4 字节 handshake 头）。</param>
/// <param name="NameLength">域名的字节数。</param>
public sealed record SniInfo(string HostName, int NameOffsetInHandshake, int NameLength);

/// <summary>
/// ClientHello 的 SNI 解析器。按 TLS 结构逐字节定位 server_name 扩展，
/// 不做字符串搜索，避免 32 字节随机数或其它扩展里恰好出现域名时误判。
/// </summary>
public static class ClientHelloSni
{
    /// <summary>handshake 类型：ClientHello。</summary>
    private const byte HandshakeTypeClientHello = 0x01;

    /// <summary>handshake 头长度：类型 1 字节 + 长度 3 字节。</summary>
    private const int HandshakeHeaderLength = 4;

    /// <summary>ClientHello 的 version 2 字节与 random 32 字节。</summary>
    private const int VersionAndRandomLength = 34;

    /// <summary>server_name 扩展的类型号。</summary>
    private const ushort ServerNameExtensionType = 0x0000;

    /// <summary>server_name 扩展里 host_name 的类型号。</summary>
    private const byte HostNameType = 0x00;

    /// <summary>域名最大长度（DNS 名字节数上限）。</summary>
    private const int MaxHostNameLength = 255;

    /// <summary>
    /// 尝试从一条 handshake 消息（含 4 字节 handshake 头）里解析 SNI。
    /// 结构非法、被截断、没有 server_name 扩展时一律返回 null，绝不抛异常。
    /// </summary>
    /// <param name="handshakePayload">
    /// ClientHello handshake 消息：首字节是 handshake 类型 0x01，随后是 3 字节长度。
    /// </param>
    public static SniInfo? TryParse(ReadOnlySpan<byte> handshakePayload)
    {
        try
        {
            // 最短结构：handshake 头 4 + version 2 + random 32 + session_id 长度 1
            if (handshakePayload.Length < HandshakeHeaderLength + VersionAndRandomLength + 1)
            {
                return null;
            }

            if (handshakePayload[0] != HandshakeTypeClientHello)
            {
                return null;
            }

            int bodyLength = (handshakePayload[1] << 16) | (handshakePayload[2] << 8) | handshakePayload[3];
            int bodyEnd = Math.Min(handshakePayload.Length, HandshakeHeaderLength + bodyLength);

            // 跳过 version 与 random，读 session_id
            int pos = HandshakeHeaderLength + VersionAndRandomLength;
            if (pos >= bodyEnd)
            {
                return null;
            }

            int sessionIdLength = handshakePayload[pos];
            pos += 1 + sessionIdLength;
            if (pos + 2 > bodyEnd)
            {
                return null;
            }

            // 跳过 cipher_suites
            int cipherSuitesLength = BinaryPrimitives.ReadUInt16BigEndian(handshakePayload.Slice(pos, 2));
            pos += 2 + cipherSuitesLength;
            if (pos + 1 > bodyEnd)
            {
                return null;
            }

            // 跳过 compression_methods
            int compressionMethodsLength = handshakePayload[pos];
            pos += 1 + compressionMethodsLength;
            if (pos + 2 > bodyEnd)
            {
                return null;
            }

            // 扩展块：2 字节总长度，随后是若干「类型 2 + 长度 2 + 内容」
            int extensionsLength = BinaryPrimitives.ReadUInt16BigEndian(handshakePayload.Slice(pos, 2));
            pos += 2;
            int extensionsEnd = Math.Min(bodyEnd, pos + extensionsLength);

            while (pos + 4 <= extensionsEnd)
            {
                ushort extensionType = BinaryPrimitives.ReadUInt16BigEndian(handshakePayload.Slice(pos, 2));
                int extensionLength = BinaryPrimitives.ReadUInt16BigEndian(handshakePayload.Slice(pos + 2, 2));
                int extensionBodyStart = pos + 4;
                int extensionBodyEnd = extensionBodyStart + extensionLength;

                if (extensionBodyEnd > extensionsEnd)
                {
                    // 扩展长度越过扩展块边界，结构非法
                    return null;
                }

                if (extensionType == ServerNameExtensionType)
                {
                    SniInfo? info = ParseServerNameExtension(handshakePayload, extensionBodyStart, extensionBodyEnd);
                    if (info is not null)
                    {
                        return info;
                    }
                }

                pos = extensionBodyEnd;
            }

            return null;
        }
        catch (Exception)
        {
            // 解析器遇到任何意外都必须返回 null：调用方按「没有 SNI」处理
            return null;
        }
    }

    /// <summary>解析 server_name 扩展体，取第一项 host_name。</summary>
    private static SniInfo? ParseServerNameExtension(ReadOnlySpan<byte> payload, int bodyStart, int bodyEnd)
    {
        if (bodyStart + 2 > bodyEnd)
        {
            return null;
        }

        // 扩展体开头是 2 字节的服务器名列表长度
        int listLength = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(bodyStart, 2));
        int listEnd = Math.Min(bodyEnd, bodyStart + 2 + listLength);
        int pos = bodyStart + 2;

        while (pos + 3 <= listEnd)
        {
            byte nameType = payload[pos];
            int nameLength = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(pos + 1, 2));
            int nameStart = pos + 3;

            if (nameStart + nameLength > listEnd)
            {
                // 名字长度超出列表边界，结构非法
                return null;
            }

            if (nameType == HostNameType)
            {
                if (nameLength is 0 or > MaxHostNameLength)
                {
                    return null;
                }

                string hostName = Encoding.ASCII.GetString(payload.Slice(nameStart, nameLength));
                if (!IsValidHostName(hostName))
                {
                    return null;
                }

                return new SniInfo(hostName, nameStart - HandshakeHeaderLength, nameLength);
            }

            pos = nameStart + nameLength;
        }

        return null;
    }

    /// <summary>校验域名只含合法字符，避免把二进制垃圾当成域名转发。</summary>
    private static bool IsValidHostName(string hostName)
    {
        if (hostName.Length == 0 || hostName.Length > MaxHostNameLength)
        {
            return false;
        }

        foreach (char c in hostName)
        {
            bool allowed = (c >= 'a' && c <= 'z')
                || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9')
                || c == '-'
                || c == '.';
            if (!allowed)
            {
                return false;
            }
        }

        return true;
    }
}
