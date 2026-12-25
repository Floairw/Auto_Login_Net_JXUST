using System.Globalization;
using AutoLoginNet.Diagnostics;

namespace AutoLoginNet;

/// <summary>
/// 数据目录清理策略。
/// <para>
/// 这里只描述「保留什么、删什么」，具体执行由 <see cref="DataDirectoryCleaner"/> 负责，
/// 便于单测直接构造不同的策略而不触碰真实数据目录。
/// </para>
/// </summary>
public sealed record DataCleanupOptions
{
    /// <summary>
    /// hosts 备份保留份数：按备份时间从新到旧保留。
    /// <para>
    /// hosts 备份是「写入前原文」，用于人工回滚，因此不能全删；但每次注入都会生成一份，
    /// 长期使用会累积成百上千个文件，只保留最近若干份即可。
    /// </para>
    /// </summary>
    public int KeepHostsBackups { get; init; } = 10;

    /// <summary>
    /// 提权结果文件的最长保留时长。
    /// <para>
    /// 正常情况下主进程读完结果文件就立即删除，留在磁盘上的都是「UAC 被取消」「等待超时」
    /// 之类的残留；保留一天是为了不误删正在进行的提权操作刚写出的文件。
    /// </para>
    /// </summary>
    public TimeSpan StaleResultFileAge { get; init; } = TimeSpan.FromDays(1);
}

/// <summary>一次数据目录清理的结果。</summary>
/// <param name="DeletedHostsBackups">删除的旧 hosts 备份数量。</param>
/// <param name="DeletedResultFiles">删除的过期临时结果文件数量。</param>
/// <param name="Failures">删除失败的文件数量（被占用、权限不足等）。</param>
public sealed record DataCleanupReport(int DeletedHostsBackups, int DeletedResultFiles, int Failures)
{
    /// <summary>本次共删除的文件数量。</summary>
    public int DeletedTotal => DeletedHostsBackups + DeletedResultFiles;
}

/// <summary>
/// 数据与备份目录清理器：回收 Backup 里的 hosts 备份与 Appdata 里的提权结果文件残留。
/// <para>
/// 数据目录（<see cref="AppPaths.DataDirectory"/>）里有两类「只增不减」的文件：
/// </para>
/// <list type="bullet">
/// <item>hosts 备份：写入/移除托管块且内容有变化时生成 <c>hosts.backup.yyyyMMdd-HHmmss.txt</c>
/// （同秒多次写入带 <c>-2</c> 后缀；内容没变化不备份，已存在相同内容则复用）；</item>
/// <item>提权结果文件：子进程写、主进程读后删除，取消 UAC 或等待超时就会残留
/// <c>adapter-priority-result-*.json</c> / <c>dns-result-*.json</c> / <c>hosts-result-*.json</c>。</item>
/// </list>
/// <para>
/// 清理策略刻意保守：只动匹配上述命名的文件，其他文件（配置、凭据、日志、快照）一概不碰；
/// 单个文件删除失败只记日志并计数，不影响其余文件与调用方。
/// </para>
/// </summary>
public sealed class DataDirectoryCleaner
{
    /// <summary>hosts 备份文件名前缀。</summary>
    private const string HostsBackupPrefix = "hosts.backup.";

    /// <summary>hosts 备份文件名里的时间戳格式，与 WindowsHostsFileService.Backup 写入的一致。</summary>
    private const string HostsBackupTimeFormat = "yyyyMMdd-HHmmss";

    /// <summary>hosts 备份的通配符（含历史遗留的 probe 备份，按时间排序后一并回收）。</summary>
    private const string HostsBackupPattern = HostsBackupPrefix + "*.txt";

    /// <summary>提权子进程的结果文件命名；与各 *ResultFile.CreatePath 保持一致。</summary>
    private static readonly string[] ResultFilePatterns =
    {
        "adapter-priority-result-*.json",
        "dns-result-*.json",
        "hosts-result-*.json",
    };

    private readonly ILogService _log;

    /// <summary>数据目录与备份目录相同（测试或旧布局）。</summary>
    public DataDirectoryCleaner(string directoryPath, ILogService log, DataCleanupOptions? options = null)
        : this(directoryPath, directoryPath, log, options)
    {
    }

    /// <summary>用数据目录、hosts 备份目录与清理策略构造清理器。</summary>
    /// <param name="directoryPath">数据目录（提权结果文件所在处）。</param>
    /// <param name="backupDirectoryPath">hosts 备份所在目录；为空时与数据目录相同。</param>
    /// <param name="log">日志。</param>
    /// <param name="options">清理策略。</param>
    public DataDirectoryCleaner(string directoryPath, string backupDirectoryPath, ILogService log, DataCleanupOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            throw new ArgumentException("数据目录不能为空", nameof(directoryPath));
        }

