using System.Runtime.InteropServices;

// WinDivert 协议伪装层（UU 加速器在校园网下的三层封锁绕过，详见 docs/uu-blocking-bypass.md）
// 1) TCP：UU 私有协议首包按小段拆分重排（绕过按内容匹配的 RST）
// 2) UDP：UU 节点探测包翻转末字节（长度不变，绕过 DPI 特征匹配，入站再翻回来）
// 用法: wd_poc <tcpChunk> <tcpDelayMs> <udpPort> <tcpPorts>

int chunkSize = args.Length > 0 ? int.Parse(args[0]) : 10;
int delayMs = args.Length > 1 ? int.Parse(args[1]) : 15;
int udpPort = args.Length > 2 ? int.Parse(args[2]) : 9999;
string tcpPorts = args.Length > 3 ? args[3] : "8764,8080";
// UDP payload 末字节翻转用的掩码（只翻最低位，保证长度不变）
const byte FlipMask = 0xFF;

// UU 私有协议除了 8764/8080，还有直接跑在 443 上的服务器 IP
string[] uuHostIps = { "42.186.111.140", "42.186.111.111", "42.186.78.193", "42.186.225.91", "42.186.118.60", "59.111.44.23" };
string ipPart = string.Join(" or ", uuHostIps.Select(ip => "ip.DstAddr == " + ip));
string outFilter = "outbound and not impostor and ((tcp and tcp.PayloadLength > 0 and (" +
    string.Join(" or ", tcpPorts.Split(',').Select(p => "tcp.DstPort == " + p.Trim())) +
    " or (tcp.DstPort == 443 and (" + ipPart + ")))) or (udp and udp.DstPort == " + udpPort + " and udp.PayloadLength > 0))";
string inFilter = "inbound and udp and udp.SrcPort == " + udpPort;

