using AutoLoginNet.App.Infrastructure;
using AutoLoginNet.Presentation.ViewModels;
using AutoLoginNet.SniFix;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AutoLoginNet.App.Pages;

/// <summary>网络工具页：DNS 优选、连通性诊断与测速。</summary>
public sealed partial class NetworkPage : Page
{
    public NetworkPage()
    {
        ViewModel = new NetworkToolsViewModel(App.Services);
        InitializeComponent();

        PingTargetCombo.ItemsSource = ViewModel.PingTargets;

        // 切走再切回时复用同一实例，避免重复订阅与重复初始化
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;

        Loaded += OnLoaded;
    }

    public NetworkToolsViewModel ViewModel { get; }

    /// <summary>抑制标记：程序性回写下拉选中项时不要触发「切换网卡」。</summary>
    private bool _suppressAdapterSelection;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.InitializeAsync();
            SyncAdapterSelection();
        }
        catch (Exception ex)
        {
            // async void 链路漏出的异常会直接终止进程，这里必须兜底
            App.Services.Log.Error($"网络工具页加载失败：{ex}", "网络工具");
        }
        finally
        {
            // 页面加载期间开关处于抑制状态，加载完再按真实状态回写并放开事件
            _suppressHostsToggle = true;
            _suppressSniFixToggle = true;
            HostsToggle.IsOn = ViewModel.HostsIsOn;
            WriteSniFixToggles();
            _suppressHostsToggle = false;
            _suppressSniFixToggle = false;
        }
    }

    private async void RefreshAdapter_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.InitializeAsync();
            SyncAdapterSelection();
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"刷新网卡列表时出错：{ex}", "网卡");
        }
    }

    /// <summary>把下拉选中项对齐到当前偏好（初始化、刷新、托盘切换后都要对齐一次）。</summary>
    private void SyncAdapterSelection()
    {
        _suppressAdapterSelection = true;
        try
        {
            string preferred = ViewModel.PreferredAdapterName;
            AdapterCombo.SelectedItem = ViewModel.AdapterOptions
                .FirstOrDefault(c => string.Equals(c.Name ?? string.Empty, preferred, StringComparison.OrdinalIgnoreCase))
                ?? ViewModel.AdapterOptions.FirstOrDefault();
        }
        finally
        {
            _suppressAdapterSelection = false;
        }
    }

    private async void AdapterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressAdapterSelection || AdapterCombo.SelectedItem is not AdapterChoice choice)
        {
            return;
        }

        try
        {
            await ViewModel.SelectAdapterAsync(choice.Name);
            SyncAdapterSelection();
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"切换上网网卡时出错：{ex}", "网卡");
        }
    }

    private async void Measure_Click(object sender, RoutedEventArgs e)
    {
        App.MainWindow?.SetBusy(true);
        try
        {
            await ViewModel.MeasureAsync();
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"测速时出错：{ex}", "测速");
        }
        finally
        {
            App.MainWindow?.SetBusy(false);
        }
    }

    private async void Ping_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.PingAsync();
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"Ping 测试失败：{ex}", "网络工具");
        }
    }

    private async void CampusSpeedTest_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string url = App.Services.Options.Tools.CampusSpeedTestUrl;
            if (string.IsNullOrWhiteSpace(url))
            {
                await ShellHelper.ShowMessageAsync(
                    XamlRoot,
                    "尚未配置内网测速地址",
                    "校园内网测速页地址因校而异，请在「设置 → 工具」中填写后再试。");
                return;
            }

            ShellHelper.OpenUrl(url);
        }
        catch (Exception ex)
        {
            // async void 漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"打开内网测速页失败：{ex}", "网络工具");
        }
    }

    private void InternetSpeedTest_Click(object sender, RoutedEventArgs e)
        => ShellHelper.OpenUrl(App.Services.Options.Tools.InternetSpeedTestUrl);

    // ---------------- 校内域名解析（hosts） ----------------

    /// <summary>
    /// 抑制标记。<c>IsOn</c> 是 OneWay 绑定，视图模型回读状态时会再次触发 Toggled，
    /// 没有这个标志就会形成「回写 → 事件 → 再操作」的回环。
    /// </summary>
    private bool _suppressHostsToggle = true;

    private async void HostsToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressHostsToggle || sender is not ToggleSwitch toggle)
        {
            return;
        }

        // 视图模型主动刷新状态时，OneWay 绑定会回写 IsOn 并触发本事件。
        // 此时开关与视图模型已经一致，再执行一次等于把刚还原的内容按当前规则又写回去
        if (toggle.IsOn == ViewModel.HostsIsOn)
        {
            return;
        }

        App.MainWindow?.SetBusy(true);
        _suppressHostsToggle = true;
        try
        {
            await ViewModel.SetHostsEnabledAsync(toggle.IsOn);
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"设置 hosts 托管块时出错：{ex}", "hosts");
        }
        finally
        {
            // 用真实状态回写开关，避免界面与实际情况不一致
            toggle.IsOn = ViewModel.HostsIsOn;
            _suppressHostsToggle = false;
            App.MainWindow?.SetBusy(false);
        }
    }

    private async void RefreshHosts_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.RefreshHostsAsync();

            _suppressHostsToggle = true;
            HostsToggle.IsOn = ViewModel.HostsIsOn;
            _suppressHostsToggle = false;
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"刷新 hosts 状态时出错：{ex}", "hosts");
        }
    }


    /// <summary>状态提示里的「打开日志目录」动作：把用户直接带到日志所在位置。</summary>
    private void OpenLogFolder_Click(object sender, RoutedEventArgs e)
        => ShellHelper.OpenFolder(AutoLoginNet.AppPaths.LogDirectory);

    /// <summary>
    /// 用记事本打开 hosts 文件，并确保记事本具有管理员权限（否则无法保存修改）。
    /// </summary>
    private async void EditHosts_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShellHelper.OpenFileAsAdministrator(App.Services.HostsFile.FilePath))
            {
                return;
            }

            await ShellHelper.ShowMessageAsync(
                XamlRoot,
                "未能打开 hosts 文件",
                "未获得管理员授权，hosts 文件未被打开。\n\n"
                + "如需手动修改，请在开始菜单搜索「记事本」，右键选择「以管理员身份运行」，"
                + "再通过「文件 → 打开」定位到：\n"
                + App.Services.HostsFile.FilePath);
        }
        catch (Exception ex)
        {
            // async void 漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"打开 hosts 文件失败：{ex}", "hosts");
        }
    }

    // ---------------- 游戏平台 SNI 修复 ----------------

    /// <summary>
    /// 抑制标记。<c>IsOn</c> 是 OneWay 绑定，视图模型回读设置后回写开关会再次触发 Toggled，
    /// 没有这个标志就会形成「回写 → 事件 → 再操作」的回环。
    /// </summary>
    private bool _suppressSniFixToggle = true;

    private async void SniUu_Toggled(object sender, RoutedEventArgs e)
        => await OnSniFixToggleAsync(sender, null);

    private async void SniTencentHttpDns_Toggled(object sender, RoutedEventArgs e)
        => await OnSniFixToggleAsync(sender, SniFixGroup.TencentHttpDns);

    /// <summary>
    /// 某个分组开关被切换：交给视图模型改设置、启停代理并重写 hosts 托管块。
    /// <para>
    /// 首次开启会写 hosts（程序以管理员身份运行，不会弹 UAC）；界面先把忙碌态打开，
    /// 避免用户在写盘期间又点别的按钮。
    /// </para>
    /// </summary>
    /// <param name="group">传 null 表示 UU 合并开关（加速器 + 远程一起改）。</param>
    private async Task OnSniFixToggleAsync(object sender, SniFixGroup? group)
    {
        if (_suppressSniFixToggle || sender is not ToggleSwitch toggle)
        {
            return;
        }

        App.MainWindow?.SetBusy(true);
        _suppressSniFixToggle = true;
        try
        {
            if (group is { } target)
            {
                await ViewModel.SetSniFixGroupAsync(target, toggle.IsOn);
            }
            else
            {
                await ViewModel.SetSniFixUuAsync(toggle.IsOn);
            }
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"设置 SNI 修复分组时出错：{ex}", "SNI修复");
        }
        finally
        {
            WriteSniFixToggles();
            _suppressSniFixToggle = false;
            App.MainWindow?.SetBusy(false);
        }
    }

    private async void RefreshSniFix_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.RefreshSniFixAsync();
            WriteSniFixToggles();
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"刷新 SNI 修复状态时出错：{ex}", "SNI修复");
        }
    }

    private async void RunSniSelfCheck_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.RunSniSelfCheckAsync();
        }
        catch (Exception ex)
        {
            App.Services?.Log.Error($"SNI 修复自检出错：{ex}", "SNI修复");
        }
    }

    /// <summary>把两个开关回写为设置里的真实状态（写入 hosts 失败时尤其重要）。</summary>
    private void WriteSniFixToggles()
    {
        _suppressSniFixToggle = true;
        try
        {
            SniUuToggle.IsOn = ViewModel.SniFixUu;
            SniTencentHttpDnsToggle.IsOn = ViewModel.SniFixTencentHttpDns;
        }
        finally
        {
            _suppressSniFixToggle = false;
        }
    }
}

