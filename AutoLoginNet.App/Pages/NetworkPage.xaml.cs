using AutoLoginNet.App.Infrastructure;
using AutoLoginNet.App.UiSupport;
using AutoLoginNet.Presentation.ViewModels;
using AutoLoginNet.SniFix;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AutoLoginNet.App.Pages;

/// <summary>网络工具页：交互已命令化，这里只留 WinUI 同步（选中项、开关回写）与提权打开 hosts。</summary>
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

        // 刷新命令改在视图模型里执行，下拉选中项只能由属性变更驱动对齐；内联委托不额外增加命名事件处理器。
        ViewModel.Adapter.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(AdapterToolsViewModel.PreferredAdapterName))
            {
                return;
            }

            // 状态可能来自后台线程，选中项只能在界面线程上改
            if (DispatcherQueue.HasThreadAccess) SyncAdapterSelection();
            else DispatcherQueue.TryEnqueue(SyncAdapterSelection);
        };

        Loaded += OnLoaded;
    }

    public NetworkToolsViewModel ViewModel { get; }

    /// <summary>抑制标记：程序性回写下拉选中项时不要触发「切换网卡」。</summary>
    private bool _suppressAdapterSelection;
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
                // 设置页重新加载 dns.yaml 后回到本页，候选列表要立刻反映新提供商
                ViewModel.Dns.RefreshProviders();

                if (firstLoad)
                {
                    await ViewModel.InitializeAsync();
                    SyncAdapterSelection();
                    return;
                }

                // 离开/回到校园网时程序会自动暂停或恢复 hosts 与 SNI，开关必须按真实状态回写
                await ViewModel.Hosts.RefreshHostsAsync();
                await ViewModel.Sni.RefreshSniFixAsync();
            }
            finally
            {
                WriteToggles();
            }
        });
    }

    /// <summary>把下拉选中项对齐到当前偏好（初始化、刷新、托盘切换后都要对齐一次）。</summary>
    private void SyncAdapterSelection()
    {
        _suppressAdapterSelection = true;
        try
        {
            AdapterCombo.SelectedItem = ViewModel.Adapter.AdapterOptions.FirstOrDefault(
                    c => string.Equals(c.Name ?? string.Empty, ViewModel.Adapter.PreferredAdapterName, StringComparison.OrdinalIgnoreCase))
                ?? ViewModel.Adapter.AdapterOptions.FirstOrDefault();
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

    private void HostsToggle_Toggled(object sender, RoutedEventArgs e)
        => ToggleWithWriteBack(sender, "设置 hosts 托管块时出错", "hosts", isOn => ViewModel.Hosts.ToggleHostsAsync(isOn));

    private void SniUu_Toggled(object sender, RoutedEventArgs e)
        => ToggleWithWriteBack(sender, "设置 SNI 修复分组时出错", "SNI修复", isOn => ViewModel.Sni.ToggleSniFixUuAsync(isOn));

    private void SniTencentHttpDns_Toggled(object sender, RoutedEventArgs e)
        => ToggleWithWriteBack(sender, "设置 SNI 修复分组时出错", "SNI修复",
            isOn => ViewModel.Sni.ToggleSniFixGroupAsync(SniFixGroup.TencentHttpDns, isOn));

    private void SniQoderCn_Toggled(object sender, RoutedEventArgs e)
        => ToggleWithWriteBack(sender, "设置 SNI 修复分组时出错", "SNI修复",
            isOn => ViewModel.Sni.ToggleSniFixGroupAsync(SniFixGroup.QoderCn, isOn));

    /// <summary>开关事件：先记下用户意图再交给视图模型排队，最后按真实状态回写开关。</summary>
    private void ToggleWithWriteBack(object sender, string operation, string category, Func<bool, Task> apply)
    {
        if (sender is not ToggleSwitch toggle)
        {
            return;
        }

        // 先记下用户意图：排队期间上一次操作结束会回写开关，可能把它改回旧值
        bool isOn = toggle.IsOn;
        AsyncEventHandler.Fire(operation, category, async () =>
        {
            try
            {
                await apply(isOn);
            }
            finally
            {
                WriteToggles();
            }
        });
    }

    /// <summary>把四个开关回写为视图模型里的真实状态（写入失败时尤其重要）。</summary>
    private void WriteToggles()
    {
        HostsToggle.IsOn = ViewModel.Hosts.HostsIsOn;
        SniUuToggle.IsOn = ViewModel.Sni.SniFixUu;
        SniTencentHttpDnsToggle.IsOn = ViewModel.Sni.SniFixTencentHttpDns;
        SniQoderCnToggle.IsOn = ViewModel.Sni.SniFixQoderCn;
    }

    /// <summary>用记事本打开 hosts 文件，并确保记事本具有管理员权限（否则无法保存修改）。</summary>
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
}
