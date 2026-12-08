using AutoLoginNet.App.Infrastructure;
using AutoLoginNet.App.UiSupport;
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
        // 视图模型交给工厂创建，页面不再自己拼装服务参数
        ViewModel = App.Services.ViewModels.CreateNetworkTools();
        InitializeComponent();

        PingTargetCombo.ItemsSource = ViewModel.PingTargets;

        // 切走再切回时复用同一实例，避免重复订阅与重复初始化
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;

        Loaded += OnLoaded;
    }

    public NetworkToolsViewModel ViewModel { get; }

    /// <summary>抑制标记：程序性回写下拉选中项时不要触发「切换网卡」。</summary>
    private bool _suppressAdapterSelection;

    /// <summary>OnLoaded 是否已执行过：页面被缓存，切走再切回会再次触发 Loaded。</summary>
    private bool _initialized;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 网卡枚举等重活只做一次；之后回到本页只刷新会随网络环境变化的状态
        bool firstLoad = !_initialized;
        _initialized = true;

        AsyncEventHandler.Fire("网络工具页加载失败", "网络工具", async () =>
        {
            try
            {
                if (firstLoad)
                {
                    await ViewModel.InitializeAsync();
                    SyncAdapterSelection();
                }
                else
                {
                    // 离开/回到校园网时程序会自动暂停或恢复 hosts 与 SNI，开关必须按真实状态回写
                    await ViewModel.RefreshHostsAsync();
                    await ViewModel.RefreshSniFixAsync();
                }
            }
            finally
            {
                // 页面加载期间开关处于抑制状态，加载完再按真实状态回写并放开事件
                _suppressHostsToggle = true;
                _suppressSniUuToggle = true;
                _suppressSniTencentHttpDnsToggle = true;
                HostsToggle.IsOn = ViewModel.HostsIsOn;
                WriteSniFixToggles();
                _suppressHostsToggle = false;
                _suppressSniUuToggle = false;
                _suppressSniTencentHttpDnsToggle = false;
            }
        });
    }

    private void RefreshAdapter_Click(object sender, RoutedEventArgs e)
        => AsyncEventHandler.Fire("刷新网卡列表时出错", "网卡", async () =>
        {
            await ViewModel.InitializeAsync();
            SyncAdapterSelection();
        });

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

    private void AdapterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressAdapterSelection || AdapterCombo.SelectedItem is not AdapterChoice choice)
        {
            return;
        }

        AsyncEventHandler.Fire("切换上网网卡时出错", "网卡", async () =>
        {
            await ViewModel.SelectAdapterAsync(choice.Name);
            SyncAdapterSelection();
        });
    }

    private void Ping_Click(object sender, RoutedEventArgs e)
        => AsyncEventHandler.Fire("Ping 测试失败", "网络工具", ViewModel.PingAsync);

    private void CampusSpeedTest_Click(object sender, RoutedEventArgs e)
        => AsyncEventHandler.Fire("打开内网测速页失败", "网络工具", async () =>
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
        });

    private void InternetSpeedTest_Click(object sender, RoutedEventArgs e)
        => ShellHelper.OpenUrl(App.Services.Options.Tools.InternetSpeedTestUrl);

    // ---------------- 校内域名解析（hosts） ----------------

    /// <summary>
    /// 抑制标记。<c>IsOn</c> 是 OneWay 绑定，视图模型回读状态时会再次触发 Toggled，
    /// 没有这个标志就会形成「回写 → 事件 → 再操作」的回环。
    /// </summary>
    private bool _suppressHostsToggle = true;

    private void HostsToggle_Toggled(object sender, RoutedEventArgs e)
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

        App.Services?.Busy.SetBusy(true);
        _suppressHostsToggle = true;
        AsyncEventHandler.Fire("设置 hosts 托管块时出错", "hosts", async () =>
        {
            try
            {
                await ViewModel.SetHostsEnabledAsync(toggle.IsOn);
            }
            finally
            {
                // 用真实状态回写开关，避免界面与实际情况不一致
                toggle.IsOn = ViewModel.HostsIsOn;
                _suppressHostsToggle = false;
                App.Services?.Busy.SetBusy(false);
            }
        });
    }

    private void RefreshHosts_Click(object sender, RoutedEventArgs e)
        => AsyncEventHandler.Fire("刷新 hosts 状态时出错", "hosts", async () =>
        {
            await ViewModel.RefreshHostsAsync();

            _suppressHostsToggle = true;
            HostsToggle.IsOn = ViewModel.HostsIsOn;
            _suppressHostsToggle = false;
        });


    /// <summary>状态提示里的「打开日志目录」动作：把用户直接带到日志所在位置。</summary>
    private void OpenLogFolder_Click(object sender, RoutedEventArgs e)
        => ShellHelper.OpenFolder(AutoLoginNet.AppPaths.LogDirectory);

    /// <summary>
    /// 用记事本打开 hosts 文件，并确保记事本具有管理员权限（否则无法保存修改）。
    /// </summary>
    private void EditHosts_Click(object sender, RoutedEventArgs e)
        => AsyncEventHandler.Fire("打开 hosts 文件失败", "hosts", async () =>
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
        });

    // ---------------- 游戏平台 SNI 修复 ----------------

    /// <summary>
    /// 两个开关各自的抑制标记。<c>IsOn</c> 是 OneWay 绑定，视图模型回读设置后回写开关会再次触发 Toggled，
    /// 没有标志就会形成「回写 → 事件 → 再操作」的回环；共用标记则会吞掉另一个开关的快速点击。
    /// </summary>
    private bool _suppressSniUuToggle = true;

    private bool _suppressSniTencentHttpDnsToggle = true;

    /// <summary>SNI 开关操作的排队闸：视图模型同一时间只接受一次网络写入。</summary>
    private readonly SemaphoreSlim _sniFixGate = new(1, 1);

    private void SniUu_Toggled(object sender, RoutedEventArgs e)
        => AsyncEventHandler.Fire("设置 SNI 修复分组时出错", "SNI修复", () => OnSniFixToggleAsync(sender, null));

    private void SniTencentHttpDns_Toggled(object sender, RoutedEventArgs e)
        => AsyncEventHandler.Fire("设置 SNI 修复分组时出错", "SNI修复", () => OnSniFixToggleAsync(sender, SniFixGroup.TencentHttpDns));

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
        if (IsSniFixToggleSuppressed(group) || sender is not ToggleSwitch toggle)
        {
            return;
        }

        // 先记下用户意图：排队期间上一次操作结束会回写开关，可能把它改回旧值
        bool isOn = toggle.IsOn;
        App.Services?.Busy.SetBusy(true);
        SetSniFixToggleSuppressed(group, true);
        try
        {
            // 两个开关各自独立，但视图模型同一时间只接受一次网络写入：排队而不是丢弃后一次点击
            await _sniFixGate.WaitAsync();
            try
            {
                if (group is { } target)
                {
                    await ViewModel.SetSniFixGroupAsync(target, isOn);
                }
                else
                {
                    await ViewModel.SetSniFixUuAsync(isOn);
                }
            }
            finally
            {
                _sniFixGate.Release();
            }
        }
        finally
        {
            WriteSniFixToggles();
            SetSniFixToggleSuppressed(group, false);
            App.Services?.Busy.SetBusy(false);
        }
    }

    private bool IsSniFixToggleSuppressed(SniFixGroup? group)
        => group is null ? _suppressSniUuToggle : _suppressSniTencentHttpDnsToggle;

    private void SetSniFixToggleSuppressed(SniFixGroup? group, bool value)
    {
        if (group is null)
        {
            _suppressSniUuToggle = value;
        }
        else
        {
            _suppressSniTencentHttpDnsToggle = value;
        }
    }

    private void RefreshSniFix_Click(object sender, RoutedEventArgs e)
        => AsyncEventHandler.Fire("刷新 SNI 修复状态时出错", "SNI修复", async () =>
        {
            await ViewModel.RefreshSniFixAsync();
            WriteSniFixToggles();
        });

    private void RunSniSelfCheck_Click(object sender, RoutedEventArgs e)
        => AsyncEventHandler.Fire("SNI 修复自检出错", "SNI修复", ViewModel.RunSniSelfCheckAsync);

    /// <summary>把两个开关回写为设置里的真实状态（写入 hosts 失败时尤其重要）。</summary>
    private void WriteSniFixToggles()
    {
        // 保留外层临时的抑制状态：调用方可能正在处理其中一个开关
        bool suppressUu = _suppressSniUuToggle;
        bool suppressTencent = _suppressSniTencentHttpDnsToggle;
        _suppressSniUuToggle = true;
        _suppressSniTencentHttpDnsToggle = true;
        try
        {
            SniUuToggle.IsOn = ViewModel.SniFixUu;
            SniTencentHttpDnsToggle.IsOn = ViewModel.SniFixTencentHttpDns;
        }
        finally
        {
            _suppressSniUuToggle = suppressUu;
            _suppressSniTencentHttpDnsToggle = suppressTencent;
        }
    }
}

