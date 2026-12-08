using System.Text;

namespace AutoLoginNet;

/// <summary>原子写文件：先写同目录临时文件再替换，避免中途崩溃留下半截内容。</summary>
/// <remarks>公开给展示层复用：界面保存配置与快照时同样要求「要么旧内容、要么新内容」。</remarks>
public static class AtomicFile
{
    /// <summary>不带 BOM 的 UTF-8：与 File.WriteAllText 的默认编码一致。</summary>
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>临时文件超过这个时长才算残留：并发写入者正在用的临时文件是新的。</summary>
    private static readonly TimeSpan StaleTempAge = TimeSpan.FromHours(1);

    /// <summary>把内容原子写入目标路径（必要时先创建上级目录）。</summary>
    public static void WriteAllText(string path, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // 先清掉陈旧残留：崩溃后留下的 .tmp.* 没人清理，会一直堆在配置目录里
        DeleteStaleTempFiles(path);

        // 临时文件名带 GUID：同一目标被并发写入时各自写自己的临时文件，不会互相截断；
        // 最后一次改名胜出，目标文件要么是旧内容、要么是新内容，不会出现半截 JSON。
        string temp = $"{path}.tmp.{Guid.NewGuid():N}";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var writer = new StreamWriter(stream, Utf8NoBom, 1024, leaveOpen: true))
                {
                    writer.Write(content);
                }

                // 改名之前先落盘：否则掉电后可能只剩一个没有内容的目录项
                stream.Flush(flushToDisk: true);
            }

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

    /// <summary>清理同目录同目标、超过一小时的临时文件；保留更早的会一直堆在配置目录里。</summary>
    private static void DeleteStaleTempFiles(string path)
    {
        string? directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        DateTime cutoff = DateTime.UtcNow - StaleTempAge;
        try
        {
            foreach (string temp in Directory.EnumerateFiles(directory, Path.GetFileName(path) + ".tmp.*"))
            {
                try
                {
                    // 只删老文件：并发写入者正在用的临时文件刚创建，误删会让那次写入直接失败
                    if (File.GetLastWriteTimeUtc(temp) < cutoff)
                    {
                        File.Delete(temp);
                    }
                }
                catch
                {
                    // 单个文件删不掉（被占用）时跳过，不影响本次写入
                }
            }
        }
        catch
        {
            // 目录不可枚举时跳过清理，同样不影响本次写入
        }
    }
}
