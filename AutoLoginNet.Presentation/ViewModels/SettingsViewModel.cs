using AutoLoginNet.Configuration;
using AutoLoginNet.Configuration.Yaml;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Updates;
using System.Diagnostics.CodeAnalysis;

using AutoLoginNet.Presentation.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

// 项目基类与工具包的 ObservableObject 同名：这里用别名指向项目基类（它额外提供 OnPropertiesChanged），
// 避免同时导入两个命名空间时裸写 ObservableObject 产生二义性。
using ObservableObject = AutoLoginNet.Presentation.Mvvm.ObservableObject;
// 全局忙碌条包装已抽到 Mvvm/UiOperationScope：用别名引入，避免整包导入 Mvvm 后与工具包同名类型冲突。
using UiOperationScope = AutoLoginNet.Presentation.Mvvm.UiOperationScope;

namespace AutoLoginNet.Presentation.ViewModels;

/// <summary>设置页视图模型：界面偏好、开机自启、认证服务器与工具配置。</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ICoreServices _core;
    private readonly IUpdateServices _update;
    private readonly IUiServices _ui;

    private string? _downloadUrl;
    private string? _downloadFileName;
    private long _downloadSizeBytes;
    private string? _downloadDigest;

    /// <summary>界面主题绑定字段；源生成器按 <c>_camelCase</c> 生成 PascalCase 同名属性。</summary>
    [ObservableProperty]
    private ThemeMode _theme;

    [ObservableProperty]
    private string _authHost = string.Empty;

    [ObservableProperty]
    private int _authPort;

    [ObservableProperty]
    private string _loginPath = string.Empty;

    [ObservableProperty]
    private string _httpTimeoutSeconds = string.Empty;

    [ObservableProperty]
    private string _campusSpeedTestUrl = string.Empty;

    [ObservableProperty]
    private string _internetSpeedTestUrl = string.Empty;

    [ObservableProperty]
    private bool _autoDetectOnStartup;

    /// <summary>
    /// 点关闭按钮时收进系统托盘而不是退出程序。
    /// 托盘不可用时（图标没能加上）程序会照常退出，避免窗口关不掉。
    /// </summary>
    [ObservableProperty]
    private bool _closeToTray;

    [ObservableProperty]
    private bool _rememberCredential;

    /// <summary>
    /// 登录/注销结果用托盘气泡通知。窗口收在托盘或程序在后台时，这是用户唯一能看到结果的渠道。
    /// </summary>
    [ObservableProperty]
    private bool _notifyLoginResult;

    /// <summary>
    /// 更新通道：0 正式版，1 测试版。切换后立即重建更新检查器，下一次「检查更新」即按新通道请求。
    /// </summary>
    [ObservableProperty]
    private int _updateChannelIndex;

    /// <summary>
    /// 开发者日志：开启后记录 Debug 级别的详细诊断信息（网络探测、认证请求、DNS、hosts 与 SNI 修复过程）。
    /// 变更立即生效并写入 app.yaml，无需点「保存设置」。
    /// </summary>
    [ObservableProperty]
    private bool _developerLog;

    private string _statusMessage = string.Empty;
    private string _statusTitle = string.Empty;
    private bool _isStatusOpen;
    private bool _statusIsError;
    private string _updateStatus = "点击「检查更新」从 GitHub 获取最新发布版本。";
    private bool _isCheckingUpdate;
    private bool _hasUpdate;
    private bool _hasInstallableUpdate;
    private bool _isDownloadingUpdate;

    /// <summary>属性变更钩子：保留原 setter 里的副作用与执行顺序。</summary>
    partial void OnThemeChanged(ThemeMode value)
    {
        _ui.Theme.Apply(value);
        _ui.UiSettings.Current.Theme = value.ToString();
        Persist();
    }

    partial void OnAutoDetectOnStartupChanged(bool value)
    {
        _ui.UiSettings.Current.AutoDetectOnStartup = value;
        Persist();
    }

    partial void OnCloseToTrayChanged(bool value)
    {
        _ui.UiSettings.Current.CloseToTray = value;
        Persist();
    }

    partial void OnRememberCredentialChanged(bool value)
    {
        _ui.UiSettings.Current.RememberCredential = value;
        Persist();
    }

    partial void OnNotifyLoginResultChanged(bool value)
    {
        _ui.UiSettings.Current.NotifyLoginResult = value;
        Persist();
    }

    /// <summary>开发者日志开关：立即写盘并同步日志器的详细级别。</summary>
    partial void OnDeveloperLogChanged(bool value)
    {
        _core.Options.Logging.DeveloperLog = value;
        SettingsSaveResult save = _core.SaveSettings(_core.Options);
        _core.Log.SetVerbose(value);

        if (save.Succeeded)
        {
            _core.Log.Info(value ? "已开启开发者日志（详细诊断）" : "已关闭开发者日志", "设置");
        }
        else
        {
            // 配置读取失败时保存会被拒绝：本次修改只在当前运行内生效
            ShowStatus(
                "开发者日志未能保存",
                $"{save.ErrorMessage}。本次修改只在当前运行内生效，重启后会恢复原值。",
                isError: true);
        }
    }

    /// <summary>更新通道切换：立即重建更新检查器；保存失败时把下拉框与内存通道一起退回。</summary>
    partial void OnUpdateChannelIndexChanged(int value)
    {
        UpdateChannel channel = value == 1 ? UpdateChannel.Beta : UpdateChannel.Stable;
        _update.SetUpdateChannel(channel);

        SettingsSaveResult save = _core.SaveSettings(_core.Options);
        if (!save.Succeeded)
        {
            // 保存失败就把下拉框与内存里的通道都恢复成切换前的值，避免界面与实际不一致
            UpdateChannel previousChannel = channel == UpdateChannel.Beta ? UpdateChannel.Stable : UpdateChannel.Beta;
            // 钩子里不再有 CallerMemberName，必须显式传属性名，否则通知的是钩子方法名
#pragma warning disable MVVMTK0034 // 回退时直写字段，避免再次触发切换钩子
            SetProperty(ref _updateChannelIndex, (int)previousChannel, nameof(UpdateChannelIndex));
#pragma warning restore MVVMTK0034
            _update.SetUpdateChannel(previousChannel);

            ShowStatus(
                "更新通道未能保存",
                $"{save.ErrorMessage}。本次选择只在当前运行内生效，重启后会恢复原值。",
                isError: true);
            return;
        }

        UpdateStatus = channel == UpdateChannel.Beta
            ? "已切换到测试通道：检查更新时包含预发布版本。"
            : "已切换到正式通道：只检查正式版本。";
    }

    public SettingsViewModel(IUpdateServices update, ICoreServices core, IUiServices ui)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _update = update ?? throw new ArgumentNullException(nameof(update));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));

        _theme = ParseTheme(_ui.UiSettings.Current.Theme);
        _autoDetectOnStartup = _ui.UiSettings.Current.AutoDetectOnStartup;
        _closeToTray = _ui.UiSettings.Current.CloseToTray;
        _rememberCredential = _ui.UiSettings.Current.RememberCredential;
        _notifyLoginResult = _ui.UiSettings.Current.NotifyLoginResult;
        LoadFromOptions();
        UpdateConfigCheckText();

        // 外部改了 YAML：只提示，真正应用由用户点「重新加载配置」
        _core.ConfigChangedExternally += (_, _) =>
        {
            _ui.Dispatcher.TryEnqueue(() =>
            {
                ConfigCheckText = "检测到配置文件在外部被修改。点「重新加载配置」应用新设置。";
            });
        };

        // 命令由 [RelayCommand] 源生成器生成，不再在构造函数里手工实例化。
    }

    public string VersionText => $"版本 {_core.Version}";

    /// <summary>更新检查的状态说明。</summary>
    public string UpdateStatus
    {
        get => _updateStatus;
        private set => SetProperty(ref _updateStatus, value);
    }

    /// <summary>是否正在检查更新（检查期间禁用按钮）。</summary>
    public bool IsCheckingUpdate
    {
        get => _isCheckingUpdate;
        private set
        {
            if (SetProperty(ref _isCheckingUpdate, value))
            {
                OnPropertyChanged(nameof(CanCheckUpdate));
                OnPropertyChanged(nameof(CanSwitchUpdateChannel));
                RaiseUpdateCommandsCanExecute();
                // 检查结束后「下载安装」的可用性也随之变化（检查期间该按钮应保持禁用）
                OnPropertyChanged(nameof(CanDownloadUpdate));
                RaiseUpdateCommandsCanExecute();
            }
        }
    }

    /// <summary>检查更新期间不允许切换通道，避免在飞请求按旧通道返回或客户端被替换。</summary>
    public bool CanSwitchUpdateChannel => !_isCheckingUpdate;

    /// <summary>「检查更新」按钮是否可用。</summary>
    public bool CanCheckUpdate => !_isCheckingUpdate;

    /// <summary>是否发现新版本（控制「打开下载页」按钮的显示）。</summary>
    public bool HasUpdate
    {
        get => _hasUpdate;
        private set => SetProperty(ref _hasUpdate, value);
    }

    /// <summary>GitHub Releases 页面地址（「打开下载页」按钮用）。</summary>
    public string ReleasePageUrl => GitHubUpdateChecker.ReleasesPageUrl;

    /// <summary>是否提供了一键下载安装包（有更新且发布里含 MSI 资产）。</summary>
    public bool HasInstallableUpdate
    {
        get => _hasInstallableUpdate;
        private set
        {
            if (SetProperty(ref _hasInstallableUpdate, value))
            {
                OnPropertyChanged(nameof(CanDownloadUpdate));
                RaiseUpdateCommandsCanExecute();
            }
        }
    }

    /// <summary>是否正在下载安装包。</summary>
    public bool IsDownloadingUpdate
    {
        get => _isDownloadingUpdate;
        private set
        {
            if (SetProperty(ref _isDownloadingUpdate, value))
            {
                OnPropertyChanged(nameof(CanDownloadUpdate));
                RaiseUpdateCommandsCanExecute();
            }
        }
    }

    /// <summary>「下载安装」按钮是否可用。</summary>
    public bool CanDownloadUpdate => _hasInstallableUpdate && !_isDownloadingUpdate && !_isCheckingUpdate;

    /// <summary>配置文件所在目录（六个 YAML 文件都在这里）。</summary>
    public string ConfigDirectory => _core.Settings.DirectoryPath;

    public string LogFilePath => _core.Log.LogFilePath;

    /// <summary>数据根目录（与安装位置一致）：Appdata / Log / Backup 三个子目录都在它下面。</summary>
    public string RootDirectory => AppPaths.RootDirectory;

    /// <summary>下拉框索引 ↔ 主题（0 跟随系统 / 1 浅色 / 2 深色）。</summary>
    public int ThemeIndex
    {
        get => Theme switch
        {
            ThemeMode.Light => 1,
            ThemeMode.Dark => 2,
            _ => 0,
        };
        set => Theme = value switch
        {
            1 => ThemeMode.Light,
            2 => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
    }

    public bool IsStatusOpen
    {
        get => _isStatusOpen;
        private set => SetProperty(ref _isStatusOpen, value);
    }

    public bool StatusIsError
    {
        get => _statusIsError;
        private set => SetProperty(ref _statusIsError, value);
    }

    public string StatusTitle
    {
        get => _statusTitle;
        private set => SetProperty(ref _statusTitle, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    private string _configCheckText = string.Empty;

    /// <summary>配置体检结论：启动时校验六个 YAML，问题在这里展示。</summary>
    public string ConfigCheckText
    {
        get => _configCheckText;
        private set => SetProperty(ref _configCheckText, value);
    }

    /// <summary>打开安装目录：Appdata / Log / Backup 三个子目录都在它下面，看起来更直观。</summary>
    [RelayCommand]
    private void OpenDataFolder() => _ui.Shell.OpenFolder(AppPaths.RootDirectory);

    /// <summary>
    /// 检查更新。
    /// <para>从 GitHub 检查是否有新版本。</para>
    /// <para>网络与解析异常都由更新检查服务收敛为失败结果，这里只保留兜底日志。</para>
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCheckUpdate))]
    public async Task CheckUpdateAsync()
    {
        if (_isCheckingUpdate)
        {
            return;
        }

        try
        {
            IsCheckingUpdate = true;
            HasUpdate = false;
            UpdateStatus = "正在检查更新…";
            try
            {
                // 传入进程级取消标记：退出时在飞的检查立刻结束
                UpdateCheckResult result = await _update.UpdateChecker.CheckAsync(_core.LifetimeToken);
                UpdateStatus = result.Message;
                HasUpdate = result.Succeeded && result.HasUpdate;

                // 有更新且发布里带 MSI 安装包时才启用一键下载安装
                _downloadUrl = result.DownloadUrl;
                _downloadFileName = result.DownloadFileName;
                _downloadSizeBytes = result.DownloadSizeBytes;
                _downloadDigest = result.DownloadDigest;
                HasInstallableUpdate = result.Succeeded && result.HasUpdate && !string.IsNullOrWhiteSpace(result.DownloadUrl);
            }
            catch (OperationCanceledException) when (_core.LifetimeToken.IsCancellationRequested)
            {
                // 进程退出：取消不算检查失败，只记一条信息日志
                _core.Log.Info("检查更新已取消", "更新");
                UpdateStatus = "检查更新已取消。";
            }
            catch (Exception ex)
            {
                _core.Log.Error($"检查更新失败：{ex}", "更新");
                UpdateStatus = $"检查更新失败：{ex.Message}";
            }
        }
        catch (Exception ex)
        {
            _core.Log.Error($"检查更新时出错：{ex}", "更新");
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    /// <summary>
    /// 下载当前最新版本的安装包；失败只体现在状态文本里并返回 null。
    /// <para>下载完成后由页面负责确认并启动安装程序。</para>
    /// </summary>
    public async Task<string?> DownloadUpdateAsync()
    {
        if (_isDownloadingUpdate
            || string.IsNullOrWhiteSpace(_downloadUrl)
            || string.IsNullOrWhiteSpace(_downloadFileName))
        {
            return null;
        }

        IsDownloadingUpdate = true;
        UpdateStatus = "正在下载安装包…";
        try
        {
            var progress = new Progress<double>(fraction =>
            {
                UpdateStatus = $"正在下载安装包… {fraction * 100:F0}%";
            });

            UpdateDownloadResult result = await _update.UpdateDownloader.DownloadAsync(
                _downloadUrl,
                _downloadFileName,
                AppPaths.UpdateDirectory,
                _downloadSizeBytes,
                _downloadDigest,
                progress,
                _core.LifetimeToken);

            UpdateStatus = result.Message;
            return result.Succeeded ? result.FilePath : null;
        }
        catch (OperationCanceledException) when (_core.LifetimeToken.IsCancellationRequested)
        {
            // 进程退出：取消不算下载失败，下载器自身会清掉 .part 临时文件
            _core.Log.Info("下载安装包已取消", "更新");
            UpdateStatus = "下载已取消。";
            return null;
        }
        catch (Exception ex)
        {
            _core.Log.Error($"下载安装包失败：{ex}", "更新");
            UpdateStatus = $"下载失败：{ex.Message}";
            return null;
        }
        finally
        {
            IsDownloadingUpdate = false;
        }
    }

    /// <summary>保存配置。</summary>
    /// <remarks>命令入口：带全局忙碌条执行保存，异常只记日志，不向界面抛出。</remarks>
    [RelayCommand]
    public void Save()
    {
        try
        {
            UiOperationScope.RunWithBusy(_ui.Busy, SaveCore);
        }
        catch (Exception ex)
        {
            _core.Log.Error($"保存设置失败：{ex}", "设置");
        }
    }

    /// <summary>导出诊断包。</summary>
    /// <remarks>日志尾、脱敏后的配置、网络快照与版本信息打成 zip，便于回传排查。</remarks>
    [RelayCommand]
    private async Task ExportDiagnosticsAsync()
    {
        string outputDirectory = Path.Combine(AutoLoginNet.AppPaths.RootDirectory, "Diagnostics");
        try
        {
            Directory.CreateDirectory(outputDirectory);

            DiagnosticsBundleResult result = await _core.Diagnostics.CreateAsync(outputDirectory);

            ShowStatus(
                result.Succeeded ? "诊断包已导出" : "诊断包导出失败",
                result.Succeeded ? $"{result.Message}。导出目录：{outputDirectory}" : result.Message,
                isError: !result.Succeeded);
        }
        catch (Exception ex)
        {
            _core.Log.Error($"导出诊断包失败：{ex}", "诊断");
            ShowStatus(
                "诊断包导出失败",
                $"{ex.Message}。导出目录：{outputDirectory}",
                isError: true);
        }
    }

    /// <summary>重新加载配置文件。</summary>
    /// <remarks>重新加载配置文件并刷新体检结果。</remarks>
    [RelayCommand]
    public void ReloadConfig()
    {
        try
        {
            ReloadOptionsResult result = _core.ReloadOptions();
            UpdateConfigCheckText();

            if (!result.Succeeded)
            {
                // 读取失败时保留当前表单字段：运行配置没有改动，界面不能显示回退后的默认值
                ShowStatus(
                    "重新加载配置失败",
                    $"{result.ErrorMessage}。当前生效的配置未改动。",
                    isError: true);
                return;
            }

            LoadFromOptions();
            ShowStatus(
                "配置已重新加载",
                "认证服务器、网络探测、DNS 与更新通道设置已生效；SNI 修复与 hosts 需重新开关一次。",
                isError: false);
        }
        catch (Exception ex)
        {
            _core.Log.Error($"重新加载配置失败：{ex}", "配置");
            ShowStatus("重新加载配置失败", ex.Message, isError: true);
        }
    }

    private static ThemeMode ParseTheme(string? name)
        => Enum.TryParse<ThemeMode>(name, ignoreCase: true, out ThemeMode mode) ? mode : ThemeMode.System;

    /// <summary>更新相关的 CanExecute 变了要主动通知，否则按钮可用性不会跟着状态走。</summary>
    private void RaiseUpdateCommandsCanExecute()
    {
        CheckUpdateCommand.NotifyCanExecuteChanged();
        DownloadInstallCommand.NotifyCanExecuteChanged();
    }

    /// <summary>恢复默认配置（含确认）。</summary>
    [RelayCommand]
    private async Task ResetAsync()
    {
        try
        {
            bool confirmed = await _ui.Dialog.ConfirmAsync(
                "恢复默认配置",
                "将把认证服务器、工具地址等配置恢复为默认值（不会删除已保存的凭据）。确定继续吗？",
                "恢复默认");

            if (!confirmed)
            {
                return;
            }

            UiOperationScope.RunWithBusy(_ui.Busy, ResetToDefaults);
        }
        catch (Exception ex)
        {
            _core.Log.Error($"恢复默认配置失败：{ex}", "设置");
        }
    }

    /// <summary>下载安装包并在确认后启动安装。</summary>
    [RelayCommand(CanExecute = nameof(CanDownloadUpdate))]
    private async Task DownloadInstallAsync()
    {
        try
        {
            string? installerPath = await DownloadUpdateAsync();
            if (installerPath is null)
            {
                return;
            }

            bool confirmed = await _ui.Dialog.ConfirmAsync(
                "下载完成",
                "是否立即启动安装程序？\n\n程序会先完成退出清理并结束进程，再打开安装向导（升级安装会先卸载旧版），请按向导提示完成安装。",
                "立即安装");

            if (!confirmed)
            {
                await _ui.Dialog.ShowMessageAsync(
                    "安装包已下载",
                    $"安装包保存在：\n{installerPath}\n\n可随时双击运行安装。");
                return;
            }

            // 退出清理完成后再由主窗口启动安装器，避免安装向导早于本进程退出而撞文件占用
            await _ui.ShutdownForUpdateAsync(installerPath);
        }
        catch (Exception ex)
        {
            _core.Log.Error($"下载安装包时出错：{ex}", "更新");
        }
    }

    private void ShowStatus(string title, string message, bool isError)
    {
        StatusTitle = title;
        StatusMessage = message;
        StatusIsError = isError;
        IsStatusOpen = true;
    }

    /// <summary>界面偏好变更后立即落盘（主题等无需点保存）。</summary>
    private void Persist() => _ui.UiSettings.Save();
}
