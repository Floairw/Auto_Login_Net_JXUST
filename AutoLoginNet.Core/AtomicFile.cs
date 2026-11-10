namespace AutoLoginNet;

/// <summary>原子写文件：先写同目录临时文件再替换，避免中途崩溃留下半截内容。</summary>
internal static class AtomicFile
{
    /// <summary>把内容原子写入目标路径（必要时先创建上级目录）。</summary>
    public static void WriteAllText(string path, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // 临时文件名带 GUID：同一目标被并发写入时各自写自己的临时文件，不会互相截断；
        // 最后一次改名胜出，目标文件要么是旧内容、要么是新内容，不会出现半截 JSON。
        string temp = $"{path}.tmp.{Guid.NewGuid():N}";
        try
        {
            File.WriteAllText(temp, content);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temp);
            }
            catch
            {
                // 临时文件残留不影响目标文件，交给后续清理
            }

            throw;
        }
    }
}
