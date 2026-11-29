using AutoLoginNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;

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
        Assert.AreEqual(Path.Combine(root, "Appdata"), LegacyDataMigration.ClassifyTargetDirectory("auth.yaml", root));
        Assert.AreEqual(Path.Combine(root, "Appdata"), LegacyDataMigration.ClassifyTargetDirectory("credentials.json", root));
        Assert.AreEqual(Path.Combine(root, "Appdata"), LegacyDataMigration.ClassifyTargetDirectory("hosts.backup.bak", root), "非 .txt 的 hosts 备份不算 hosts 备份");
    }

    [TestMethod]
    public void Migrate_CopiesFilesIntoNewLayout()
    {
        using var legacy = new TempDirectory();
        using var root = new TempDirectory();
        WriteFile(legacy.Path, "auth.yaml", "auth");
        WriteFile(legacy.Path, "autologin.log", "log");
        WriteFile(legacy.Path, "hosts.backup.20260101-000000.txt", "backup");

        int copied = LegacyDataMigration.MigrateIfNeeded(legacy.Path, root.Path);

        Assert.AreEqual(3, copied);
        Assert.IsTrue(File.Exists(Path.Combine(root.Path, "Appdata", "auth.yaml")));
        Assert.IsTrue(File.Exists(Path.Combine(root.Path, "Log", "autologin.log")));
        Assert.IsTrue(File.Exists(Path.Combine(root.Path, "Backup", "hosts.backup.20260101-000000.txt")));
        Assert.IsTrue(File.Exists(Path.Combine(legacy.Path, "auth.yaml")), "旧文件保留，不删除");
    }

    [TestMethod]
    public void Migrate_DoesNotOverwriteExistingTarget()
    {
        using var legacy = new TempDirectory();
        using var root = new TempDirectory();
        WriteFile(legacy.Path, "auth.yaml", "legacy");
        WriteFile(Path.Combine(root.Path, "Appdata"), "auth.yaml", "new");

        int copied = LegacyDataMigration.MigrateIfNeeded(legacy.Path, root.Path);

        Assert.AreEqual(0, copied);
        Assert.AreEqual("new", File.ReadAllText(Path.Combine(root.Path, "Appdata", "auth.yaml")));
    }

    [TestMethod]
    public void Migrate_SkipsWhenLegacyDirectoryMissing()
    {
        using var root = new TempDirectory();

        Assert.AreEqual(0, LegacyDataMigration.MigrateIfNeeded(Path.Combine(root.Path, "missing"), root.Path));
    }

    [TestMethod]
    public void Migrate_SkipsWhenLegacyEqualsRoot()
    {
        using var dir = new TempDirectory();
        WriteFile(dir.Path, "auth.yaml");

        Assert.AreEqual(0, LegacyDataMigration.MigrateIfNeeded(dir.Path, dir.Path));
        Assert.IsFalse(File.Exists(Path.Combine(dir.Path, "Appdata", "auth.yaml")));
    }
}
