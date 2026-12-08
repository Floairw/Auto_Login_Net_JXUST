using AutoLoginNet.Auth;
using AutoLoginNet.Credentials;
using AutoLoginNet.Network;
using AutoLoginNet.Services;

using AutoLoginNet.Presentation.Services;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

// 基类在 Mvvm 命名空间，是对工具包 ObservableObject 的薄封装。
// 不直接 using 该命名空间：它会与工具包的 ObservableObject 同名二义（CS0104），
// 且该命名空间里的自研 RelayCommand 类还会与 [RelayCommand] 特性同名，
// 因此这里用别名只引入基类。
using ObservableObject = AutoLoginNet.Presentation.Mvvm.ObservableObject;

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
public sealed partial class DashboardViewModel : ObservableObject
{
    private readonly ICoreServices _core;
    private readonly IAuthServices _auth;
    private readonly IUiServices _ui;
    private readonly ConnectivityViewModel _connectivity;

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

        // 这里直接写字段而不是走属性：构造时恢复配置不应该触发保存设置的钩子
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

        // DetectCommand / LoginCommand 由 [RelayCommand] 源生成器按需创建，
        // 不再需要「先建命令再回填表单」的顺序，钩子里首次访问命令时才会实例化。
        LoadSavedCredential();
        RefreshSessionProperties();
    }

    // ---------------- 会话状态 ----------------

    /// <summary>
    /// 是否已有可展示的操作结果。注销成功后 <see cref="Stage"/> 会回到 Idle，
    /// 只看 Stage 会让提示条当场消失，用户看不到「已注销」的结论。
    /// </summary>
    [ObservableProperty]
    private bool _hasStatusResult;

    /// <summary>会话状态文本：在线 / 离线 / 未登录。</summary>
    [ObservableProperty]
    private string _sessionStatusText = "未登录";

    /// <summary>账号（脱敏）与运营商。</summary>
    [ObservableProperty]
    private string _sessionAccountText = "—";

    /// <summary>本次会话使用的认证服务器。</summary>
    [ObservableProperty]
    private string _sessionServerText = "—";

    /// <summary>本次会话的登录时刻。</summary>
    [ObservableProperty]
    private string _sessionSinceText = "—";

    /// <summary>本次会话的在线时长。</summary>
    [ObservableProperty]
    private string _sessionDurationText = "—";

    /// <summary>
    /// 刷新会话状态显示；由页面的计时器每 30 秒调用一次。
    /// <para>
    /// 会话时长的刷新由页面用 DispatcherTimer 驱动：视图模型不持有 UI 计时器，
    /// 构造时也就能脱离 WinUI 宿主（便于单元测试）。
    /// </para>
    /// </summary>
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
    [ObservableProperty]
    private bool _autoStartEnabled;

    /// <summary>开机自启状态变化后同步刷新依赖它的一行说明。</summary>
    partial void OnAutoStartEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(AutoStartStateText));
    }

    /// <summary>开机自启状态的一行说明。</summary>
    public string AutoStartStateText => AutoStartEnabled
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

    // ---------------- 账号与表单 ----------------

    [ObservableProperty]
    private string _userName = string.Empty;

    /// <summary>账号变化后刷新「能否登录」与登录命令的可用状态。</summary>
    partial void OnUserNameChanged(string value)
    {
        OnPropertyChanged(nameof(CanLogin));

        // 登录按钮只绑了 Command、没绑 IsEnabled：CanExecute 变化必须通知命令，否则填好账号按钮仍是灰的
        LoginCommand.NotifyCanExecuteChanged();
    }

    [ObservableProperty]
    private string _password = string.Empty;

    /// <summary>密码变化后同样要刷新「能否登录」与登录命令。</summary>
    partial void OnPasswordChanged(string value)
    {
        OnPropertyChanged(nameof(CanLogin));
        LoginCommand.NotifyCanExecuteChanged();
    }

    [ObservableProperty]
    private OperatorKind _operator = OperatorKind.Campus;

    /// <summary>运营商属于会被记住的用户偏好，切换后立即落盘。</summary>
    partial void OnOperatorChanged(OperatorKind value)
    {
        _ui.UiSettings.Current.Operator = value.ToString();
        _ui.UiSettings.Save();
    }

    [ObservableProperty]
    private bool _rememberCredential = true;

    partial void OnRememberCredentialChanged(bool value)
    {
        _ui.UiSettings.Current.RememberCredential = value;
        _ui.UiSettings.Save();
    }

    /// <summary>
    /// 跳过网络检测直接认证（网络探测被拦截时的逃生通道）。
    /// 该选择会被记住，下次启动仍然生效。
    /// </summary>
    [ObservableProperty]
    private bool _skipNetworkCheck;

    partial void OnSkipNetworkCheckChanged(bool value)
    {
        _ui.UiSettings.Current.SkipNetworkCheck = value;
        _ui.UiSettings.Save();
    }

    /// <summary>
    /// 启动时自动登录。勾选后每次打开程序都会直接用已保存的凭据登录。
    /// </summary>
    [ObservableProperty]
    private bool _autoLoginOnStartup;

    partial void OnAutoLoginOnStartupChanged(bool value)
    {
        _ui.UiSettings.Current.AutoLoginOnStartup = value;
        _ui.UiSettings.Save();
    }

    /// <summary>
    /// 开机自启时把窗口收进系统托盘（认证结果照常记录，只是不弹窗口）。
    /// 与「启动时自动登录」独立：前者是计划任务触发的静默登录，后者是手动打开程序时的行为。
    /// </summary>
    [ObservableProperty]
    private bool _startMinimizedToTray;

    partial void OnStartMinimizedToTrayChanged(bool value)
    {
        _ui.UiSettings.Current.StartMinimizedToTray = value;
        _ui.UiSettings.Save();
    }

    /// <summary>
    /// 本次启动是否应当自动登录：用户已开启该选项，且本机确实保存了可用凭据。
    /// </summary>
    public bool ShouldAutoLoginOnStartup => AutoLoginOnStartup && HasSavedCredential;

    [ObservableProperty]
    private LoginStage _stage = LoginStage.Idle;

    /// <summary>
    /// 阶段变化会牵动忙碌态、按钮文案与命令可用性，
    /// 这里等价复刻原 setter 中的批量通知与命令刷新。
    /// </summary>
    partial void OnStageChanged(LoginStage value)
    {
        OnPropertiesChanged(
            nameof(IsBusy),
            nameof(LoginButtonText),
            nameof(LogoutButtonText),
            nameof(CanLogin),
            nameof(CanDetect),
            nameof(CanLogout));

        DetectCommand.NotifyCanExecuteChanged();
        LoginCommand.NotifyCanExecuteChanged();
    }

    // DetectCommand / LoginCommand 由 [RelayCommand] 源生成器生成：
    // 命令名 = 方法名去掉 Async 后缀 + Command，与原属性名保持一致。

    [ObservableProperty]
    private LoginResult? _lastResult;

    /// <summary>登录结果变化后同步刷新依赖它的只读计算属性。</summary>
    partial void OnLastResultChanged(LoginResult? value)
    {
        OnPropertiesChanged(nameof(HasResult), nameof(RawResponse), nameof(HasRawResponse));
    }

    [ObservableProperty]
    private string _statusTitle = "准备就绪";

    [ObservableProperty]
    private string _statusMessage = "填写账号密码后点击「立即登录」，或直接检测当前网络状态。";

    [ObservableProperty]
    private bool _hasSavedCredential;

    [ObservableProperty]
    private bool _hasSavedPassword;

    public bool HasResult => LastResult is not null;

    public string RawResponse => LastResult?.RawResponse ?? string.Empty;

    public bool HasRawResponse => !string.IsNullOrWhiteSpace(LastResult?.RawResponse);

    public bool IsBusy => Stage is LoginStage.Detecting or LoginStage.Authenticating or LoginStage.LoggingOut;

    /// <summary>是否可以发起登录；按钮可用性由命令的 CanExecute 驱动。</summary>
    public bool CanLogin => !IsBusy
        && !string.IsNullOrWhiteSpace(UserName)
        && !string.IsNullOrEmpty(Password);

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

    public string LoginButtonText => Stage switch
    {
        LoginStage.Detecting => "正在检测网络…",
        LoginStage.Authenticating => "正在认证…",
        LoginStage.LoggingOut => "正在处理…",
        LoginStage.Succeeded => "登录成功",
        LoginStage.Failed => "登录失败，点击重试",
        _ => "立即登录",
    };

    /// <summary>注销按钮文案。</summary>
    public string LogoutButtonText => Stage == LoginStage.LoggingOut ? "正在注销…" : "注销（断开认证）";

    /// <summary>读取已保存的凭据并填充表单。</summary>
    public void LoadSavedCredential()
    {
        LoginCredential? saved = _auth.CredentialStore.Load();
        HasSavedCredential = saved is not null;

        if (saved is null)
        {
            // 直接写字段并手动通知：这里只是回填界面，不应该触发「保存设置」的钩子
#pragma warning disable MVVMTK0034 // 回填界面时直写字段，避免触发保存钩子
            _operator = ParseOperator(_ui.UiSettings.Current.Operator);
#pragma warning restore MVVMTK0034
            OnPropertyChanged(nameof(Operator));
            return;
        }

        UserName = saved.UserName;
        Password = saved.Password;
        HasSavedPassword = true;
        Operator = saved.Operator;
    }

    /// <summary>
    /// 本次启动是否已经发起过自动登录；同一实例内只允许一次。
    /// </summary>
    [ObservableProperty]
    private bool _autoLoginTriggered;

    /// <summary>
    /// 在页面首次显示时按需自动登录。
    /// 先用 <c>AutoLoginTriggered</c> 拦截同一实例内的重复调用，
    /// 再向 <see cref="ICoreServices.TryClaimStartupAutoLogin"/> 认领本次运行唯一的自动登录机会——
    /// 后者才是真正的防线：返回首页时页面与视图模型都可能被重建，
    /// 仅靠实例字段会导致反复自动登录（从而反复保存凭据、反复认证）。
    /// </summary>
    /// <returns>是否真的发起了自动登录。</returns>
    public async Task<bool> TryAutoLoginOnStartupAsync()
    {
        if (AutoLoginTriggered)
        {
            return false;
        }

        // 开机自启路径已经在后台静默登录过：这里只还原结果，不能再登录一次
        bool? startupOutcome = _core.StartupLoginSucceeded;
        if (startupOutcome.HasValue)
        {
            AutoLoginTriggered = true;
            ApplyStartupLoginOutcome(startupOutcome.Value);
            return true;
        }

        if (!ShouldAutoLoginOnStartup)
        {
            return false;
        }

        AutoLoginTriggered = true;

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
    [RelayCommand(CanExecute = nameof(CanDetect))]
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
        catch (Exception ex)
        {
            // 原命令 onError 的文案：检测失败只记日志，不把异常抛回界面线程
            _core.Log.Error($"检测网络时出错：{ex}", "网络");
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
    /// <param name="cancellationToken">
    /// 本次登录的取消标记。未传入可取消的标记时跟随进程级标记 <see cref="ICoreServices.LifetimeToken"/>，
    /// 进程退出即中止剩余的重试等待与在飞请求。
    /// </param>
    public async Task LoginAsync(bool isAutomatic = false, CancellationToken cancellationToken = default)
    {
        if (!CanLogin)
        {
            return;
        }

        // 没传可取消的标记时退回进程级标记：退出时在飞的登录不再继续等待
        CancellationToken token = cancellationToken.CanBeCanceled
            ? cancellationToken
            : _core.LifetimeToken;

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
                    await Task.Delay(retryDelayMs, token);
                }

                LoginResult result = await AttemptLoginOnceAsync(token);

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
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 进程退出或调用方取消：不算登录失败，不写失败结果，也不弹失败气泡
            _core.Log.Info("登录已取消", "登录");
            Stage = LoginStage.Idle;
            StatusTitle = "登录已取消";
            StatusMessage = "本次登录已被取消，未提交完整认证请求。";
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

    /// <summary>
    /// 登录命令入口。
    /// <para>
    /// <see cref="LoginAsync"/> 带可选参数 <c>isAutomatic</c>，直接标注 [RelayCommand] 会生成
    /// 泛型命令，无参调用时 CanExecute 恒为 false，且原命令本身也不接收参数；
    /// 因此用这个无参包装方法承接命令，并保留原 onError 的记录语义。
    /// </para>
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanLogin))]
    private async Task Login()
    {
        try
        {
            await LoginAsync();
        }
        catch (Exception ex)
        {
            _core.Log.Error($"登录时出错：{ex}", "登录");
        }
    }

    /// <summary>执行一次「检测网络（可选）+ 提交认证」。</summary>
    /// <param name="cancellationToken">取消标记：网络检测与认证请求都跟随它中止。</param>
    private async Task<LoginResult> AttemptLoginOnceAsync(CancellationToken cancellationToken)
    {
        if (!SkipNetworkCheck)
        {
            Stage = LoginStage.Detecting;
            StatusTitle = "正在检测网络环境…";
            StatusMessage = "登录前确认当前网络是否需要认证。";

            NetworkSnapshot snapshot = await _connectivity.RefreshAsync(cancellationToken);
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
                persistCredential: RememberCredential,
                cancellationToken: cancellationToken);

            return attempt.Result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 取消不是网络故障：抛回 LoginAsync，由它统一按「已取消」收尾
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
    /// <param name="cancellationToken">
    /// 取消标记。未传入可取消的标记时跟随进程级标记 <see cref="ICoreServices.LifetimeToken"/>。
    /// </param>
    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        if (!CanLogout)
        {
            return;
        }

        // 与登录一致：没有可取消的标记时跟随进程退出
        CancellationToken token = cancellationToken.CanBeCanceled
            ? cancellationToken
            : _core.LifetimeToken;

        Stage = LoginStage.LoggingOut;
        StatusTitle = "正在注销…";
        StatusMessage = "正在向认证服务器请求断开当前会话。";

        try
        {
            LogoutResult result = await _auth.LogoutService.LogoutAsync(token);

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
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 进程退出或调用方取消：不算注销失败，不写失败结果，也不弹失败气泡
            _core.Log.Info("注销已取消", "注销");
            Stage = LoginStage.Idle;
            StatusTitle = "注销已取消";
            StatusMessage = "本次注销已被取消，服务器上的会话可能仍然在线。";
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

            // 注销会改变连通性，立刻回读一次真实状态；进程退出时不再发起这一探测
            if (!token.IsCancellationRequested)
            {
                await _connectivity.RefreshAsync();
            }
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
