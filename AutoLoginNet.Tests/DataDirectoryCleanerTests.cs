using AutoLoginNet.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AutoLoginNet.Tests;

/// <summary>
/// 数据目录清理策略的单元测试：全部在临时目录里跑，不碰真实 AppData。
/// </summary>
[TestClass]
public sealed class DataDirectoryCleanerTests
{
    private static readonly DateTime Start = new(2026, 10, 1, 8, 0, 0);

    private static DataDirectoryCleaner Create(
        TempDirectory dir,
        RecordingLogService? log = null,
        DataCleanupOptions? options = null)
        => new(dir.Path, log ?? new RecordingLogService(), options);

    private static string BackupPath(TempDirectory dir, DateTime stamp)
        => dir.File($"hosts.backup.{stamp:yyyyMMdd-HHmmss}.txt");

    private static string ResultPath(TempDirectory dir, string prefix, DateTime writeTimeUtc)
    {
        string path = dir.File($"{prefix}-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "{}");
        File.SetLastWriteTimeUtc(path, writeTimeUtc);
        return path;
    }

    [TestMethod]
    public void Run_KeepsOnlyNewestHostsBackups()
    {
        using var dir = new TempDirectory();
        for (int i = 0; i < 13; i++)
        {
            File.WriteAllText(BackupPath(dir, Start.AddMinutes(i)), $"backup-{i}");
        }

        DataCleanupReport report = Create(dir).Run();

        Assert.AreEqual(3, report.DeletedHostsBackups);
        Assert.AreEqual(0, report.DeletedResultFiles);
        Assert.AreEqual(0, report.Failures);
        Assert.AreEqual(10, Directory.GetFiles(dir.Path, "hosts.backup.*.txt").Length);
        Assert.IsTrue(File.Exists(BackupPath(dir, Start.AddMinutes(12))), "最新的一份必须保留");
        Assert.IsFalse(File.Exists(BackupPath(dir, Start.AddMinutes(0))), "最旧的三份应被删除");
    }

    [TestMethod]
    public void Run_KeepsBackupsWhenBelowLimit()
    {
        using var dir = new TempDirectory();
        for (int i = 0; i < 3; i++)
        {
            File.WriteAllText(BackupPath(dir, Start.AddMinutes(i)), "x");
        }

        DataCleanupReport report = Create(dir).Run();

        Assert.AreEqual(0, report.DeletedTotal);
        Assert.AreEqual(3, Directory.GetFiles(dir.Path, "hosts.backup.*.txt").Length);
    }

    [TestMethod]
    public void Run_TreatsUnparsableBackupNameAsOldest()
    {
        using var dir = new TempDirectory();
        string legacy = dir.File("hosts.backup.probe.txt");
        File.WriteAllText(legacy, "old");
        for (int i = 0; i < 10; i++)
        {
            File.WriteAllText(BackupPath(dir, Start.AddMinutes(i)), "x");
        }

        DataCleanupReport report = Create(dir).Run();

        Assert.AreEqual(1, report.DeletedHostsBackups);
        Assert.IsFalse(File.Exists(legacy));
    }

    [TestMethod]
    public void Run_ParsesSameSecondSuffixAsSameTime()
    {
        using var dir = new TempDirectory();
        DateTime stamp = Start.AddMinutes(5);
        string plain = BackupPath(dir, stamp);
        string suffixed = dir.File($"hosts.backup.{stamp:yyyyMMdd-HHmmss}-2.txt");
        File.WriteAllText(plain, "old");
        File.WriteAllText(suffixed, "new");
        File.SetLastWriteTimeUtc(plain, new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(suffixed, new DateTime(2026, 10, 2, 0, 0, 0, DateTimeKind.Utc));

        DataCleanupReport report = Create(dir, options: new DataCleanupOptions { KeepHostsBackups = 1 }).Run();

        Assert.AreEqual(1, report.DeletedHostsBackups);
        Assert.IsTrue(File.Exists(suffixed), "同秒后缀应被当作同一时刻，由写入时间决定先后");
        Assert.IsFalse(File.Exists(plain), "较早写入的同秒备份应被删除");
    }

    [TestMethod]
    public void Run_DeletesStaleResultFiles()
    {
        using var dir = new TempDirectory();
        DateTime old = DateTime.UtcNow.AddDays(-3);
        string priority = ResultPath(dir, "adapter-priority-result", old);
        string dns = ResultPath(dir, "dns-result", old);
        string hosts = ResultPath(dir, "hosts-result", old);

        DataCleanupReport report = Create(dir).Run();

        Assert.AreEqual(3, report.DeletedResultFiles);
        Assert.AreEqual(0, report.Failures);
        Assert.IsFalse(File.Exists(priority));
        Assert.IsFalse(File.Exists(dns));
        Assert.IsFalse(File.Exists(hosts));
    }

    [TestMethod]
    public void Run_KeepsResultFilesWithinRetentionWindow()
    {
        using var dir = new TempDirectory();
        string fresh = ResultPath(dir, "adapter-priority-result", DateTime.UtcNow);

        DataCleanupReport report = Create(dir).Run();

        Assert.AreEqual(0, report.DeletedResultFiles);
        Assert.IsTrue(File.Exists(fresh), "刚刚写出的结果文件可能正被提权进程使用，不能删");
    }

    [TestMethod]
    public void Run_UsesInjectedClockForRetention()
    {
        using var dir = new TempDirectory();
        string justNow = ResultPath(dir, "dns-result", DateTime.UtcNow);

        DataCleanupReport report = Create(dir).Run(DateTimeOffset.UtcNow.AddDays(2));

        Assert.AreEqual(1, report.DeletedResultFiles);
        Assert.IsFalse(File.Exists(justNow));
    }

    [TestMethod]
    public void Run_LeavesUnrelatedFilesAlone()
    {
        using var dir = new TempDirectory();
        string[] unrelated =
        {
            "auth.yaml",
            "app.yaml",
            "dns.yaml",
            "hosts.yaml",
            "sni-fix.yaml",
            "tools.yaml",
            "credentials.json",
            "ui-settings.json",
            "autologin.log",
            "adapter-priority.json",
            "autostart.json",
        };
        foreach (string name in unrelated)
        {
            File.WriteAllText(dir.File(name), "x");
        }

        DataCleanupReport report = Create(dir).Run();

        Assert.AreEqual(0, report.DeletedTotal);
        Assert.AreEqual(0, report.Failures);
        foreach (string name in unrelated)
        {
            Assert.IsTrue(File.Exists(dir.File(name)), $"{name} 不该被清理");
        }
    }

    [TestMethod]
    public void Run_UsesSeparateBackupDirectory()
    {
        using var data = new TempDirectory();
        using var backup = new TempDirectory();
        for (int i = 0; i < 13; i++)
        {
            File.WriteAllText(
                Path.Combine(backup.Path, $"hosts.backup.{Start.AddMinutes(i):yyyyMMdd-HHmmss}.txt"),
                "x");
        }
        string staleResult = ResultPath(data, "dns-result", DateTime.UtcNow.AddDays(-3));

        var cleaner = new DataDirectoryCleaner(data.Path, backup.Path, new RecordingLogService());
        DataCleanupReport report = cleaner.Run();

        Assert.AreEqual(3, report.DeletedHostsBackups, "hosts 备份应在 Backup 目录里清理");
        Assert.AreEqual(1, report.DeletedResultFiles, "结果文件应在数据目录里清理");
        Assert.AreEqual(10, Directory.GetFiles(backup.Path, "hosts.backup.*.txt").Length);
        Assert.IsFalse(File.Exists(staleResult));
    }

    [TestMethod]
    public void Run_IgnoresBackupsInDataDirectory_WhenBackupDirectorySpecified()
    {
        using var data = new TempDirectory();
        using var backup = new TempDirectory();
        for (int i = 0; i < 12; i++)
        {
            File.WriteAllText(
                Path.Combine(data.Path, $"hosts.backup.{Start.AddMinutes(i):yyyyMMdd-HHmmss}.txt"),
                "x");
        }

        var cleaner = new DataDirectoryCleaner(data.Path, backup.Path, new RecordingLogService());
        DataCleanupReport report = cleaner.Run();

        Assert.AreEqual(0, report.DeletedHostsBackups, "备份目录之外的文件不归它管");
        Assert.AreEqual(12, Directory.GetFiles(data.Path, "hosts.backup.*.txt").Length);
    }

    [TestMethod]
    public void Run_ReturnsEmptyReportWhenDirectoryMissing()
    {
        using var dir = new TempDirectory();
        var cleaner = new DataDirectoryCleaner(Path.Combine(dir.Path, "missing"), new RecordingLogService());

        DataCleanupReport report = cleaner.Run();

        Assert.AreEqual(0, report.DeletedTotal);
        Assert.AreEqual(0, report.Failures);
    }

    [TestMethod]
    public void Run_CountsDeleteFailuresWithoutThrowing()
    {
        using var dir = new TempDirectory();
        string locked = BackupPath(dir, Start);
        File.WriteAllText(locked, "x");
        File.SetAttributes(locked, FileAttributes.ReadOnly);
        for (int i = 1; i <= 10; i++)
        {
            File.WriteAllText(BackupPath(dir, Start.AddMinutes(i)), "x");
        }

        try
        {
            var log = new RecordingLogService();
            DataCleanupReport report = Create(dir, log, new DataCleanupOptions { KeepHostsBackups = 5 }).Run();

            Assert.AreEqual(1, report.Failures);
            Assert.AreEqual(5, report.DeletedHostsBackups);
            Assert.IsTrue(File.Exists(locked), "只读文件删不掉时应保留");
            Assert.IsTrue(log.Contains("清理文件失败", LogLevel.Warning));
        }
        finally
        {
            File.SetAttributes(locked, FileAttributes.Normal);
        }
    }

    [TestMethod]
    public void Run_LogsSummaryWhenFilesDeleted()
    {
        using var dir = new TempDirectory();
        ResultPath(dir, "hosts-result", DateTime.UtcNow.AddDays(-2));
        var log = new RecordingLogService();

        Create(dir, log).Run();

        Assert.IsTrue(log.Contains("数据目录清理", LogLevel.Info));
    }

    [TestMethod]
    public void Run_WithKeepZeroDeletesAllBackups()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(BackupPath(dir, Start), "x");
        File.WriteAllText(BackupPath(dir, Start.AddMinutes(1)), "x");

        DataCleanupReport report = Create(dir, options: new DataCleanupOptions { KeepHostsBackups = 0 }).Run();

        Assert.AreEqual(2, report.DeletedHostsBackups);
        Assert.AreEqual(0, Directory.GetFiles(dir.Path, "hosts.backup.*.txt").Length);
    }
}
