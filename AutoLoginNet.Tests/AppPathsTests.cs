namespace AutoLoginNet.Tests;

[TestClass]
public sealed class AppPathsTests
{
    [TestMethod]
    public void Layout_UsesInstallDirectorySubfolders()
    {
        var directories = new (string Path, string Name)[]
        {
            (AppPaths.DataDirectory, "Appdata"),
            (AppPaths.LogDirectory, "Log"),
            (AppPaths.BackupDirectory, "Backup"),
            (AppPaths.UpdateDirectory, "Update"),
        };

        foreach ((string path, string name) in directories)
        {
            Assert.AreEqual(name, Path.GetFileName(path), path);
            Assert.AreEqual(AppPaths.RootDirectory, Path.GetDirectoryName(path), path);
        }
    }

    [TestMethod]
    public void DefaultRoot_MatchesInstallDirectory_WhenNotOverridden()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AppPaths.RootDirectoryOverrideVariable)))
        {
            return; // 环境变量覆盖时根目录指向别处，断言无意义
        }

        Assert.AreEqual(AppPaths.InstallDirectory, AppPaths.RootDirectory);
    }

    [TestMethod]
    public void StateFiles_LiveInDataDirectory()
    {
        var files = new (string Path, string Name)[]
        {
            (AppPaths.UiSettingsFile, "ui-settings.json"),
            (AppPaths.CredentialsFile, "credentials.json"),
        };

        foreach ((string path, string name) in files)
        {
            Assert.AreEqual(name, Path.GetFileName(path), path);
            Assert.AreEqual(AppPaths.DataDirectory, Path.GetDirectoryName(path), path);
        }
    }

    [TestMethod]
    public void EnsureDirectories_CreatesLayout()
    {
        // 三目录都真实创建（测试进程的根目录是测试输出目录，允许写）
        AppPaths.EnsureDirectories();

        Assert.IsTrue(Directory.Exists(AppPaths.DataDirectory));
        Assert.IsTrue(Directory.Exists(AppPaths.LogDirectory));
        Assert.IsTrue(Directory.Exists(AppPaths.BackupDirectory));
    }
}
