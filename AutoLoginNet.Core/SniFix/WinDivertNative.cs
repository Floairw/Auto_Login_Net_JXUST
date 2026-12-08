using System.Runtime.InteropServices;

namespace AutoLoginNet.SniFix;

/// <summary>
/// WinDivert 的原生接口声明。
/// <para>
/// WinDivert 在内核网络层拦截报文，绕开应用层无法处理的封锁（UU 的私有协议与 UDP 节点探测）。
/// 驱动由 dll 同目录的 WinDivert64.sys 提供，首次调用 <see cref="Open"/> 时自动安装，
/// 需要管理员权限；进程退出时最后关闭的句柄会卸载驱动服务。
/// </para>
/// </summary>
internal static class WinDivertNative
{
    /// <summary>网络层：能看到进出的全部 IP 报文。</summary>
    public const int LayerNetwork = 0;

    /// <summary>打开失败时返回的句柄值。</summary>
    public static readonly IntPtr InvalidHandle = new(-1);

    /// <summary>
    /// 包地址结构的字节数，与 WinDivert 2.2 的 <c>WINDIVERT_ADDRESS</c> 一致：
    /// 8（Timestamp）+ 4（标志位域）+ 4（Reserved2）+ 64（层数据联合体）。
    /// <para>
    /// 必须按整个结构体分配：WinDivert 收到的是 <c>WINDIVERT_ADDRESS*</c>，没有长度参数，
    /// 它按自己那边的 sizeof 写回；按网络层实际用到的 24 字节分配会越界写坏原生堆。
    /// </para>
    /// </summary>
    public const int AddressSize = 80;

    [DllImport("WinDivert.dll", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    public static extern IntPtr WinDivertOpen(
        [MarshalAs(UnmanagedType.LPStr)] string filter,
        int layer,
        short priority,
        ulong flags);

    [DllImport("WinDivert.dll", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WinDivertRecv(
        IntPtr handle,
        byte[] packet,
        uint packetLength,
        out uint recvLength,
        IntPtr address);

    [DllImport("WinDivert.dll", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WinDivertSend(
        IntPtr handle,
        byte[] packet,
        uint packetLength,
        out uint sendLength,
        IntPtr address);

    [DllImport("WinDivert.dll", CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WinDivertClose(IntPtr handle);

    /// <summary>
    /// 报文地址。字段顺序必须与 WinDivert 的定义一致：
    /// Timestamp、32 位标志位域、Reserved2、层数据联合体（网络层是 IfIdx + SubIfIdx）。
    /// <para>
    /// 标志位域在原生侧是 <c>UINT32</c> 位域：Layer:8、Event:8、Sniffed/Outbound/Loopback/
    /// Impostor/IPv6/IPChecksum/TCPChecksum/UDPChecksum 各 1 位、Reserved1:8，正好占满一个
    /// 32 位单元；后面的 <c>UINT32 Reserved2</c> 是普通字段，不属于位域。
    /// </para>
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Size = AddressSize)]
    internal struct Address
    {
        /// <summary>标志位：IP 校验和需要重算。</summary>
        public const uint FlagIpChecksum = 1U << 21;

        /// <summary>标志位：TCP 校验和需要重算。</summary>
        public const uint FlagTcpChecksum = 1U << 22;

        /// <summary>标志位：UDP 校验和需要重算。</summary>
        public const uint FlagUdpChecksum = 1U << 23;

        public long Timestamp;
        public uint Flags;
        public uint Reserved2;
        public uint IfIndex;
        public uint SubIfIndex;

        public static Address Read(IntPtr pointer) => Marshal.PtrToStructure<Address>(pointer);

        public void Write(IntPtr pointer) => Marshal.StructureToPtr(this, pointer, false);
    }
}
