using AutoLoginNet.Configuration;
using AutoLoginNet.Configuration.Yaml;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Presentation.Preferences;
using AutoLoginNet.Presentation.Services;
using AutoLoginNet.Presentation.ViewModels;
using AutoLoginNet.Updates;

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

    [TestMethod]
    public void ReloadConfig_RefillsBoundFieldsFromDisk()
    {
        // 外部改了 YAML 并点「重新加载配置」后，界面必须回填新值；
        // 否则下一次「保存设置」会把界面上的旧值写回磁盘，把外部修改覆盖掉。
        using var dir = new TempDirectory();
        var settings = new FakeSettingsService { DirectoryPath = dir.Path };
        var services = CreateServices(dir, settings);
        var viewModel = new SettingsViewModel(services, services, services);

        settings.Options = ExternallyEditedOptions();
        viewModel.ReloadConfig();

        Assert.AreEqual("10.0.0.9", viewModel.AuthHost);
        Assert.AreEqual(8443, viewModel.AuthPort);
        Assert.AreEqual("30", viewModel.HttpTimeoutSeconds);
        Assert.AreEqual(1, viewModel.UpdateChannelIndex, "热重载后更新通道下拉框要回到磁盘上的真实值");
    }

    [TestMethod]
    public void ResetToDefaults_SyncsSharedOptionsSoLaterSaveCannotUndoIt()
    {
        // 重置后内存配置必须同步成磁盘上的默认值：DNS/hosts/SNI 这些没绑定到界面的配置小节
        // 若还留着旧值，之后任意一次保存就会把它们写回磁盘，把这次重置抵消掉。
        using var dir = new TempDirectory();
        var settings = new FakeSettingsService { DirectoryPath = dir.Path };
        var services = CreateServices(dir, settings);
        services.Options.Auth.Host = "10.9.9.9";
        services.Options.Logging.DeveloperLog = true;
        var viewModel = new SettingsViewModel(services, services, services);

        AppOptions shared = services.Options;
        viewModel.ResetToDefaults();
        viewModel.Save();

        Assert.AreSame(shared, services.Options, "原地同步必须保留服务持有的共享配置实例");
        Assert.AreEqual("10.17.8.18", shared.Auth.Host, "内存配置应同步为默认值");
        Assert.IsFalse(shared.Logging.DeveloperLog, "内存配置应同步为默认值");
        Assert.AreEqual("10.17.8.18", settings.LastSavedOptions?.Auth.Host, "保存写回的必须是重置后的默认值而不是旧配置");
        Assert.IsFalse(settings.LastSavedOptions?.Logging.DeveloperLog ?? true, "保存写回的必须是重置后的默认值而不是旧配置");
    }

    [TestMethod]
    public void ResetToDefaults_WhenWriteFails_KeepsBoundFieldsAndMemoryOptions()
    {
        // 写盘失败时磁盘上的用户配置仍然完好：界面与内存都不能被默认值污染
        using var dir = new TempDirectory();
        var settings = new FakeSettingsService
        {
            DirectoryPath = dir.Path,
            ResetResult = SettingsSaveResult.Fail(new[] { "app.yaml" }, "磁盘只读（测试构造）"),
        };
        var services = CreateServices(dir, settings);
        var viewModel = new SettingsViewModel(services, services, services);
        string hostBefore = viewModel.AuthHost;

        viewModel.ResetToDefaults();

        Assert.AreEqual(hostBefore, viewModel.AuthHost);
        Assert.AreEqual("恢复默认配置失败", viewModel.StatusTitle);
        Assert.IsTrue(viewModel.StatusIsError);
    }

    [TestMethod]
    public void Save_WhenWriteFails_KeepsRuntimeOptionsAndDoesNotRecreateHttpClient()
    {
        // 保存失败时运行中的共享配置不能被界面值污染，也不能重建 HttpClient
        using var dir = new TempDirectory();
        var settings = new FakeSettingsService
        {
            DirectoryPath = dir.Path,
            SaveResult = SettingsSaveResult.Fail(new[] { "auth.yaml" }, "磁盘只读（测试构造）"),
        };
        var services = CreateServices(dir, settings);
        var viewModel = new SettingsViewModel(services, services, services);
        AppOptions shared = services.Options;
        string hostBefore = shared.Auth.Host;
        string campusUrlBefore = shared.Tools.CampusSpeedTestUrl;

        viewModel.AuthHost = "10.0.0.99";
        viewModel.AuthPort = 9443;
        viewModel.HttpTimeoutSeconds = "30";
        viewModel.CampusSpeedTestUrl = "http://changed.invalid";
        viewModel.Save();

        Assert.AreEqual(hostBefore, shared.Auth.Host, "保存失败不得修改运行配置");
        Assert.AreEqual(801, shared.Auth.Port, "保存失败不得修改运行配置");
        Assert.AreEqual(3, shared.Auth.HttpTimeoutSeconds, "保存失败不得修改运行配置");
        Assert.AreEqual(campusUrlBefore, shared.Tools.CampusSpeedTestUrl, "保存失败不得修改运行配置");
        Assert.AreEqual(0, services.Core.RecreateHttpClientCount, "保存失败不得重建 HttpClient");
        Assert.AreEqual("设置保存失败", viewModel.StatusTitle);
        Assert.IsTrue(viewModel.StatusIsError);
    }

    [TestMethod]
    public void Save_WhenSucceeds_SyncsFormValuesIntoSharedRuntimeOptions()
    {
        // 保存成功后共享实例原地更新为界面值；超时变化才重建 HttpClient
        using var dir = new TempDirectory();
        var settings = new FakeSettingsService { DirectoryPath = dir.Path };
        var services = CreateServices(dir, settings);
        var viewModel = new SettingsViewModel(services, services, services);
        AppOptions shared = services.Options;

        viewModel.AuthHost = "10.0.0.88";
        viewModel.AuthPort = 8443;
        viewModel.LoginPath = "/eportal/new";
        viewModel.HttpTimeoutSeconds = "20";
        viewModel.CampusSpeedTestUrl = "http://speed.example";
        viewModel.InternetSpeedTestUrl = "http://internet.example";
        viewModel.Save();

        Assert.AreSame(shared, services.Options, "保存成功应原地更新共享配置实例");
        Assert.AreEqual("10.0.0.88", shared.Auth.Host);
        Assert.AreEqual(8443, shared.Auth.Port);
        Assert.AreEqual("/eportal/new", shared.Auth.LoginPath);
        Assert.AreEqual(20, shared.Auth.HttpTimeoutSeconds);
        Assert.AreEqual("http://speed.example", shared.Tools.CampusSpeedTestUrl);
        Assert.AreEqual("http://internet.example", shared.Tools.InternetSpeedTestUrl);
        Assert.AreEqual(1, services.Core.RecreateHttpClientCount, "超时变化应重建 HttpClient");
        Assert.AreEqual("设置已保存", viewModel.StatusTitle);
        Assert.IsFalse(viewModel.StatusIsError);
    }

    [TestMethod]
    public void ReloadConfig_WhenLoadFails_KeepsBoundFieldsAndShowsError()
    {
        // 磁盘配置损坏时重新加载必须失败且不改动运行配置或表单字段，只展示失败体检与错误状态
        using var dir = new TempDirectory();
        var settings = new FakeSettingsService { DirectoryPath = dir.Path };
        var services = CreateServices(dir, settings);
        var viewModel = new SettingsViewModel(services, services, services);
        viewModel.AuthHost = "10.0.0.7";
        viewModel.AuthPort = 8123;
        viewModel.HttpTimeoutSeconds = "17";
        AppOptions shared = services.Options;
        var failureReport = new ConfigCheckReport(new[]
        {
            new ConfigIssue("auth.yaml", "load", "读取配置文件失败：解析失败", ConfigIssueSeverity.Error),
        });
        settings.Options = ExternallyEditedOptions();
        settings.LoadFailed = true;
        settings.LoadErrorDetail = "auth.yaml：解析失败";
        settings.LastLoadReport = failureReport;

        viewModel.ReloadConfig();

        Assert.AreEqual("10.0.0.7", viewModel.AuthHost, "加载失败时表单字段应保持原值");
        Assert.AreEqual(8123, viewModel.AuthPort, "加载失败时表单字段应保持原值");
        Assert.AreEqual("17", viewModel.HttpTimeoutSeconds, "加载失败时表单字段应保持原值");
        Assert.AreSame(shared, services.Options, "加载失败时运行配置应保持原样");
        Assert.AreEqual("10.17.8.18", shared.Auth.Host, "加载失败时运行配置应保持原样");
        Assert.AreSame(failureReport, services.ConfigCheck, "体检结果应更新为失败报告");
        StringAssert.Contains(viewModel.ConfigCheckText, "读取配置文件失败");
        Assert.AreEqual("重新加载配置失败", viewModel.StatusTitle);
        Assert.IsTrue(viewModel.StatusIsError);
        Assert.IsTrue(((RecordingLogService)services.Log).Contains("重新加载配置失败", LogLevel.Error), "加载失败应记 Error 日志");
    }

    [TestMethod]
    public void ResetToDefaults_WhenReloadFails_ShowsErrorAndKeepsRuntimeOptions()
    {
        // 默认值已写盘但重新加载失败时，本次运行仍使用原配置，界面不能假装已经生效
        using var dir = new TempDirectory();
        var settings = new FakeSettingsService { DirectoryPath = dir.Path };
        var services = CreateServices(dir, settings);
        var viewModel = new SettingsViewModel(services, services, services);
        AppOptions shared = services.Options;
        settings.LoadFailed = true;
        settings.LoadErrorDetail = "auth.yaml：解析失败";

        viewModel.ResetToDefaults();

        Assert.AreSame(shared, services.Options, "重新加载失败时运行配置应保持原样");
        Assert.AreEqual("恢复默认配置后重新加载失败", viewModel.StatusTitle);
        Assert.IsTrue(viewModel.StatusIsError);
    }

    [TestMethod]
    public async Task DownloadInstall_WhenConfirmed_RequestsShutdownWithInstallerPath()
    {
        // 确认安装后应把已下载的安装包路径交给界面服务，由它在退出清理完成后启动安装器
        using var dir = new TempDirectory();
        var settings = new FakeSettingsService { DirectoryPath = dir.Path };
        var services = CreateServices(dir, settings);
        string installerPath = dir.File("AutoLoginNet-9.9.9.msi");
        services.UpdateChecker = new FakeUpdateChecker
        {
            Result = UpdateCheckResult.Available(
                "9.9.9", "1.0.0", "https://example.invalid/AutoLoginNet-9.9.9.msi", "AutoLoginNet-9.9.9.msi", 1024),
        };
        services.UpdateDownloader = new FakeUpdateDownloader
        {
            Result = new UpdateDownloadResult(true, installerPath, "下载完成"),
        };
        var viewModel = new SettingsViewModel(services, services, services);

        await viewModel.CheckUpdateAsync();
        await viewModel.DownloadInstallCommand.ExecuteAsync(null);

        Assert.AreEqual(1, services.Ui.ShutdownForUpdateCount, "确认安装后应请求退出并启动安装器");
        Assert.AreEqual(installerPath, services.Ui.UpdateInstallerPath, "安装请求应带上已下载的安装包路径");
    }

    [TestMethod]
    public async Task CheckUpdate_DisablesChannelSwitchUntilCheckCompletes()
    {
        using var dir = new TempDirectory();
        var settings = new FakeSettingsService { DirectoryPath = dir.Path };
        var services = CreateServices(dir, settings);
        var pending = new TaskCompletionSource<UpdateCheckResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        services.UpdateChecker = new FakeUpdateChecker { Pending = pending };
        var viewModel = new SettingsViewModel(services, services, services);

        Assert.IsTrue(viewModel.CanSwitchUpdateChannel);
        Task check = viewModel.CheckUpdateAsync();
        Assert.IsFalse(viewModel.CanSwitchUpdateChannel, "检查更新期间应禁用更新通道下拉框");

        pending.SetResult(UpdateCheckResult.UpToDate("2.3.0", "2.3.0"));
        await check;
        Assert.IsTrue(viewModel.CanSwitchUpdateChannel, "检查结束后应恢复通道切换");
    }

    /// <summary>外部编辑器改过的一份配置：与默认值在界面上可见的几个字段都不同。</summary>
    private static AppOptions ExternallyEditedOptions()
    {
        var options = new AppOptions();
        options.Normalize();
        options.Auth.Host = "10.0.0.9";
        options.Auth.Port = 8443;
        options.Auth.HttpTimeoutSeconds = 30;
        options.Update.Channel = UpdateChannel.Beta;
        return options;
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