        _log = log ?? throw new ArgumentNullException(nameof(log));
        DirectoryPath = directoryPath;
        BackupDirectoryPath = string.IsNullOrWhiteSpace(backupDirectoryPath) ? directoryPath : backupDirectoryPath;
        Options = options ?? new DataCleanupOptions();
    }

    /// <summary>要清理的数据目录（提权结果文件）。</summary>
    public string DirectoryPath { get; }

    /// <summary>hosts 备份所在目录。</summary>
    public string BackupDirectoryPath { get; }

    /// <summary>当前清理策略。</summary>
    public DataCleanupOptions Options { get; }

    /// <summary>
    /// 执行一次清理；返回删除与失败的数量。
    /// <para>目录不存在时视为「没有可清理的东西」，返回空结果而不抛异常。</para>
    /// </summary>
    /// <param name="now">当前时间（测试可注入固定值，便于断言保留期限）。</param>
    public DataCleanupReport Run(DateTimeOffset? now = null)
    {
        int failures = 0;
        int deletedBackups = CleanupHostsBackups(ref failures);
        int deletedResults = CleanupStaleResultFiles((now ?? DateTimeOffset.Now).UtcDateTime, ref failures);

        var report = new DataCleanupReport(deletedBackups, deletedResults, failures);
        LogReport(report);
        return report;
    }

    /// <summary>保留最新的若干份 hosts 备份，删除更早的。</summary>
    private int CleanupHostsBackups(ref int failures)
    {
        if (!System.IO.Directory.Exists(BackupDirectoryPath))
        {
            return 0;
        }

        List<string> backups;
        try
        {
            backups = System.IO.Directory
                .EnumerateFiles(BackupDirectoryPath, HostsBackupPattern)
                .OrderByDescending(BackupTime)
                .ThenByDescending(LastWriteTimeUtc)
                .ToList();
        }
        catch (Exception ex)
        {
            _log.Warn($"枚举 hosts 备份失败：{ex.Message}", "维护");
            failures++;
            return 0;
        }

        int keep = Math.Max(0, Options.KeepHostsBackups);
        int deleted = 0;
        foreach (string path in backups.Skip(keep))
        {
            if (TryDelete(path))
            {
                deleted++;
            }
            else
            {
                failures++;
            }
        }

        return deleted;
    }

    /// <summary>删除超过保留时长的提权结果文件（正常流程读完即删，剩下的都是残留）。</summary>
    private int CleanupStaleResultFiles(DateTime nowUtc, ref int failures)
    {
        if (!System.IO.Directory.Exists(DirectoryPath))
        {
            return 0;
        }

        DateTime cutoff = nowUtc - Options.StaleResultFileAge;
        int deleted = 0;

        foreach (string pattern in ResultFilePatterns)
        {
            List<string> files;
            try
            {
                files = System.IO.Directory.EnumerateFiles(DirectoryPath, pattern).ToList();
            }
            catch (Exception ex)
            {
                _log.Warn($"枚举临时结果文件失败（{pattern}）：{ex.Message}", "维护");
                failures++;
                continue;
            }

            foreach (string path in files)
            {
                // 仍在保留期内：可能是刚刚结束/仍在进行的提权操作写出的结果，不能删
                if (LastWriteTimeUtc(path) > cutoff)
                {
                    continue;
                }

                if (TryDelete(path))
                {
                    deleted++;
                }
                else
                {
                    failures++;
                }
            }
        }

        return deleted;
    }

    /// <summary>从备份文件名里取时间戳；文件名不符合约定时返回 <see cref="DateTime.MinValue"/>（排在最旧）。</summary>
    private static DateTime BackupTime(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        if (!name.StartsWith(HostsBackupPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return DateTime.MinValue;
        }

        string stamp = name[HostsBackupPrefix.Length..];

        // 同一秒内的多份备份会带 -2、-3 后缀（hosts.backup.20261103-202413-2.txt），
        // 排序时只看时间戳部分；真正同秒的几份由 LastWriteTimeUtc 决定先后。
        if (stamp.Length > HostsBackupTimeFormat.Length)
        {
            stamp = stamp[..HostsBackupTimeFormat.Length];
        }

        return DateTime.TryParseExact(
            stamp,
            HostsBackupTimeFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out DateTime parsed)
            ? parsed
            : DateTime.MinValue;
    }

    /// <summary>文件最后写入时间；文件恰好消失时返回 <see cref="DateTime.MinValue"/>。</summary>
    private static DateTime LastWriteTimeUtc(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch
        {
            return DateTime.MinValue;
        }
    }

    private bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex)
        {
            _log.Warn($"清理文件失败（{path}）：{ex.Message}", "维护");
            return false;
        }
    }

    private void LogReport(DataCleanupReport report)
    {
        if (report.DeletedTotal == 0 && report.Failures == 0)
        {
            return;
        }

        string message =
            $"数据目录清理：删除 {report.DeletedHostsBackups} 个旧 hosts 备份、"
            + $"{report.DeletedResultFiles} 个过期临时结果文件";
        if (report.Failures > 0)
        {
            message += $"（{report.Failures} 个文件清理失败）";
        }

        _log.Info(message, "维护");
    }
}
