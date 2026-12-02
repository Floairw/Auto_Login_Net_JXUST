namespace AutoLoginNet.Diagnostics;

/// <summary>日志级别。</summary>
public enum LogLevel
{
    Debug,
    Info,
    Warning,
    Error,
}

/// <summary>一条日志记录。</summary>
/// <param name="Timestamp">记录时间（本地时区偏移）。</param>
/// <param name="Level">级别。</param>
/// <param name="Category">来源分类，例如「网络」「登录」「开机自启」。</param>
/// <param name="Message">已脱敏的消息正文。</param>
public sealed record LogEntry(DateTimeOffset Timestamp, LogLevel Level, string Category, string Message)
{
    /// <summary>用于日志文件与界面展示的格式：时间 [级别] (分类) 消息。</summary>
    /// <remarks>
    /// 固定用不变文化格式化：读取端按 <c>yyyy-MM-dd HH:mm:ss</c> + InvariantCulture 解析，
    /// 若写入跟随系统区域（例如使用佛历的区域），写出来的年份与读取端对不上，历史日志会读不回来。
    /// </remarks>
    public string ToDisplayString()
        => string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{Timestamp:yyyy-MM-dd HH:mm:ss} [{Level}] ({Category}) {Message}");
}
