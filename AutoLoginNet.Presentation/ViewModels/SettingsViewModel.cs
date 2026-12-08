using AutoLoginNet.Presentation.Mvvm;
using AutoLoginNet.Configuration;
using AutoLoginNet.Configuration.Yaml;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Updates;
using System.Diagnostics.CodeAnalysis;
using System.Windows.Input;

using AutoLoginNet.Presentation.Services;

namespace AutoLoginNet.Presentation.ViewModels;

/// <summary>设置页视图模型：界面偏好、开机自启、认证服务器与工具配置。</summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly ICoreServices _core;
    private readonly IUpdateServices _update;
    private readonly IUiServices _ui;

    private ThemeMode _theme;
    private string _authHost;
    private int _authPort;
    private string _loginPath;
    private string _httpTimeoutSeconds;
    private string _campusSpeedTestUrl;
    private string _internetSpeedTestUrl;
    private bool _autoDetectOnStartup;
    private bool _closeToTray;
    private bool _rememberCredential;
    private bool _notifyLoginResult;
    private int _updateChannelIndex;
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
    private string? _downloadUrl;
    private string? _downloadFileName;
    private long _downloadSizeBytes;
    private string? _downloadDigest;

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

        // 打开安装目录：Appdata / Log / Backup 三个子目录都在它下面，看起来更直观
        OpenDataFolderCommand = new RelayCommand(() => _ui.Shell.OpenFolder(AppPaths.RootDirectory));

        SaveCommand = new AsyncRelayCommand(
            () =>
            {
                try
                {
                    RunWithBusy(Save);
                }
                catch (Exception ex)
                {
                    _core.Log.Error($"保存设置失败：{ex}", "设置");
                }

                return Task.CompletedTask;
            });

        ResetCommand = new AsyncRelayCommand(
            ResetWithConfirmAsync,
            null,
            ex => _core.Log.Error($"恢复默认配置失败：{ex}", "设置"));

        CheckUpdateCommand = new AsyncRelayCommand(
            CheckUpdateAsync,
            () => CanCheckUpdate,
            ex => _core.Log.Error($"检查更新时出错：{ex}", "更新"));

        DownloadInstallCommand = new AsyncRelayCommand(
            DownloadInstallAsync,
            () => CanDownloadUpdate,
            ex => _core.Log.Error($"下载安装包时出错：{ex}", "更新"));

        ExportDiagnosticsCommand = new AsyncRelayCommand(
            ExportDiagnosticsAsync,
            null,
            ex =>
            {
                _core.Log.Error($"导出诊断包失败：{ex}", "诊断");
                ShowStatus("诊断包导出失败", ex.Message, isError: true);
            });

        ReloadConfigCommand = new RelayCommand(
            () =>
            {
                try
                {
                    ReloadConfig();
                }
                catch (Exception ex)
                {
                    _core.Log.Error($"重新加载配置失败：{ex}", "配置");
                }
            });
    }

    /// <summary>保存配置。</summary>
    public ICommand SaveCommand { get; }

    /// <summary>恢复默认配置（含确认）。</summary>
    public ICommand ResetCommand { get; }

    /// <summary>检查更新。</summary>
    public ICommand CheckUpdateCommand { get; }

    /// <summary>下载安装包并在确认后启动安装。</summary>
    public ICommand DownloadInstallCommand { get; }

    /// <summary>导出诊断包。</summary>
    public ICommand ExportDiagnosticsCommand { get; }

    /// <summary>重新加载配置文件。</summary>
    public ICommand ReloadConfigCommand { get; }

    public ICommand OpenDataFolderCommand { get; }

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
                RaiseUpdateCommandsCanExecute();
                // 检查结束后「下载安装」的可用性也随之变化（检查期间该按钮应保持禁用）
                OnPropertyChanged(nameof(CanDownloadUpdate));
                RaiseUpdateCommandsCanExecute();
            }
        }
    }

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

    public ThemeMode Theme
    {
        get => _theme;
        set
        {
            if (SetProperty(ref _theme, value))
            {
                _ui.Theme.Apply(value);
                _ui.UiSettings.Current.Theme = value.ToString();
                Persist();
            }
        }
    }

    /// <summary>下拉框索引 ↔ 主题（0 跟随系统 / 1 浅色 / 2 深色）。</summary>
    public int ThemeIndex
    {
        get => _theme switch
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

    public string AuthHost
    {
        get => _authHost;
        set => SetProperty(ref _authHost, value);
    }

    public int AuthPort
    {
        get => _authPort;
        set => SetProperty(ref _authPort, value);
    }

    public string LoginPath
    {
        get => _loginPath;
        set => SetProperty(ref _loginPath, value);
    }

    public string HttpTimeoutSeconds
    {
        get => _httpTimeoutSeconds;
        set => SetProperty(ref _httpTimeoutSeconds, value);
    }

    public string CampusSpeedTestUrl
    {
        get => _campusSpeedTestUrl;
        set => SetProperty(ref _campusSpeedTestUrl, value);
    }

    public string InternetSpeedTestUrl
    {
        get => _internetSpeedTestUrl;
        set => SetProperty(ref _internetSpeedTestUrl, value);
    }


    public bool AutoDetectOnStartup
    {
        get => _autoDetectOnStartup;
        set
        {
            if (SetProperty(ref _autoDetectOnStartup, value))
            {
                _ui.UiSettings.Current.AutoDetectOnStartup = value;
                Persist();
            }
        }
    }

    /// <summary>
    /// 点关闭按钮时收进系统托盘而不是退出程序。
    /// 托盘不可用时（图标没能加上）程序会照常退出，避免窗口关不掉。
    /// </summary>
    public bool CloseToTray
    {
        get => _closeToTray;
        set
        {
            if (SetProperty(ref _closeToTray, value))
            {
                _ui.UiSettings.Current.CloseToTray = value;
                Persist();
            }
        }
    }

    public bool RememberCredential
    {
        get => _rememberCredential;
        set
        {
            if (SetProperty(ref _rememberCredential, value))
            {
                _ui.UiSettings.Current.RememberCredential = value;
                Persist();
            }
        }
    }

    /// <summary>
    /// 登录/注销结果用托盘气泡通知。窗口收在托盘或程序在后台时，这是用户唯一能看到结果的渠道。
    /// </summary>
    public bool NotifyLoginResult
    {
        get => _notifyLoginResult;
        set
        {
            if (SetProperty(ref _notifyLoginResult, value))
            {
                _ui.UiSettings.Current.NotifyLoginResult = value;
                Persist();
            }
        }
    }

    /// <summary>
    /// 开发者日志：开启后记录 Debug 级别的详细诊断信息（网络探测、认证请求、DNS、hosts 与 SNI 修复过程）。
    /// 变更立即生效并写入 app.yaml，无需点「保存设置」。
    /// </summary>
    public bool DeveloperLog
    {
        get => _developerLog;
        set
        {
            if (!SetProperty(ref _developerLog, value))
            {
                return;
            }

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


    /// <summary>
    /// 从 GitHub 检查是否有新版本。
    /// <para>网络与解析异常都由更新检查服务收敛为失败结果，这里只保留兜底日志。</para>
    /// </summary>
    public async Task CheckUpdateAsync()
    {
        if (_isCheckingUpdate)
        {
            return;
        }

        IsCheckingUpdate = true;
        HasUpdate = false;
        UpdateStatus = "正在检查更新…";
        try
        {
            UpdateCheckResult result = await _update.UpdateChecker.CheckAsync();
            UpdateStatus = result.Message;
            HasUpdate = result.Succeeded && result.HasUpdate;

            // 有更新且发布里带 MSI 安装包时才启用一键下载安装
            _downloadUrl = result.DownloadUrl;
            _downloadFileName = result.DownloadFileName;
            _downloadSizeBytes = result.DownloadSizeBytes;
            _downloadDigest = result.DownloadDigest;
            HasInstallableUpdate = result.Succeeded && result.HasUpdate && !string.IsNullOrWhiteSpace(result.DownloadUrl);
        }
        catch (Exception ex)
        {
            _core.Log.Error($"检查更新失败：{ex}", "更新");
            UpdateStatus = $"检查更新失败：{ex.Message}";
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
                System.IO.Path.GetTempPath(),
                _downloadSizeBytes,
                _downloadDigest,
                progress);

            UpdateStatus = result.Message;
            return result.Succeeded ? result.FilePath : null;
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

    /// <summary>保存认证与工具配置。</summary>
    public void Save()
    {
        if (!int.TryParse(_httpTimeoutSeconds, out int timeout) || timeout is < 1 or > 120)
        {
            ShowStatus("超时时间无效", "HTTP 超时请填写 1–120 之间的整数（秒）。", isError: true);
            return;
        }

        if (string.IsNullOrWhiteSpace(_authHost))
        {
            ShowStatus("服务器地址无效", "认证服务器地址不能为空。", isError: true);
            return;
        }

        AppOptions options = _core.Options;
        bool timeoutChanged = options.Auth.HttpTimeoutSeconds != timeout;

        options.Auth.Host = _authHost.Trim();
        options.Auth.Port = Math.Clamp(_authPort, 1, 65535);
        options.Auth.LoginPath = _loginPath.Trim();
        options.Auth.HttpTimeoutSeconds = timeout;
        options.Tools.CampusSpeedTestUrl = _campusSpeedTestUrl.Trim();
        options.Tools.InternetSpeedTestUrl = _internetSpeedTestUrl.Trim();
        options.Normalize();

        SettingsSaveResult result = _core.SaveSettings(options);

        if (timeoutChanged)
        {
            // HttpClient 的超时无法在实例创建后修改，需要重建
            _core.RecreateHttpClient();
        }

        if (!result.Succeeded)
        {
            ShowStatus(
                "设置保存失败",
                $"{result.ErrorMessage}。其余已写入的文件不受影响，配置目录：{_core.Settings.DirectoryPath}",
                isError: true);
            return;
        }

        ShowStatus(
            "设置已保存",
            $"配置已写入 {_core.Settings.DirectoryPath}{(timeoutChanged ? "，HTTP 超时已生效。" : "。")}",
            isError: false);
    }

    /// <summary>导出诊断包：日志尾、脱敏后的配置、网络快照与版本信息打成 zip，便于回传排查。</summary>
    public async Task ExportDiagnosticsAsync()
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

    /// <summary>
    /// 更新通道：0 正式版，1 测试版。切换后立即重建更新检查器，下一次「检查更新」即按新通道请求。
    /// </summary>
    public int UpdateChannelIndex
    {
        get => _updateChannelIndex;
        set
        {
            if (!SetProperty(ref _updateChannelIndex, value))
            {
                return;
            }

            UpdateChannel channel = value == 1 ? UpdateChannel.Beta : UpdateChannel.Stable;
            _update.SetUpdateChannel(channel);

            SettingsSaveResult save = _core.SaveSettings(_core.Options);
            if (!save.Succeeded)
            {
                // 保存失败就把下拉框与内存里的通道都恢复成切换前的值，避免界面与实际不一致
                UpdateChannel previousChannel = channel == UpdateChannel.Beta ? UpdateChannel.Stable : UpdateChannel.Beta;
                SetProperty(ref _updateChannelIndex, (int)previousChannel);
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
    }

    private string _configCheckText = string.Empty;

    /// <summary>配置体检结论：启动时校验六个 YAML，问题在这里展示。</summary>
    public string ConfigCheckText
    {
        get => _configCheckText;
        private set => SetProperty(ref _configCheckText, value);
    }

    /// <summary>
    /// 把内存配置回填到绑定字段并通知界面。
    /// <para>
    /// 构造、「重新加载配置」、「恢复默认配置」三条路径共用：任何一条只刷新内存配置而不回填界面，
    /// 下一次「保存设置」就会把界面上的旧值原样写回磁盘，把刚生效的外部修改或默认值覆盖掉。
    /// </para>
    /// </summary>
    [MemberNotNull(
        nameof(_authHost),
        nameof(_loginPath),
        nameof(_httpTimeoutSeconds),
        nameof(_campusSpeedTestUrl),
        nameof(_internetSpeedTestUrl))]
    private void LoadFromOptions()
    {
        AppOptions options = _core.Options;
        _authHost = options.Auth.Host;
        _authPort = options.Auth.Port;
        _loginPath = options.Auth.LoginPath;
        _httpTimeoutSeconds = options.Auth.HttpTimeoutSeconds.ToString();
        _developerLog = options.Logging.DeveloperLog;
        _campusSpeedTestUrl = options.Tools.CampusSpeedTestUrl;
        _internetSpeedTestUrl = options.Tools.InternetSpeedTestUrl;
        // 直接写字段：走属性会触发一次保存，而这里的值已经来自磁盘
        _updateChannelIndex = options.Update.Channel == UpdateChannel.Beta ? 1 : 0;

        OnPropertiesChanged(
            nameof(AuthHost),
            nameof(AuthPort),
            nameof(LoginPath),
            nameof(HttpTimeoutSeconds),
            nameof(DeveloperLog),
            nameof(CampusSpeedTestUrl),
            nameof(InternetSpeedTestUrl),
            nameof(UpdateChannelIndex));
    }

    /// <summary>重新加载配置文件并刷新体检结果。</summary>
    public void ReloadConfig()
    {
        try
        {
            _core.ReloadOptions();
            LoadFromOptions();
            UpdateConfigCheckText();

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
        (CheckUpdateCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (DownloadInstallCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    /// <summary>带全局忙碌条地执行一次同步操作。</summary>
    private void RunWithBusy(Action action)
    {
        _ui.Busy.SetBusy(true);
        try
        {
            action();
        }
        finally
        {
            _ui.Busy.SetBusy(false);
        }
    }

    private async Task ResetWithConfirmAsync()
    {
        bool confirmed = await _ui.Dialog.ConfirmAsync(
            "恢复默认配置",
            "将把认证服务器、工具地址等配置恢复为默认值（不会删除已保存的凭据）。确定继续吗？",
            "恢复默认");

        if (!confirmed)
        {
            return;
        }

        RunWithBusy(ResetToDefaults);
    }

    private async Task DownloadInstallAsync()
    {
        string? installerPath = await DownloadUpdateAsync();
        if (installerPath is null)
        {
            return;
        }

        bool confirmed = await _ui.Dialog.ConfirmAsync(
            "下载完成",
            "是否立即启动安装程序？\n\n安装向导启动后本程序会退出（升级安装需要先卸载旧版），请按向导提示完成安装。",
            "立即安装");

        if (!confirmed)
        {
            await _ui.Dialog.ShowMessageAsync(
                "安装包已下载",
                $"安装包保存在：\n{installerPath}\n\n可随时双击运行安装。");
            return;
        }

        if (!_ui.Shell.TryRunFile(installerPath))
        {
            await _ui.Dialog.ShowMessageAsync(
                "无法启动安装程序",
                $"安装包已下载到：\n{installerPath}\n\n请手动双击运行。");
            return;
        }

        _ui.Shutdown();
    }

    private void UpdateConfigCheckText()
    {
        ConfigCheckReport report = _core.ConfigCheck;
        if (!report.HasIssues)
        {
            ConfigCheckText = "配置体检：未发现问题。";
            return;
        }

        string details = string.Join(
            "；",
            report.Issues.Take(3).Select(issue => $"{issue.FileName} {issue.Field}：{issue.Message}"));

        ConfigCheckText = report.Issues.Count > 3
            ? $"配置体检：{report.Summary}。{details} 等共 {report.Issues.Count} 项。"
            : $"配置体检：{report.Summary}。{details}。";
    }

    /// <summary>恢复默认配置（不含已保存的凭据）。</summary>
    public void ResetToDefaults()
    {
        SettingsSaveResult result = _core.Settings.ResetToDefaults(new AppOptions());
        _core.ConfigWatcher.NotifySelfWrite();

        if (!result.Succeeded)
        {
            // 磁盘没被完整重置：内存配置与界面都保持原样，否则下一次保存会把默认值写回，
            // 覆盖掉磁盘上仍然完好的用户配置。
            ShowStatus(
                "恢复默认配置失败",
                $"{result.ErrorMessage}。重启后可能不会保留默认值；已保存的凭据未被删除。",
                isError: true);
            return;
        }

        // 必须回读：只回填界面字段的话，内存里 DNS/hosts/SNI 等没有绑定到界面的配置小节
        // 仍是旧值，之后任意一次保存都会把它们原样写回磁盘，把这次重置抵消掉。
        _core.ReloadOptions();
        LoadFromOptions();
        UpdateConfigCheckText();

        ShowStatus(
            "已恢复默认配置",
            "默认值已生效；SNI 修复与 hosts 需重新开关一次。已保存的凭据未被删除。",
            isError: false);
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
