namespace AutoLoginNet.Services;

/// <summary>命令行参数的构造与转义辅助。</summary>
public static class NetUtils
{
    /// <summary>用双引号包裹参数，并转义内部引号。</summary>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (value.Length >= 2 && value.StartsWith('"') && value.EndsWith('"'))
        {
            return value;
        }

        string escaped = value.Replace("\"", "\\\"", StringComparison.Ordinal);

        // 参数以反斜杠结尾时，Windows 命令行会把结尾反斜杠与闭合引号一起当成转义序列，
        // 引号被吞掉后参数就错了（例如 "C:\foo\" 变成 "C:\foo）。按惯例再补一个反斜杠。
        if (escaped.EndsWith('\\'))
        {
            escaped += "\\";
        }

        return "\"" + escaped + "\"";
    }
}