string logPath = Path.Combine(AppContext.BaseDirectory, "poc.log");
using var logWriter = new StreamWriter(logPath, append: false) { AutoFlush = true };
void Log(string msg)
{
    try { logWriter.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff") + " " + msg); } catch { }
}
AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("UNHANDLED: " + e.ExceptionObject);
AppDomain.CurrentDomain.ProcessExit += (_, _) => Log("PROCESS-EXIT");

Log("outFilter: " + outFilter);
Log("inFilter: " + inFilter);
Log($"tcpChunk={chunkSize} tcpDelay={delayMs}ms udpPort={udpPort} flipMask=0x{FlipMask:X2}");

IntPtr hOut, hIn;
try
{
    hOut = WinDivertNative.WinDivertOpen(outFilter, 0, 0, 0);
    hIn = WinDivertNative.WinDivertOpen(inFilter, 0, 0, 0);
}
catch (Exception ex)
{
    Log("WinDivertOpen threw: " + ex);
    return;
}

if (hOut == IntPtr.Zero || hOut == new IntPtr(-1) || hIn == IntPtr.Zero || hIn == new IntPtr(-1))
{
    Log($"WinDivertOpen failed out={hOut} in={hIn} err={Marshal.GetLastWin32Error()}");
    return;
}
Log("WinDivert opened (out+in)");

var tcpSeen = new HashSet<string>();
int tcpSplit = 0, udpOut = 0, udpIn = 0;

// 入站线程：把出站时翻转的末字节翻回来
var inThread = new Thread(() =>
{
    byte[] buf = new byte[65535];
    IntPtr addr = Marshal.AllocHGlobal(64);
    try
    {
        while (true)
        {
            uint len;
            if (!WinDivertNative.WinDivertRecv(hIn, buf, (uint)buf.Length, out len, addr)) break;
            int total = (int)len;
            int ipHeaderLen = (buf[0] & 0x0F) * 4;
            int udpOffset = ipHeaderLen;
            int payloadOffset = udpOffset + 8;
            int payloadLen = total - payloadOffset;

            // filter 已按源端口过滤，这里再兜一层：太短的包不处理（翻转末字节需要至少 1 字节）
            if (payloadLen < 1) { Inject(hIn, buf, len, addr); continue; }

            // 把出站时翻转的字节翻回来，恢复服务器 echo 的原始内容
            byte[] pkt = new byte[total];
            Array.Copy(buf, 0, pkt, 0, total);
            pkt[payloadOffset + payloadLen - 1] ^= FlipMask;
            Inject(hIn, pkt, (uint)pkt.Length, addr);
            udpIn++;
            if (udpIn <= 30 || udpIn % 100 == 0)
            {
                Log($"udp-in  #{udpIn} {payloadLen}B 还原末字节");
            }
        }
    }
    catch (Exception ex) { Log("in-thread: " + ex.Message); }
    finally { Marshal.FreeHGlobal(addr); }
}) { IsBackground = true };
inThread.Start();

// 出站主循环
byte[] buffer = new byte[65535];
IntPtr addrBuf = Marshal.AllocHGlobal(64);
try
{
    while (true)
    {
        uint recvLen;
        if (!WinDivertNative.WinDivertRecv(hOut, buffer, (uint)buffer.Length, out recvLen, addrBuf))
        {
            Log("recv error " + Marshal.GetLastWin32Error());
            break;
        }

        int total = (int)recvLen;
        int ipHeaderLen = (buffer[0] & 0x0F) * 4;
        byte protocol = buffer[9];

        if (protocol == 17)  // UDP
        {
            int udpOffset = ipHeaderLen;
            int payloadOffset = udpOffset + 8;
            int payloadLen = total - payloadOffset;
            if (payloadLen <= 0) { Inject(hOut, buffer, recvLen, addrBuf); continue; }

            // 不改长度、不插前缀：只翻转最后一个字节，破坏 DPI 的前 6 字节特征匹配。
            // 长度不变的好处是系统/防火墙的 UDP 连接跟踪仍然有效，回包不会被丢弃。
            byte[] pkt = new byte[total];
            Array.Copy(buffer, 0, pkt, 0, total);
            pkt[payloadOffset + payloadLen - 1] ^= FlipMask;
            Inject(hOut, pkt, (uint)pkt.Length, addrBuf);
            udpOut++;
            if (udpOut <= 30 || udpOut % 100 == 0)
            {
                Log($"udp-out #{udpOut} dst={buffer[16]}.{buffer[17]}.{buffer[18]}.{buffer[19]} payload={payloadLen}B 翻转末字节");
            }
            continue;
        }

        // TCP
        int tcpOffset = ipHeaderLen;
        if (total < tcpOffset + 20) { Inject(hOut, buffer, recvLen, addrBuf); continue; }
        int dstPort = (buffer[tcpOffset + 2] << 8) | buffer[tcpOffset + 3];
        int srcPort = (buffer[tcpOffset] << 8) | buffer[tcpOffset + 1];
        uint seq = (uint)((buffer[tcpOffset + 4] << 24) | (buffer[tcpOffset + 5] << 16) | (buffer[tcpOffset + 6] << 8) | buffer[tcpOffset + 7]);
        int tcpPayloadLen = total - tcpOffset - ((buffer[tcpOffset + 12] >> 4) * 4);
        if (tcpPayloadLen <= 0) { Inject(hOut, buffer, recvLen, addrBuf); continue; }

        uint dstIp = BitConverter.ToUInt32(buffer, 16);
        string key = srcPort + "-" + dstIp + "-" + dstPort;
        if (!tcpSeen.Add(key)) { Inject(hOut, buffer, recvLen, addrBuf); continue; }

        int payloadOffsetTcp = total - tcpPayloadLen;
        Log($"TCP first packet {srcPort}->{dstPort} payload={tcpPayloadLen} seq={seq}");
        try
        {
            for (int off = 0; off < tcpPayloadLen; off += chunkSize)
            {
                int len = Math.Min(chunkSize, tcpPayloadLen - off);
                byte[] pkt = new byte[payloadOffsetTcp + len];
                Array.Copy(buffer, 0, pkt, 0, payloadOffsetTcp);
                Array.Copy(buffer, payloadOffsetTcp + off, pkt, payloadOffsetTcp, len);
                pkt[2] = (byte)(pkt.Length >> 8);
                pkt[3] = (byte)(pkt.Length & 0xFF);
                uint newSeq = seq + (uint)off;
                pkt[tcpOffset + 4] = (byte)(newSeq >> 24);
                pkt[tcpOffset + 5] = (byte)(newSeq >> 16);
                pkt[tcpOffset + 6] = (byte)(newSeq >> 8);
                pkt[tcpOffset + 7] = (byte)newSeq;
                Inject(hOut, pkt, (uint)pkt.Length, addrBuf);
                if (delayMs > 0 && off + len < tcpPayloadLen) Thread.Sleep(delayMs);
            }
            tcpSplit++;
            Log($"    TCP split {tcpPayloadLen}B -> {(tcpPayloadLen + chunkSize - 1) / chunkSize} chunks");
        }
        catch (Exception ex)
        {
            Log("    split error: " + ex.Message);
            Inject(hOut, buffer, recvLen, addrBuf);
        }
    }
}
finally
{
    WinDivertNative.WinDivertClose(hOut);
    WinDivertNative.WinDivertClose(hIn);
    Marshal.FreeHGlobal(addrBuf);
    Log($"done: tcpSplit={tcpSplit} udpOut={udpOut} udpIn={udpIn}");
}

void Inject(IntPtr h, byte[] pkt, uint len, IntPtr addr)
{
    WdAddress a = Marshal.PtrToStructure<WdAddress>(addr);
    // bit21=IPChecksum, bit22=TCPChecksum, bit23=UDPChecksum
    a.Flags |= 1UL << 21;
    byte proto = pkt.Length > 9 ? pkt[9] : (byte)0;
    if (proto == 6)
    {
        a.Flags |= 1UL << 22;
    }
    else if (proto == 17)
    {
        // 校验和已显式置 0（IPv4 不校验）时，不要标志 WinDivert 重算
        int ipHdrLen = (pkt[0] & 0x0F) * 4;
        bool zeroChecksum = pkt.Length > ipHdrLen + 7 && pkt[ipHdrLen + 6] == 0 && pkt[ipHdrLen + 7] == 0;
        if (!zeroChecksum)
        {
            a.Flags |= 1UL << 23;
        }
    }

    Marshal.StructureToPtr(a, addr, false);
    uint sent;
    if (!WinDivertNative.WinDivertSend(h, pkt, len, out sent, addr))
    {
        Log("send error " + Marshal.GetLastWin32Error());
    }
}

[StructLayout(LayoutKind.Sequential, Size = 32)]
struct WdAddress
{
    public long Timestamp;
    public ulong Flags;
    public uint IfIdx;
    public uint SubIfIdx;
    public uint Reserved2;
}

static class WinDivertNative
{
    [DllImport("WinDivert.dll", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    public static extern IntPtr WinDivertOpen([MarshalAs(UnmanagedType.LPStr)] string filter, int layer, short priority, ulong flags);

    [DllImport("WinDivert.dll", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    public static extern bool WinDivertRecv(IntPtr handle, byte[] pPacket, uint packetLen, out uint recvLen, IntPtr pAddr);

    [DllImport("WinDivert.dll", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    public static extern bool WinDivertSend(IntPtr handle, byte[] pPacket, uint packetLen, out uint sendLen, IntPtr pAddr);

    [DllImport("WinDivert.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern bool WinDivertClose(IntPtr handle);
}
