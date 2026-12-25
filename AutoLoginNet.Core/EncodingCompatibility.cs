using System.Text;

namespace AutoLoginNet;

/// <summary>
/// 旧代码页（GBK、系统 ANSI 等）的注册入口。
/// <para>
/// .NET 默认只自带 Unicode 编码；不注册 CodePages 提供程序时 <see cref="Encoding.GetEncoding(int)"/>
/// 取代码页 0（系统 ANSI）或 gbk 会失败，进程输出与 HTTP 响应中的中文就会被错误回退成 UTF-8。
/// </para>
/// </summary>
internal static class EncodingCompatibility
{
    /// <summary>注册 CodePages 提供程序；类型初始化由运行时保证只执行一次且线程安全。</summary>
    static EncodingCompatibility()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>触发静态构造，确保旧代码页已可用；可在每次解析前安全调用。</summary>
    internal static void EnsureRegistered()
    {
    }
}
