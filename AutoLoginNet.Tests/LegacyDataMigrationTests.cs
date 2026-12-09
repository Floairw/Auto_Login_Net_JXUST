namespace AutoLoginNet.Tests;

[TestClass]
public sealed class LegacyDataMigrationTests
{
    private static void WriteFile(string directory, string name, string content = "x")
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, name), content);
    }

    [TestMethod]
    public void Classify_MapsFilesToExpectedFolders()
    {
        string root = Path.Combine(Path.GetTempPath(), "aln_root");

        Assert.AreEqual(Path.Combine(root, "Backup"), LegacyDataMigration.ClassifyTargetDirectory("hosts.backup.20260101-000000.txt", root));
        Assert.AreEqual(Path.Combine(root, "Backup"), LegacyDataMigration.ClassifyTargetDirectory("hosts.backup.probe.txt", root));
        Assert.AreEqual(Path.Combine(root, "Log"), LegacyDataMigration.ClassifyTargetDirectory("autologin.log", root));
        Assert.AreEqual(Path.Combine(root, "Log"), LegacyDataMigration.ClassifyTargetDirectory("autologin.log.3", root));
        Assert.AreEqual(Path.Combine(root, "Backup"), LegacyDataMigration.ClassifyTargetDirectory("adapter-priority.json", root), "跃点修改前的快照属于备份");
        Assert.AreEqual(Path.Combine(root, "Backup"), LegacyDataMigration.ClassifyTargetDirectory("appsettings.json.bak", root), "旧配置备份属于备份");
        Assert.AreEqual(Path.Combine(root, "Appdata"), LegacyDataMigration.ClassifyTargetDirectory("auth.yaml", root));
        Assert.AreEqual(Path.Combine(root, "Appdata"), LegacyDataMigration.ClassifyTargetDirectory("credentials.json", root));
        Assert.AreEqual(Path.Combine(root, "Backup"), LegacyDataMigration.ClassifyTargetDirectory("hosts.backup.bak", root), ".bak 一律算备份");
    }

    [TestMethod]
    public void Migrate_CopiesFilesIntoNewLayout()
    {
        using var legacy = new TempDirectory();
        using var root = new TempDirectory();
        WriteFile(legacy.Path, "auth.yaml", "auth");
        WriteFile(legacy.Path, "autologin.log", "log");
        WriteFile(legacy.Path, "hosts.backup.20260101-000000.txt", "backup");

        LegacyMigrationReport report = LegacyDataMigration.MigrateIfNeeded(legacy.Path, root.Path);

        Assert.AreEqual(3, report.Migrated);
        Assert.AreEqual(3, report.Removed);
        Assert.AreEqual(0, report.Failed);
        Assert.IsTrue(File.Exists(Path.Combine(root.Path, "Appdata", "auth.yaml")));
        Assert.IsTrue(File.Exists(Path.Combine(root.Path, "Log", "autologin.log")));
        Assert.IsTrue(File.Exists(Path.Combine(root.Path, "Backup", "hosts.backup.20260101-000000.txt")));
        Assert.IsFalse(File.Exists(Path.Combine(legacy.Path, "auth.yaml")), "迁移完成后旧文件应删除");
        Assert.IsFalse(Directory.Exists(legacy.Path), "旧目录清空后应删除");
    }

    [TestMethod]
    public void Migrate_DoesNotOverwriteExistingTarget()
    {
        using var legacy = new TempDirectory();
        using var root = new TempDirectory();
        WriteFile(legacy.Path, "auth.yaml", "legacy");
        WriteFile(Path.Combine(root.Path, "Appdata"), "auth.yaml", "new");

        LegacyMigrationReport report = LegacyDataMigration.MigrateIfNeeded(legacy.Path, root.Path);

        Assert.AreEqual(0, report.Migrated);
        Assert.AreEqual(1, report.Removed, "目标已存在时也要清理旧目录里的同名文件");
        Assert.AreEqual("new", File.ReadAllText(Path.Combine(root.Path, "Appdata", "auth.yaml")));
        Assert.IsFalse(File.Exists(Path.Combine(legacy.Path, "auth.yaml")));
    }

    [TestMethod]
    public void MigratePreviousLayout_MovesBackupsFromAppdataToBackup()
    {
        using var root = new TempDirectory();
        string appdata = Path.Combine(root.Path, "Appdata");
        WriteFile(appdata, "hosts.backup.20260101-000000.txt", "hosts");
        WriteFile(appdata, "adapter-priority.json", "{}");
        WriteFile(appdata, "appsettings.json.bak", "{}");
        WriteFile(appdata, "auth.yaml", "auth");

        int moved = LegacyDataMigration.MigratePreviousLayoutFiles(root.Path);

        Assert.AreEqual(3, moved);
        Assert.IsTrue(File.Exists(Path.Combine(root.Path, "Backup", "hosts.backup.20260101-000000.txt")));
        Assert.IsTrue(File.Exists(Path.Combine(root.Path, "Backup", "adapter-priority.json")));
        Assert.IsTrue(File.Exists(Path.Combine(root.Path, "Backup", "appsettings.json.bak")));
        Assert.IsTrue(File.Exists(Path.Combine(root.Path, "Appdata", "auth.yaml")), "非备份文件不动");
        Assert.IsFalse(File.Exists(Path.Combine(appdata, "adapter-priority.json")));
    }

    [TestMethod]
    public void MigratePreviousLayout_DoesNotOverwriteExistingBackup()
    {
        using var root = new TempDirectory();
        WriteFile(Path.Combine(root.Path, "Appdata"), "adapter-priority.json", "old");
        WriteFile(Path.Combine(root.Path, "Backup"), "adapter-priority.json", "new");

        int moved = LegacyDataMigration.MigratePreviousLayoutFiles(root.Path);

        Assert.AreEqual(0, moved);
        Assert.AreEqual("new", File.ReadAllText(Path.Combine(root.Path, "Backup", "adapter-priority.json")));
    }

    /// <summary>文件系统权限相关的平台回归：删不掉时必须保留旧文件，下次启动重试。</summary>
    [TestCategory("Platform")]
    [TestMethod]
    public void Migrate_KeepsLegacyFile_WhenDeleteFails()
    {
        using var legacy = new TempDirectory();
        using var root = new TempDirectory();
        string path = Path.Combine(legacy.Path, "auth.yaml");
        File.WriteAllText(path, "auth");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            LegacyMigrationReport report = LegacyDataMigration.MigrateIfNeeded(legacy.Path, root.Path);

            Assert.IsTrue(File.Exists(Path.Combine(root.Path, "Appdata", "auth.yaml")), "复制成功的文件应在目标位置");
            Assert.AreEqual(1, report.Failed);
            Assert.AreEqual(0, report.Removed);
            Assert.IsTrue(File.Exists(path), "删不掉时保留旧文件，下次启动重试");
            Assert.IsTrue(Directory.Exists(legacy.Path), "旧目录还有文件时不能删除");
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [TestMethod]
    public void Migrate_SkipsWhenLegacyDirectoryMissing()
    {
        using var root = new TempDirectory();
        string missing = Path.Combine(root.Path, "missing");

        LegacyMigrationReport report = LegacyDataMigration.MigrateIfNeeded(missing, root.Path);

        Assert.AreEqual(0, report.Migrated);
        Assert.AreEqual(0, report.Removed);
        Assert.AreEqual(0, report.Failed);
        Assert.IsFalse(report.HasChanges);
        Assert.IsFalse(Directory.Exists(missing), "旧目录不存在时不应顺手创建");
    }

    [TestMethod]
    public void Migrate_SkipsWhenLegacyEqualsRoot()
    {
        using var dir = new TempDirectory();
        WriteFile(dir.Path, "auth.yaml");

        LegacyMigrationReport report = LegacyDataMigration.MigrateIfNeeded(dir.Path, dir.Path);

        Assert.AreEqual(0, report.Migrated);
        Assert.AreEqual(0, report.Removed);
        Assert.IsFalse(File.Exists(Path.Combine(dir.Path, "Appdata", "auth.yaml")));
    }
}
