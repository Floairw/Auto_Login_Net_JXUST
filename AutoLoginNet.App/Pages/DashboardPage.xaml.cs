using AutoLoginNet.App.UiSupport;
using AutoLoginNet.App.ViewModels;
using AutoLoginNet.Auth;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AutoLoginNet.App.Pages;

/// <summary>首页：网络状态 + 登录。</summary>
public sealed partial class DashboardPage : Page
{
    /// <summary>状态提示里的「打开日志目录」动作：把用户直接带到日志所在位置。</summary>
    private void OpenLogFolder_Click(object sender, RoutedEventArgs e)
        => AutoLoginNet.App.Infrastructure.ShellHelper.OpenFolder(AutoLoginNet.AppPaths.LogDirectory);

    private bool _initializing = true;

    public DashboardPage()
    {
        // 与外壳侧栏共用组合根上的同一份实例：此时 App.MainWindow 尚未完成构造（静态属性还是 null），
        // 回退成 new 一份会让侧栏订阅的实例永远不被首页的检测结果刷新。
        Connectivity = App.Services.Connectivity;

        ViewModel = new DashboardViewModel(App.Services, Connectivity);

        InitializeComponent();

        // 页面缓存：切走再切回首页时复用同一个 Page 与 ViewModel 实例。
        // 否则每次返回都会重建 ViewModel，_autoLoginTriggered 归零 → 重新自动登录并再次落盘凭据。
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;

        // 密码框没有可绑定的 Password 属性（安全设计），因此手动同步
        PasswordInput.Password = ViewModel.Password;

        OperatorCombo.ItemsSource = Operators.All.Select(kind => new OperatorOption(kind)).ToList();
        int operatorIndex = -1;
        for (int i = 0; i < Operators.All.Count; i++)
        {
            if (Operators.All[i] == ViewModel.Operator)
            {
                operatorIndex = i;
                break;
            }
        }
        OperatorCombo.SelectedIndex = operatorIndex >= 0 ? operatorIndex : Operators.All.Count - 1;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        _initializing = false;

        Loaded += OnLoaded;
        Unloaded += (_, _) => ViewModel.StopSessionTimer();
    }

    public DashboardViewModel ViewModel { get; }

    public ConnectivityViewModel Connectivity { get; }

    /// <summary>
    /// 抑制标记。ToggleSwitch 的 IsOn 是 OneWay 绑定，回读状态时会再次触发 Toggled，
    /// 没有这个标志就会形成「回写 → 事件 → 再操作」的回环。
    /// </summary>
    private bool _suppressAutoStartToggle;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 会话时长定时器在页面卸载时停过，重新进入可视树时要恢复
        ViewModel.StartSessionTimer();

        // Loaded 会在页面重新进入可视树时再次触发；初始化只做一次，
        // 否则「自动登录 / 自动检测」会被重复执行。
        if (_initialized)
        {
            return;
        }

        _initialized = true;

        try
        {
            UpdateResultBar();
            await RefreshAutoStartStateAsync();

            // 优先执行「启动时自动登录」：勾选后无需手动点「立即登录」
            if (await ViewModel.TryAutoLoginOnStartupAsync())
            {
                UpdateResultBar();
                return;
            }

            if (App.Services.UiSettings.Current.AutoDetectOnStartup && !Connectivity.HasResult)
            {
                await ViewModel.DetectAsync();
                UpdateResultBar();
            }
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"首页加载失败：{ex}", "首页");
        }
    }

    /// <summary>OnLoaded 是否已执行过（页面被缓存后 Loaded 可能再次触发）。</summary>
    private bool _initialized;

    /// <summary>
    /// 回读开机自启状态，并同步开关位置。
    /// 状态查询在后台线程完成，抑制标记要一直保持到回写结束，避免中途触发 Toggled 回环。
    /// </summary>
    private async Task RefreshAutoStartStateAsync()
    {
        _suppressAutoStartToggle = true;
        try
        {
            await ViewModel.RefreshAutoStartAsync();
            AutoStartToggle.IsOn = ViewModel.AutoStartEnabled;
        }
        finally
        {
            _suppressAutoStartToggle = false;
        }
    }

    private async void AutoStartToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressAutoStartToggle || sender is not ToggleSwitch toggle)
        {
            return;
        }

        App.MainWindow?.SetBusy(true);
        _suppressAutoStartToggle = true;
        try
        {
            await ViewModel.SetAutoStartAsync(toggle.IsOn);
            UpdateResultBar();
        }
        catch (Exception ex)
        {
            // async void 漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"切换开机自启时出错：{ex}", "开机自启");
        }
        finally
        {
            // 用真实状态回写开关，避免界面与实际情况不一致
            toggle.IsOn = ViewModel.AutoStartEnabled;
            _suppressAutoStartToggle = false;
            App.MainWindow?.SetBusy(false);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        => UpdateResultBar();

    /// <summary>把登录结果映射到 InfoBar 的严重级别与显示状态。</summary>
    private void UpdateResultBar()
    {
        ResultBar.IsOpen = ViewModel.Stage != LoginStage.Idle || ViewModel.HasResult;
        ResultBar.Severity = ViewModel.Stage switch
        {
            LoginStage.Succeeded => InfoBarSeverity.Success,
            LoginStage.Failed => InfoBarSeverity.Error,
            LoginStage.Detecting or LoginStage.Authenticating => InfoBarSeverity.Informational,
            _ => InfoBarSeverity.Informational,
        };
    }

    private void PasswordInput_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (!_initializing)
        {
            ViewModel.Password = PasswordInput.Password;
        }
    }

    private void OperatorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initializing && OperatorCombo.SelectedItem is OperatorOption option)
        {
            ViewModel.Operator = option.Kind;
        }
    }

    private async void Detect_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.DetectAsync();
            UpdateResultBar();
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"检测网络时出错：{ex}", "网络");
        }
    }

    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.LoginAsync();
            UpdateResultBar();
        }
        catch (Exception ex)
        {
            App.Services?.Log.Error($"登录时出错：{ex}", "登录");
        }
    }

    private async void Logout_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            bool confirmed = await Infrastructure.ShellHelper.ConfirmAsync(
                XamlRoot,
                "注销（断开校园网认证）",
                "注销会立即断开当前认证会话，此后将无法访问外网，校内系统也会无法访问。\n\n确定要注销吗？",
                "确定注销");

            if (!confirmed)
            {
                return;
            }

            await ViewModel.LogoutAsync();
            UpdateResultBar();
        }
        catch (Exception ex)
        {
            App.Services?.Log.Error($"注销时出错：{ex}", "注销");
        }
    }

    private async void ClearCredential_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            bool confirmed = await Infrastructure.ShellHelper.ConfirmAsync(
                XamlRoot,
                "清除已保存的凭据",
                "清除后开机自启将无法自动登录，需要重新输入密码。确定继续吗？",
                "清除");

            if (!confirmed)
            {
                return;
            }

            ViewModel.ClearCredential();
            PasswordInput.Password = string.Empty;
            UpdateResultBar();
        }
        catch (Exception ex)
        {
            App.Services?.Log.Error($"清除保存的凭据时出错：{ex}", "凭据");
        }
    }

    private void ForgetPassword_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ForgetPassword();
        PasswordInput.Password = string.Empty;
    }
}
