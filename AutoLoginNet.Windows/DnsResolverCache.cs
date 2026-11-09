using System.Runtime.InteropServices;

namespace AutoLoginNet.Windows;

/// <summary>
/// DNS 客户端解析缓存的刷新入口。
/// <para>
/// hosts 改完不刷缓存，进程里已经缓存过的 A/AAAA 记录还会继续被用一段时间，
/// 表现就是「hosts 明明写对了，客户端却仍然连原来的地址」，SNI 修复看起来完全没生效。
/// 刷新的是系统级缓存，提权子命令刷一次全机生效。
/// </para>
/// </summary>
public static class DnsResolverCache
{
    /// <summary>刷新 DNS 客户端解析缓存；失败只忽略，不影响 hosts 写入结果。</summary>
    public static void Flush()
    {
        try
        {
            DnsFlushResolverCache();
        }
        catch
        {
            // dnsapi.dll 不可用、DNS 客户端服务被停用等极端情况下刷新会失败，这不影响 hosts 本身
        }
    }

    [DllImport("dnsapi.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DnsFlushResolverCache();
}
