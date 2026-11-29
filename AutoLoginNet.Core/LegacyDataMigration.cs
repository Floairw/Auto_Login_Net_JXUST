using AutoLoginNet.Diagnostics;

namespace AutoLoginNet;

/// <summary>一次旧数据迁移的结果。</summary>
/// <param name="Migrated">复制到新布局的文件数。</param>
/// <param name="Removed">已删除的旧文件数（目标已存在时直接删除的也计入）。</param>
/// <param name="Failed">处理失败、仍留在旧目录的文件数（下次启动重试）。</param>
public sealed record LegacyMigrationReport(int Migrated, int Removed, int Failed)
{
    /// <summary>是否产生了变化（迁移或删除了旧文件）。</summary>
    public bool HasChanges => Migrated > 0 || Removed > 0;
}

/// <summary>
/// 旧版数据目录（%AppData%\AutologinForDrcom）到新布局的迁移。
/// <para>
/// 新版把数据、日志、备份放在安装目录下的 Appdata / Log / Backup 三个子目录；旧版全部平铺在
/// %AppData%\AutologinForDrcom。首次启动时把旧文件按类别复制到对应子目录，复制成功后删除旧文件；
/// 全部处理完且旧目录已空时删除旧目录本身。处理失败的文件保留在旧目录，下次启动重试。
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

    /// <summary>把旧数据目录里的文件迁移到新布局并删除旧文件，返回迁移结果。</summary>
    public static LegacyMigrationReport MigrateIfNeeded()
        => MigrateIfNeeded(AppPaths.LegacyDataDirectory, AppPaths.RootDirectory);

    /// <summary>可注入目录的版本（单元测试用）。</summary>
    public static LegacyMigrationReport MigrateIfNeeded(string legacyDirectory, string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(legacyDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);

        if (!Directory.Exists(legacyDirectory))
        {
            return new LegacyMigrationReport(0, 0, 0);
        }

        // 覆盖目录就是旧目录时不需要迁移，否则会在同一批文件上反复复制。
        if (string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(legacyDirectory)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory)),
                StringComparison.OrdinalIgnoreCase))
        {
            return new LegacyMigrationReport(0, 0, 0);
        }

        int migrated = 0;
        int removed = 0;
        int failed = 0;
        foreach (string file in Directory.EnumerateFiles(legacyDirectory))
        {
            string fileName = Path.GetFileName(file);
            string targetDirectory = ClassifyTargetDirectory(fileName, rootDirectory);
            string target = Path.Combine(targetDirectory, fileName);
            bool copied = false;
            try
            {
                if (!File.Exists(target))
                {
                    Directory.CreateDirectory(targetDirectory);
                    File.Copy(file, target, overwrite: false);
                    copied = true;
                }

                // 迁移完成即删除旧文件；目标已存在（之前已迁移过）时也清理掉旧目录里的残留。
                File.Delete(file);
                if (copied)
                {
                    migrated++;
                }

                removed++;
            }
            catch
            {
                // 单个文件失败（被占用、权限不足）不影响启动：保留旧文件，下次启动重试
                failed++;
            }
        }

        TryDeleteEmptyDirectory(legacyDirectory);
        return new LegacyMigrationReport(migrated, removed, failed);
    }

    /// <summary>
    /// 是否属于「备份文件」：hosts 写入前备份、跃点修改前快照、旧配置 .bak。
    /// 这些文件在新布局里统一放 Backup 目录。
    /// </summary>
    public static bool IsBackupFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        if (fileName.StartsWith(HostsBackupPrefix, StringComparison.OrdinalIgnoreCase)
            && fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.Equals(fileName, AdapterPrioritySnapshotStore.FileName, StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".bak", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 上一版把 hosts 备份、跃点快照、旧配置 .bak 平铺在 Appdata；这一版统一放 Backup。
    /// 升级后首次启动时把 Appdata 里这些备份文件搬到 Backup（目标已存在则跳过），返回搬移数量。
    /// </summary>
    public static int MigratePreviousLayoutFiles(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);

        string appDataDirectory = Path.Combine(rootDirectory, DataFolderName);
        if (!Directory.Exists(appDataDirectory))
        {
            return 0;
        }

        string backupDirectory = Path.Combine(rootDirectory, BackupFolderName);
        int moved = 0;
        foreach (string file in Directory.EnumerateFiles(appDataDirectory))
        {
            string fileName = Path.GetFileName(file);
            if (!IsBackupFileName(fileName))
            {
                continue;
            }

            string target = Path.Combine(backupDirectory, fileName);
            if (File.Exists(target))
            {
                continue;
            }

            try
            {
                Directory.CreateDirectory(backupDirectory);
                File.Move(file, target, overwrite: false);
                moved++;
            }
            catch
            {
                // 单个文件搬移失败不影响启动，下次启动会重试
            }
        }

        return moved;
    }

    /// <summary>按文件名判断应该复制到哪个子目录。</summary>
    public static string ClassifyTargetDirectory(string fileName, string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);

        if (IsBackupFileName(fileName))
        {
            return Path.Combine(rootDirectory, BackupFolderName);
        }

        if (fileName.StartsWith(LogFilePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine(rootDirectory, LogFolderName);
        }

        return Path.Combine(rootDirectory, DataFolderName);
    }

    /// <summary>旧目录已清空时删除它；仍有文件（迁移失败）则保留，等待下次启动重试。</summary>
    private static void TryDeleteEmptyDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory) && Directory.GetFileSystemEntries(directory).Length == 0)
            {
                Directory.Delete(directory);
            }
        }
        catch
        {
            // 删除失败不影响启动，留到下次重试
        }
    }
}
