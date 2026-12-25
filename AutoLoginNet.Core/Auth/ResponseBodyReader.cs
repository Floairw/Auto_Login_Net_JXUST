using System.Text;

namespace AutoLoginNet.Auth;

/// <summary>
/// 认证/注销响应正文的受限读取。
/// <para>
/// 内网被劫持或门户异常时可能返回超大响应，直接 ReadAsStringAsync 会按响应长度分配内存，
/// 足以把客户端拖到 OOM；因此统一截断到固定上限，并只多读 1 字节用于判断是否超限。
/// </para>
/// </summary>
internal static class ResponseBodyReader
{
    /// <summary>响应读取上限（64 KB）。</summary>
    internal const int MaxBytes = 64 * 1024;

    /// <summary>
    /// 读取响应正文；编码优先取响应头 charset，缺失、未知或本进程不支持时回退 UTF-8，
    /// 不能因为响应头异常让登录/注销流程失败。
    /// </summary>
    /// <param name="response">HTTP 响应。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>正文内容，以及是否因超过上限被截断。</returns>
    internal static async Task<(string Body, bool Truncated)> ReadAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        HttpContent? httpContent = response.Content;
        if (httpContent is null)
        {
            return (string.Empty, false);
        }

        Encoding encoding = ResolveEncoding(httpContent.Headers.ContentType?.CharSet);

        // 多读 1 字节只为判断是否超限，无需把剩余响应全部读入内存
        byte[] buffer = new byte[MaxBytes + 1];
        int total = 0;

        using Stream stream = await httpContent.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        while (total < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        bool truncated = total > MaxBytes;
        int length = truncated ? MaxBytes : total;
        return (encoding.GetString(buffer, 0, length), truncated);
    }

    /// <summary>
    /// 解析响应 charset。旧代码页（如 gbk）由已注册的 CodePages 提供程序解析，未知编码回退 UTF-8，
    /// 避免异常响应头把流程带崩。
    /// </summary>
    private static Encoding ResolveEncoding(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
        {
            return Encoding.UTF8;
        }

        EncodingCompatibility.EnsureRegistered();

        try
        {
            return Encoding.GetEncoding(charset.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return Encoding.UTF8;
        }
    }
}
