using AutoLoginNet.Presentation.Mvvm;
using AutoLoginNet.Auth;
using AutoLoginNet.Credentials;
using AutoLoginNet.Network;
using AutoLoginNet.Services;

using AutoLoginNet.Presentation.Services;

namespace AutoLoginNet.Presentation.ViewModels;

/// <summary>登录按钮的当前状态。</summary>
public enum LoginStage
{
    /// <summary>空闲，可点击。</summary>
    Idle,

    /// <summary>正在检测网络。</summary>
    Detecting,

    /// <summary>正在提交认证。</summary>
    Authenticating,

    /// <summary>正在注销（断开认证）。</summary>
    LoggingOut,

    /// <summary>已成功（含已在线）。</summary>
    Succeeded,

    /// <summary>失败。</summary>
    Failed,
}

/// <summary>
/// 首页视图模型：把「检测网络 → 提交认证 → 反馈结果」组织成一次可观察的操作，
/// 并统一维护账号/密码/运营商表单状态。
/// </summary>
public sealed class DashboardViewModel : ObservableObject
{
    private readonly ICoreServices _core;
    private readonly IAuthServices _auth;
    private readonly IUiServices _ui;
    private readonly ConnectivityViewModel _connectivity;

    private string _userName = string.Empty;
    private string _password = string.Empty;
    private OperatorKind _operator = OperatorKind.Campus;
    private bool _rememberCredential = true;
    private bool _hasSavedCredential;
    private bool _skipNetworkCheck;
    private LoginStage _stage = LoginStage.Idle;
    private LoginResult? _lastResult;
    private string _statusTitle = "准备就绪";
    private string _statusMessage = "填写账号密码后点击「立即登录」，或直接检测当前网络状态。";
    private bool _hasSavedPassword;
    private bool _autoStartEnabled;
    private bool _autoLoginOnStartup;
    private bool _startMinimizedToTray;
    private bool _autoLoginTriggered;
    private bool _hasStatusResult;

    /// <summary>
    /// 会话时长的刷新由页面用 DispatcherTimer 驱动：视图模型不持有 UI 计时器，
    /// 构造时也就能脱离 WinUI 宿主（便于单元测试）。
    /// </summary>
    private string _sessionStatusText = "未登录";
    private string _sessionAccountText = "—";
    private string _sessionServerText = "—";
    private string _sessionSinceText = "—";
    private string _sessionDurationText = "—";

