using AutoLoginNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AutoLoginNet.Tests;

[TestClass]
public sealed class AppPathsTests
{
    [TestMethod]
    public void Layout_UsesInstallDirectorySubfolders()
    {
        Assert.AreEqual("Appdata", Path.GetFileName(AppPaths.DataDirectory));
        Assert.AreEqual("Log", Path.GetFileName(AppPaths.LogDirectory));
        Assert.AreEqual("Backup", Path.GetFileName(AppPaths.BackupDirectory));
        Assert.AreEqual(AppPaths.RootDirectory, Path.GetDirectoryName(AppPaths.DataDirectory));
        Assert.AreEqual(AppPaths.RootDirectory, Path.GetDirectoryName(AppPaths.LogDirectory));
        Assert.AreEqual(AppPaths.RootDirectory, Path.GetDirectoryName(AppPaths.BackupDirectory));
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
    public void LogFile_LivesInLogDirectory()
    {
        Assert.AreEqual(AppPaths.LogDirectory, Path.GetDirectoryName(AppPaths.LogFile));
    }

    // 2026-11-29：AdapterPrioritySnapshotStore.CreateDefault/FilePath 已注释（仅测试引用），本用例同步注释保留。
    // [TestMethod]
    // public void AdapterPrioritySnapshot_DefaultsToBackupDirectory()
    // {
    //     Assert.AreEqual(
    //         AppPaths.BackupDirectory,
    //         Path.GetDirectoryName(AdapterPrioritySnapshotStore.CreateDefault().FilePath),
    //         "跃点修改前的快照属于备份，必须放 Backup 目录");
    // }

    [TestMethod]
    public void ConfigAndStateFiles_LiveInDataDirectory()
    {
        string[] files =
        {
            AppPaths.AuthConfigFile,
            AppPaths.AppConfigFile,
            AppPaths.DnsConfigFile,
            AppPaths.HostsConfigFile,
            AppPaths.SniFixConfigFile,
            AppPaths.ToolsConfigFile,
            // AppPaths.LegacySettingsFile,
            AppPaths.UiSettingsFile,
            AppPaths.CredentialsFile,
        };

        foreach (string file in files)
        {
            Assert.AreEqual(AppPaths.DataDirectory, Path.GetDirectoryName(file), file);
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
