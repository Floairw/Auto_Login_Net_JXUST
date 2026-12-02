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

    private async void ApplyDns_Click(object sender, RoutedEventArgs e)
    {
        App.MainWindow?.SetBusy(true);
        try
        {
            await ViewModel.ApplyRecommendedAsync();
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"应用推荐 DNS 时出错：{ex}", "DNS");
        }
        finally
        {
            App.MainWindow?.SetBusy(false);
        }
    }

    private async void Automatic_Click(object sender, RoutedEventArgs e)
    {
        App.MainWindow?.SetBusy(true);
        try
        {
            await ViewModel.SetAutomaticAsync();
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"恢复自动 DNS 时出错：{ex}", "DNS");
        }
        finally
        {
            App.MainWindow?.SetBusy(false);
        }
    }

    // ---------------- 系统首选网卡（IPv4 接口跃点） ----------------

    /// <summary>
    /// 把当前网卡设为系统首选。
    /// <para>
    /// 确认框必须讲清三件事：会改变系统选路、失败怎么恢复、会不会再提权——
    /// 用户知道要发生什么，才不会把网络异常误当成程序故障。
    /// </para>
    /// </summary>
    private async void SetSystemPreferred_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            bool confirmed = await ShellHelper.ConfirmAsync(
                XamlRoot,
                "设为系统首选网卡",
                "将修改系统 IPv4 接口跃点：选定的上网网卡改为 10，其余已连接网卡改为 9000，"
                + "让系统优先从这张网卡上网。\n\n"
                + "这会改变系统选路（可能影响其它网卡上的网络），但不会禁用任何网卡。\n"
                + "程序以管理员身份运行，点击「确定」后直接生效、不会再弹 UAC；之后可随时点「恢复系统自动跃点」还原。",
                "确定");

            if (!confirmed)
            {
                return;
            }

            App.MainWindow?.SetBusy(true);
            try
            {
                await ViewModel.SetSystemPreferredAsync();
            }
            finally
            {
                App.MainWindow?.SetBusy(false);
            }
        }
        catch (Exception ex)
        {
            // async void 里漏出来的异常会直接进未处理异常，把按钮点击变成崩溃；这里兜底记日志
            App.Services?.Log.Error($"设置系统首选网卡时出错：{ex}", "网络");
        }
    }

    /// <summary>按上次应用前保存的快照恢复原跃点。</summary>
    private async void RestoreAdapterPriority_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            bool confirmed = await ShellHelper.ConfirmAsync(
                XamlRoot,
                "恢复系统自动跃点",
                "将按上次应用前保存的快照，把各网卡的 IPv4 接口跃点恢复成原值，系统重新按默认跃点自动选路。\n\n"
                + "程序以管理员身份运行，点击「确定」后直接生效、不会再弹 UAC。是否继续？",
                "确定");

            if (!confirmed)
            {
                return;
            }

            App.MainWindow?.SetBusy(true);
            try
            {
                await ViewModel.RestoreAdapterPriorityAsync();
            }
            finally
            {
                App.MainWindow?.SetBusy(false);
            }
        }
        catch (Exception ex)
        {
            App.Services?.Log.Error($"恢复系统自动跃点时出错：{ex}", "网络");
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

    /// <summary>从最近一次 hosts 备份还原：先确认备份信息，再交给视图模型执行。</summary>
    private async void RestoreHosts_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string? backup = ViewModel.DescribeLatestHostsBackup();
            if (backup is null)
            {
                await ShellHelper.ShowMessageAsync(
                    XamlRoot,
                    "没有可用的 hosts 备份",
                    "备份只在写入托管块且内容发生变化时自动生成；如果从未开启过「校内域名解析」，就没有可还原的内容。");
                return;
            }

            bool confirmed = await ShellHelper.ConfirmAsync(
                XamlRoot,
                "从备份还原 hosts",
                $"将把 hosts 恢复为备份 {backup} 的内容。\n\n还原前会把当前 hosts 另存为备份，操作可撤销。确定继续吗？",
                "还原");
            if (!confirmed)
            {
                return;
            }

            App.MainWindow?.SetBusy(true);
            bool success = await ViewModel.RestoreLatestHostsBackupAsync();

            // 还原后托管块状态可能变化，用真实状态回写开关（OneWay 绑定不会自动同步）
            _suppressHostsToggle = true;
            HostsToggle.IsOn = ViewModel.HostsIsOn;
            _suppressHostsToggle = false;

            if (!success)
            {
                await ShellHelper.ShowMessageAsync(XamlRoot, "还原 hosts 失败", ViewModel.HostsStatus);
            }
        }
        catch (Exception ex)
        {
            // async void 链路上漏出的异常会变成未处理异常，这里兜底并记日志
            App.Services?.Log.Error($"从备份还原 hosts 失败：{ex}", "hosts");
        }
        finally
        {
            App.MainWindow?.SetBusy(false);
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