    public DashboardViewModel(
        IAuthServices auth,
        ICoreServices core,
        IUiServices ui,
        ConnectivityViewModel connectivity)
    {
        _auth = auth ?? throw new ArgumentNullException(nameof(auth));
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _connectivity = connectivity ?? throw new ArgumentNullException(nameof(connectivity));

        _rememberCredential = _ui.UiSettings.Current.RememberCredential;

        // 这两个开关的状态在启动时恢复，因此「跳过网络检测」不需要每次重新勾选
        _skipNetworkCheck = _ui.UiSettings.Current.SkipNetworkCheck;
        _autoLoginOnStartup = _ui.UiSettings.Current.AutoLoginOnStartup;
        _startMinimizedToTray = _ui.UiSettings.Current.StartMinimizedToTray;

        // 连通性变化直接影响「能否注销」，需要同步刷新按钮可用状态
        _connectivity.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(CanLogout));
        };

        // 命令要先于 LoadSavedCredential：后者可能改变 Stage，而 Stage 的 setter 会刷新命令可用状态
        DetectCommand = new AsyncRelayCommand(
            DetectAsync,
            () => CanDetect,
            ex => _core.Log.Error($"检测网络时出错：{ex}", "网络"));

        LoginCommand = new AsyncRelayCommand(
            () => LoginAsync(),
            () => CanLogin,
            ex => _core.Log.Error($"登录时出错：{ex}", "登录"));

        LoadSavedCredential();
        RefreshSessionProperties();
    }

    // ---------------- 会话状态 ----------------

    /// <summary>
    /// 是否已有可展示的操作结果。注销成功后 <see cref="Stage"/> 会回到 Idle，
    /// 只看 Stage 会让提示条当场消失，用户看不到「已注销」的结论。
    /// </summary>
    public bool HasStatusResult
    {
        get => _hasStatusResult;
        private set => SetProperty(ref _hasStatusResult, value);
    }

    /// <summary>会话状态文本：在线 / 离线 / 未登录。</summary>
    public string SessionStatusText
    {
        get => _sessionStatusText;
        private set => SetProperty(ref _sessionStatusText, value);
    }

    /// <summary>账号（脱敏）与运营商。</summary>
    public string SessionAccountText
    {
        get => _sessionAccountText;
        private set => SetProperty(ref _sessionAccountText, value);
    }

    /// <summary>本次会话使用的认证服务器。</summary>
    public string SessionServerText
    {
        get => _sessionServerText;
        private set => SetProperty(ref _sessionServerText, value);
    }

    /// <summary>本次会话的登录时刻。</summary>
    public string SessionSinceText
    {
        get => _sessionSinceText;
        private set => SetProperty(ref _sessionSinceText, value);
    }

    /// <summary>本次会话的在线时长。</summary>
    public string SessionDurationText
    {
        get => _sessionDurationText;
        private set => SetProperty(ref _sessionDurationText, value);
    }

    /// <summary>刷新会话状态显示；由页面的计时器每 30 秒调用一次。</summary>
    public void RefreshSessionNow() => RefreshSessionProperties();

    private void RefreshSessionProperties()
    {
        SessionSnapshot snapshot = _core.Session.Snapshot(DateTimeOffset.Now);

        SessionStatusText = snapshot.IsOnline
            ? "在线"
            : snapshot.LastLoginAt is null ? "未登录" : "离线";
        SessionAccountText = string.IsNullOrEmpty(snapshot.AccountDisplay)
            ? "—"
            : $"{snapshot.AccountDisplay}（{snapshot.Operator.ToDisplayName()}）";
        SessionServerText = string.IsNullOrEmpty(snapshot.ServerHost) ? "—" : snapshot.ServerHost;
        SessionSinceText = snapshot.StartedAt is { } started ? started.ToString("HH:mm:ss") : "—";
        SessionDurationText = snapshot.LastLoginAt is null
            ? "—"
            : FormatDuration(snapshot.OnlineDuration);
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            return "不足 1 秒";
        }

        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours} 小时 {duration.Minutes:00} 分"
            : $"{duration.Minutes} 分 {duration.Seconds:00} 秒";
    }

    // ---------------- 开机自启 ----------------

    /// <summary>是否已启用开机自启。</summary>
    public bool AutoStartEnabled
    {
        get => _autoStartEnabled;
        private set
        {
            if (SetProperty(ref _autoStartEnabled, value))
            {
                OnPropertyChanged(nameof(AutoStartStateText));
            }
        }
    }

    /// <summary>开机自启状态的一行说明。</summary>
    public string AutoStartStateText => _autoStartEnabled
        ? "已注册「登录时」触发的高优先级计划任务"
        : "未注册计划任务，开机后需要手动登录";

    /// <summary>
    /// 刷新开机自启状态（页面每次显示时调用）。
    /// <para>
    /// <c>AutoStart.IsEnabled</c> 内部会同步调用 schtasks /Query 并等待进程退出（最长约 10 秒），
    /// 直接在 UI 线程读取会把首页冻结住，因此查询放到后台线程，拿到结果后再回 UI 线程更新属性。
    /// </para>
    /// </summary>
    /// <returns>最新的开机自启状态。</returns>
    public async Task<bool> RefreshAutoStartAsync()
    {
        bool enabled = await Task.Run(() => _core.AutoStart.IsEnabled);

        // await 默认回到调用方的 UI 上下文，这里写属性才不会跨线程触发 PropertyChanged
        AutoStartEnabled = enabled;
        return enabled;
    }

    /// <summary>
    /// 把开机自启设置为 <paramref name="enabled"/>。
    /// 刻意接收目标值而不是自行取反：ToggleSwitch 的 IsOn 是 OneWay 绑定，
    /// 程序性回写会再次触发 Toggled，传入明确目标状态可彻底避开这类回环。
    /// </summary>
    public async Task SetAutoStartAsync(bool enabled)
    {
        if (enabled == AutoStartEnabled)
        {
            return;
        }

        var command = new AutoStartCommand(_core.ExecutablePath, _core.AutoStartArgument);

        // 应用清单为 requireAdministrator，进程始终以管理员身份运行，直接注册/删除计划任务即可
        bool ok = await _core.AutoStart.SetEnabledAsync(enabled, command);
        await RefreshAutoStartAsync();

        StatusTitle = ok ? "开机自启已更新" : "开机自启设置失败";
        StatusMessage = ok
            ? (enabled ? "已注册「登录时」触发的高优先级计划任务。" : "已移除开机自启计划任务。")
            : _core.AutoStart.LastError ?? "未知错误";
    }

    public string UserName
    {
        get => _userName;
        set
        {
            if (SetProperty(ref _userName, value))
            {
                OnPropertyChanged(nameof(CanLogin));

                // 登录按钮只绑了 Command、没绑 IsEnabled：CanExecute 变化必须通知命令，否则填好账号按钮仍是灰的
                LoginCommand?.RaiseCanExecuteChanged();
            }
        }
    }

    public string Password
    {
        get => _password;
        set
        {
            if (SetProperty(ref _password, value))
            {
                OnPropertyChanged(nameof(CanLogin));
                LoginCommand?.RaiseCanExecuteChanged();
            }
        }
    }

    public OperatorKind Operator
    {
        get => _operator;
        set
        {
            if (SetProperty(ref _operator, value))
            {
                _ui.UiSettings.Current.Operator = value.ToString();
                _ui.UiSettings.Save();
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
                _ui.UiSettings.Save();
            }
        }
    }

    /// <summary>
    /// 跳过网络检测直接认证（网络探测被拦截时的逃生通道）。
    /// 该选择会被记住，下次启动仍然生效。
    /// </summary>
    public bool SkipNetworkCheck
    {
        get => _skipNetworkCheck;
        set
        {
            if (SetProperty(ref _skipNetworkCheck, value))
            {
                _ui.UiSettings.Current.SkipNetworkCheck = value;
                _ui.UiSettings.Save();
            }
        }
    }

    /// <summary>
    /// 启动时自动登录。勾选后每次打开程序都会直接用已保存的凭据登录。
    /// </summary>
    public bool AutoLoginOnStartup
    {
        get => _autoLoginOnStartup;
        set
        {
            if (SetProperty(ref _autoLoginOnStartup, value))
            {
                _ui.UiSettings.Current.AutoLoginOnStartup = value;
                _ui.UiSettings.Save();
            }
        }
    }

    /// <summary>
    /// 开机自启时把窗口收进系统托盘（认证结果照常记录，只是不弹窗口）。
    /// 与「启动时自动登录」独立：前者是计划任务触发的静默登录，后者是手动打开程序时的行为。
    /// </summary>
    public bool StartMinimizedToTray
    {
        get => _startMinimizedToTray;
        set
        {
            if (SetProperty(ref _startMinimizedToTray, value))
            {
                _ui.UiSettings.Current.StartMinimizedToTray = value;
                _ui.UiSettings.Save();
            }
        }
    }

    /// <summary>
    /// 本次启动是否应当自动登录：用户已开启该选项，且本机确实保存了可用凭据。
    /// </summary>
    public bool ShouldAutoLoginOnStartup => _autoLoginOnStartup && HasSavedCredential;

    public LoginStage Stage
    {
        get => _stage;
        private set
        {
            if (SetProperty(ref _stage, value))
            {
                OnPropertiesChanged(
                    nameof(IsBusy),
                    nameof(LoginButtonText),
                    nameof(LogoutButtonText),
                    nameof(CanLogin),
                    nameof(CanDetect),
                    nameof(CanLogout));

                DetectCommand?.RaiseCanExecuteChanged();
                LoginCommand?.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>检测网络环境。</summary>
    public AsyncRelayCommand DetectCommand { get; }

    /// <summary>立即登录。</summary>
    public AsyncRelayCommand LoginCommand { get; }

    public LoginResult? LastResult
    {
        get => _lastResult;
        private set
        {
            if (SetProperty(ref _lastResult, value))
            {
                OnPropertiesChanged(nameof(HasResult), nameof(RawResponse), nameof(HasRawResponse));
            }
        }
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

    public bool HasSavedCredential
    {
        get => _hasSavedCredential;
        private set => SetProperty(ref _hasSavedCredential, value);
    }

    public bool HasSavedPassword
    {
        get => _hasSavedPassword;
        private set => SetProperty(ref _hasSavedPassword, value);
    }

    public bool HasResult => _lastResult is not null;

    public string RawResponse => _lastResult?.RawResponse ?? string.Empty;

    public bool HasRawResponse => !string.IsNullOrWhiteSpace(_lastResult?.RawResponse);

    public bool IsBusy => _stage is LoginStage.Detecting or LoginStage.Authenticating or LoginStage.LoggingOut;

    /// <summary>是否可以发起登录；按钮可用性由命令的 CanExecute 驱动。</summary>
    public bool CanLogin => !IsBusy
        && !string.IsNullOrWhiteSpace(_userName)
        && !string.IsNullOrEmpty(_password);

    /// <summary>是否可以重新检测网络。</summary>
    public bool CanDetect => !IsBusy;

    /// <summary>
    /// 是否可以注销。
    /// <para>
    /// 已知在线时当然可用；尚未检测（<see cref="ConnectivityViewModel.HasResult"/> 为 false）时也放开——
    /// 用户点开程序多半是想断开认证，若因为「还没点检测」把按钮灰着就会卡死在原地。
    /// 服务器对未在线会话的注销会回 NotOnline，不会造成副作用。
    /// </para>
    /// </summary>
    public bool CanLogout => !IsBusy && (_connectivity.IsOnline || !_connectivity.HasResult);

    public string LoginButtonText => _stage switch
    {
        LoginStage.Detecting => "正在检测网络…",
        LoginStage.Authenticating => "正在认证…",
        LoginStage.LoggingOut => "正在处理…",
        LoginStage.Succeeded => "登录成功",
        LoginStage.Failed => "登录失败，点击重试",
        _ => "立即登录",
    };

    /// <summary>注销按钮文案。</summary>
    public string LogoutButtonText => _stage == LoginStage.LoggingOut ? "正在注销…" : "注销（断开认证）";

    /// <summary>读取已保存的凭据并填充表单。</summary>
    public void LoadSavedCredential()
    {
        LoginCredential? saved = _auth.CredentialStore.Load();
        HasSavedCredential = saved is not null;

        if (saved is null)
        {
            _operator = ParseOperator(_ui.UiSettings.Current.Operator);
            OnPropertyChanged(nameof(Operator));
            return;
        }

        UserName = saved.UserName;
        Password = saved.Password;
        HasSavedPassword = true;
        Operator = saved.Operator;
    }

    /// <summary>
    /// 在页面首次显示时按需自动登录。
    /// 先用 <c>_autoLoginTriggered</c> 拦截同一实例内的重复调用，
    /// 再向 <see cref="ICoreServices.TryClaimStartupAutoLogin"/> 认领本次运行唯一的自动登录机会——
    /// 后者才是真正的防线：返回首页时页面与视图模型都可能被重建，
    /// 仅靠实例字段会导致反复自动登录（从而反复保存凭据、反复认证）。
    /// </summary>
    /// <returns>是否真的发起了自动登录。</returns>
    public async Task<bool> TryAutoLoginOnStartupAsync()
    {
        if (_autoLoginTriggered)
        {
            return false;
        }

        // 开机自启路径已经在后台静默登录过：这里只还原结果，不能再登录一次
        bool? startupOutcome = _core.StartupLoginSucceeded;
        if (startupOutcome.HasValue)
        {
            _autoLoginTriggered = true;
            ApplyStartupLoginOutcome(startupOutcome.Value);
            return true;
        }

        if (!ShouldAutoLoginOnStartup)
        {
            return false;
        }

        _autoLoginTriggered = true;

        if (!_core.TryClaimStartupAutoLogin())
        {
            return false;
        }

        StatusTitle = "正在自动登录…";
        StatusMessage = "已开启启动时自动登录，正在使用已保存的凭据认证。";

        await LoginAsync(isAutomatic: true);
        return true;
    }

    /// <summary>
    /// 把开机自启的静默登录结果同步到界面。
    /// 成功时要标记在线，否则「注销」按钮会因为没有连接性快照而不可用。
    /// </summary>
    private void ApplyStartupLoginOutcome(bool succeeded)
    {
        if (succeeded)
        {
            Stage = LoginStage.Succeeded;
            StatusTitle = "已自动登录";
            StatusMessage = "开机自启已使用保存的凭据完成认证，可直接注销或切换上网网卡。";
            _connectivity.MarkOnline();
            HasSavedCredential = _auth.CredentialStore.Exists;

            // 静默自启不经过 ApplyResult，这里补记会话，会话面板才有账号与时长
            _core.Session.MarkLoginSucceeded(UserName, Operator, _core.Options.Auth.Host);
            RefreshSessionProperties();

            // 静默自启通常只留托盘，失败或成功用户都看不到界面，必须靠通知反馈
            if (_ui.UiSettings.Current.NotifyLoginResult)
            {
                _ui.Notification.Notify(StatusTitle, StatusMessage, NotificationLevel.Info);
            }

            return;
        }

        Stage = LoginStage.Failed;
        StatusTitle = "自动登录未成功";
        StatusMessage = "开机自启的自动登录没有成功，请检查账号密码与网络后重试。";

        if (_ui.UiSettings.Current.NotifyLoginResult)
        {
            _ui.Notification.Notify(StatusTitle, StatusMessage, NotificationLevel.Warning);
        }
    }

    /// <summary>检测网络环境。</summary>
    public async Task DetectAsync()
    {
        Stage = LoginStage.Detecting;
        StatusTitle = "正在检测网络环境…";
        StatusMessage = "同时探测校园网认证服务器与外网连通性。";
        try
        {
            NetworkSnapshot snapshot = await _connectivity.RefreshAsync();
            StatusTitle = snapshot.Requirement switch
            {
                AuthRequirement.Required => "需要认证",
                AuthRequirement.NotRequired => "无需认证",
                _ => "无法确定网络环境",
            };
            StatusMessage = snapshot.Conclusion;
        }
        finally
        {
            HasStatusResult = true;
            Stage = Stage == LoginStage.Detecting ? LoginStage.Idle : Stage;
        }
    }

    /// <summary>
    /// 执行登录。对「瞬时故障」（超时、连不上认证服务器）按配置重试，
    /// 因为刚开机或网络切换时认证服务器常常还没就绪。
    /// </summary>
    /// <param name="isAutomatic">
    /// 是否为启动时的自动登录。自动登录在后台发生，成功也要通知；
    /// 手动登录成功时界面本身已经显示结果，不再弹气泡打扰。
    /// </param>
    public async Task LoginAsync(bool isAutomatic = false)
    {
        if (!CanLogin)
        {
            return;
        }

        int maxRetries = _core.Options.Startup.LoginRetryCount;
        int retryDelayMs = _core.Options.Startup.LoginRetryDelaySeconds * 1000;

        try
        {
            for (int attempt = 0; attempt <= maxRetries; attempt++)
            {
                if (attempt > 0)
                {
                    Stage = LoginStage.Authenticating;
                    StatusTitle = $"正在重试（{attempt}/{maxRetries}）…";
                    StatusMessage = $"上一次连接认证服务器失败，{retryDelayMs / 1000} 秒后重试。";
                    await Task.Delay(retryDelayMs);
                }

                LoginResult result = await AttemptLoginOnceAsync();

                if (!result.IsTransient)
                {
                    LastResult = result;
                    ApplyResult(result);
                    NotifyResult(result, isAutomatic);
                    return;
                }

                LastResult = result;

                // 瞬时故障且还有重试机会时继续；否则用最后一次结果收尾
                if (attempt == maxRetries)
                {
                    ApplyResult(result);
                    NotifyResult(result, isAutomatic);
                    return;
                }
            }
        }
        finally
        {
            // 任何未预期异常（例如网络检测抛出）都不能让按钮永久停在忙碌态
            if (Stage is LoginStage.Detecting or LoginStage.Authenticating)
            {
                Stage = LoginStage.Idle;
            }
        }
    }

    /// <summary>执行一次「检测网络（可选）+ 提交认证」。</summary>
    private async Task<LoginResult> AttemptLoginOnceAsync()
    {
        if (!SkipNetworkCheck)
        {
            Stage = LoginStage.Detecting;
            StatusTitle = "正在检测网络环境…";
            StatusMessage = "登录前确认当前网络是否需要认证。";

            NetworkSnapshot snapshot = await _connectivity.RefreshAsync();
            if (snapshot.Requirement == AuthRequirement.Unknown)
            {
                StatusMessage = "网络状态未知，仍将尝试认证。";
            }
        }

        Stage = LoginStage.Authenticating;
        StatusTitle = "正在认证…";
        StatusMessage = $"正在向 {_core.Options.Auth.Host}:{_core.Options.Auth.Port} 提交登录请求。";

        try
        {
            LoginAttempt attempt = await _auth.LoginService.LoginAsync(
                UserName,
                Password,
                Operator,
                SkipNetworkCheck,
                persistCredential: RememberCredential);

            return attempt.Result;
        }
        catch (OperationCanceledException)
        {
            // 取消不是网络故障：交给上层收尾，不能落到下面的 NetworkFailure 再触发重试
            throw;
        }
        catch (Exception ex)
        {
            _core.Log.Error($"登录流程异常：{ex}", "登录");
            return LoginResult.NetworkFailure($"{ex.GetType().Name}: {ex.Message}", TimeSpan.Zero);
        }
    }

    /// <summary>清除已保存凭据。</summary>
    public void ClearCredential()
    {
        _auth.CredentialStore.Clear();
        HasSavedCredential = false;
        HasSavedPassword = false;
        Password = string.Empty;
        StatusTitle = "已清除保存的凭据";
        StatusMessage = "下次登录需要重新输入密码。";
    }

    /// <summary>只清空输入框中的密码。</summary>
    public void ForgetPassword()
    {
        Password = string.Empty;
        HasSavedPassword = false;
    }

    /// <summary>注销（断开校园网在线认证）。</summary>
    public async Task LogoutAsync()
    {
        if (!CanLogout)
        {
            return;
        }

        Stage = LoginStage.LoggingOut;
        StatusTitle = "正在注销…";
        StatusMessage = "正在向认证服务器请求断开当前会话。";

        try
        {
            LogoutResult result = await _auth.LogoutService.LogoutAsync();

            Stage = result.IsSuccess ? LoginStage.Idle : LoginStage.Failed;
            StatusTitle = result.Title;
            StatusMessage = result.Status switch
            {
                LogoutStatus.Success => "已断开认证，当前无法访问外网；可随时重新登录。",
                LogoutStatus.NotOnline => result.Detail,
                LogoutStatus.NetworkError => result.Detail,
                _ => string.IsNullOrWhiteSpace(result.Detail)
                    ? "注销被服务器拒绝，请稍后重试。"
                    : result.Detail,
            };

            LastResult = null;

            if (result.IsSuccess)
            {
                _core.Session.MarkLoggedOut();
                RefreshSessionProperties();
            }

            if (_ui.UiSettings.Current.NotifyLoginResult)
            {
                _ui.Notification.Notify(
                    result.Title,
                    StatusMessage,
                    result.IsSuccess ? NotificationLevel.Info : NotificationLevel.Warning);
            }
        }
        catch (Exception ex)
        {
            _core.Log.Error($"注销流程异常：{ex}", "注销");
            Stage = LoginStage.Failed;
            StatusTitle = "注销过程出错";
            StatusMessage = $"{ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            HasStatusResult = true;

            if (Stage == LoginStage.LoggingOut)
            {
                Stage = LoginStage.Idle;
            }

            // 注销会改变连通性，立刻回读一次真实状态
            await _connectivity.RefreshAsync();
        }
    }

    /// <summary>
    /// 登录结果的托盘通知。手动登录成功时界面已显示结果，只有自动登录或失败才提醒：
    /// 失败时用户可能已经把窗口切走或收进托盘，不提醒就会完全不知情。
    /// </summary>
    private void NotifyResult(LoginResult result, bool isAutomatic)
    {
        if (!_ui.UiSettings.Current.NotifyLoginResult || (result.IsSuccess && !isAutomatic))
        {
            return;
        }

        _ui.Notification.Notify(
            result.Title,
            StatusMessage,
            result.IsSuccess ? NotificationLevel.Info : NotificationLevel.Warning);
    }

    private void ApplyResult(LoginResult result)
    {
        HasStatusResult = true;

        if (result.IsSuccess)
        {
            Stage = LoginStage.Succeeded;
            StatusTitle = result.Title;
            StatusMessage = result.Status == LoginStatus.AlreadyOnline
                ? "该账号已经在线上，无需重复登录。已同时保存本次登录凭据（当前 IP 已在线，密码未经服务器校验）。"
                : $"认证成功，耗时 {result.Elapsed.TotalMilliseconds:F0} ms。";
            _connectivity.MarkOnline();

            // 会话面板只反映本机发起的登录，账号脱敏后保存在内存里
            _core.Session.MarkLoginSucceeded(UserName, Operator, _core.Options.Auth.Host);
            RefreshSessionProperties();

            if (!RememberCredential)
            {
                // 用户选择不记住密码时，立即清除刚刚落盘的凭据
                _auth.CredentialStore.Clear();
            }

            HasSavedCredential = _auth.CredentialStore.Exists;
            return;
        }

        Stage = LoginStage.Failed;
        StatusTitle = result.Title;
        StatusMessage = BuildFailureMessage(result);
    }

    private static string BuildFailureMessage(LoginResult result)
    {
        string detail = result.Detail;
        return result.Status switch
        {
            LoginStatus.InvalidCredentials =>
                string.IsNullOrWhiteSpace(detail) ? "请检查账号与所选运营商是否正确。" : detail,
            LoginStatus.AccountSuspended =>
                string.IsNullOrWhiteSpace(detail) ? "账号已欠费或被停用，请联系网络中心。" : detail,
            LoginStatus.NetworkError =>
                $"{(string.IsNullOrWhiteSpace(detail) ? "无法连接认证服务器。" : detail)}\n排查建议：确认已连接校园网；或在设置中核对认证服务器地址。",
            _ => string.IsNullOrWhiteSpace(detail) ? "认证被拒绝，请稍后重试。" : detail,
        };
    }

    private static OperatorKind ParseOperator(string? name)
        => Enum.TryParse<OperatorKind>(name, ignoreCase: true, out var parsed) ? parsed : OperatorKind.Campus;
}
