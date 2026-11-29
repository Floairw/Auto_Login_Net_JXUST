using AutoLoginNet.Diagnostics;

namespace AutoLoginNet;

/// <summary>
/// 旧版数据目录（%AppData%\AutologinForDrcom）到新布局的一次性迁移。
/// <para>
/// 新版把数据、日志、备份放在安装目录下的 Appdata / Log / Backup 三个子目录；旧版全部平铺在
/// %AppData%\AutologinForDrcom。首次启动时把旧文件复制到对应子目录：目标已存在则跳过，
/// 只复制不删除旧文件（旧版本回退时数据还在，新版本也不再读旧目录）。
/// </para>
/// </summary>
public static class LegacyDataMigration
{
    /// <summary>数据子目录名。</summary>
    public const string DataFolderName = "Appdata";

    /// <summary>日志子目录名。</summary>
    public const string LogFolderName = "Log";

    /// <summary>备份子目录名。</summary>
    public const string BackupFolderName = "Backup";

    /// <summary>hosts 备份文件名前缀，与 <see cref="DataDirectoryCleaner"/> 保持一致。</summary>
    public const string HostsBackupPrefix = "hosts.backup.";

    /// <summary>日志文件名前缀（含滚动文件 <c>autologin.log.N</c>）。</summary>
    public const string LogFilePrefix = "autologin.log";

    /// <summary>把旧数据目录里的文件复制到新布局，返回复制的文件数。</summary>
    public static int MigrateIfNeeded()
        => MigrateIfNeeded(AppPaths.LegacyDataDirectory, AppPaths.RootDirectory);

    /// <summary>可注入目录的版本（单元测试用）。</summary>
    public static int MigrateIfNeeded(string legacyDirectory, string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(legacyDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);

        if (!Directory.Exists(legacyDirectory))
        {
            return 0;
        }

        // 覆盖目录就是旧目录时不需要迁移，否则会在同一批文件上死循环复制。
        if (string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(legacyDirectory)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory)),
                StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        int copied = 0;
        foreach (string file in Directory.EnumerateFiles(legacyDirectory))
        {
            string fileName = Path.GetFileName(file);
            string targetDirectory = ClassifyTargetDirectory(fileName, rootDirectory);
            string target = Path.Combine(targetDirectory, fileName);
            if (File.Exists(target))
            {
                continue;
            }

            try
            {
                Directory.CreateDirectory(targetDirectory);
                File.Copy(file, target, overwrite: false);
                copied++;
            }
            catch
            {
                // 单个文件迁移失败（被占用、权限不足）不影响启动，下次启动会重试
            }
        }

        return copied;
    }

    /// <summary>按文件名判断应该复制到哪个子目录。</summary>
    public static string ClassifyTargetDirectory(string fileName, string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);

        if (fileName.StartsWith(HostsBackupPrefix, StringComparison.OrdinalIgnoreCase)
            && fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine(rootDirectory, BackupFolderName);
        }

        if (fileName.StartsWith(LogFilePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine(rootDirectory, LogFolderName);
        }

        return Path.Combine(rootDirectory, DataFolderName);
    }
}
