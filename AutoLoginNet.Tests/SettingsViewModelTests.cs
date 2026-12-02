using AutoLoginNet.Configuration;
using AutoLoginNet.Configuration.Yaml;
using AutoLoginNet.Presentation.Preferences;
using AutoLoginNet.Presentation.Services;
using AutoLoginNet.Presentation.ViewModels;
using AutoLoginNet.Updates;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AutoLoginNet.Tests;

/// <summary>
/// 设置页里「立即生效」的几个分支：界面偏好落盘、更新通道保存失败后回退、恢复默认值走配置服务。
/// 这三条都要求真的写到存储层，所以界面偏好用真实的 <see cref="UiSettingsStore"/>（落在临时目录）。
/// </summary>
[TestClass]
public sealed class SettingsViewModelTests
{
    [TestMethod]
    public void ThemeIndex_Set_WritesUiSettingsAndPersists()
    {
        // 主题不需要点「保存设置」，改完就该立即落盘
        using var dir = new TempDirectory();
        var services = CreateServices(dir, new FakeSettingsService { DirectoryPath = dir.Path });
        var viewModel = new SettingsViewModel(services, services, services);

        viewModel.ThemeIndex = 2;

        Assert.AreEqual("Dark", services.UiSettings.Current.Theme);
        Assert.AreEqual(ThemeMode.Dark, services.Theme.Current, "主题应同时应用到窗口");

        var reloaded = new UiSettingsStore(services.UiSettings.FilePath, services.Log);
        reloaded.Load();
        Assert.AreEqual("Dark", reloaded.Current.Theme, "主题变更应立即写进界面偏好文件");
    }

    [TestMethod]
    public void UpdateChannelIndex_WhenSaveFails_RollsBackIndex()
    {
        // 保存失败时下拉框与内存里的通道都必须回到切换前的值，否则界面与实际配置不一致
        using var dir = new TempDirectory();
        var settings = new FakeSettingsService
        {
            DirectoryPath = dir.Path,
            SaveResult = SettingsSaveResult.Fail(new[] { "app.yaml" }, "磁盘只读（测试构造）"),
        };
        var services = CreateServices(dir, settings);
        var viewModel = new SettingsViewModel(services, services, services);

        viewModel.UpdateChannelIndex = 1;

        Assert.AreEqual(1, settings.SaveCount, "切换通道应尝试保存配置");
        Assert.AreEqual(0, viewModel.UpdateChannelIndex, "保存失败应把下拉框退回原来的通道");
        Assert.AreEqual(UpdateChannel.Stable, services.Update.Channel, "更新检查器也要退回原来的通道");
        Assert.IsTrue(viewModel.IsStatusOpen);
        Assert.AreEqual("更新通道未能保存", viewModel.StatusTitle);
    }

    [TestMethod]
    public void ResetToDefaults_DelegatesToSettingsService()
    {
        // 恢复默认值必须走 ISettingsService.ResetToDefaults（它会覆盖读取失败的文件）
        using var dir = new TempDirectory();
        var settings = new FakeSettingsService { DirectoryPath = dir.Path };
        var services = CreateServices(dir, settings);
        var viewModel = new SettingsViewModel(services, services, services);

        viewModel.ResetToDefaults();

        Assert.AreEqual(1, settings.ResetCount);
        Assert.IsNotNull(settings.LastResetOptions, "应把默认配置交给配置服务写盘");
        Assert.IsTrue(viewModel.IsStatusOpen);
        Assert.AreEqual("已恢复默认配置", viewModel.StatusTitle);
        Assert.IsFalse(viewModel.DeveloperLog, "恢复默认值后开发者日志应随之关闭");
    }

    /// <summary>设置页需要的依赖：真实的界面偏好存储 + 配置服务替身 + 更新服务替身。</summary>
    private static FakeServices CreateServices(TempDirectory dir, FakeSettingsService settings)
    {
        var log = new RecordingLogService();
        var options = new AppOptions();
        options.Normalize();

        var uiSettings = new UiSettingsStore(dir.File("ui-settings.json"), log);
        uiSettings.Load();

        return new FakeServices
        {
            Options = options,
            Log = log,
            Settings = settings,
            UiSettings = uiSettings,
            ConfigWatcher = new ConfigHotReloadService(settings, log),
            UpdateChecker = new FakeUpdateChecker(),
            UpdateDownloader = new FakeUpdateDownloader(),
        };
    }
}
