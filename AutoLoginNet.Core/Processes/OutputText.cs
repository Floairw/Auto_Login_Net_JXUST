namespace AutoLoginNet.Processes;

/// <summary>把外部命令的输出整理成适合写日志的一行。</summary>
internal static class OutputText
{
    /// <summary>取第一行；空白输入返回「(无输出)」，避免把多行堆栈塞进一条日志。</summary>
    public static string FirstLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "(无输出)";
        }

        string trimmed = text.Trim();
        int newline = trimmed.IndexOf('\n');
        return newline < 0 ? trimmed : trimmed[..newline].Trim();
    }
}
