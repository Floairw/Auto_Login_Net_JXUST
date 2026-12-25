using AutoLoginNet.Network;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using AutoLoginNet.Presentation.Services;

// 项目基类与 CommunityToolkit 的 ObservableObject 同名：显式指向项目基类，避免二义性。
using ObservableObject = AutoLoginNet.Presentation.Mvvm.ObservableObject;

namespace AutoLoginNet.Presentation.ViewModels;

/// <summary>
/// 网络工具页根视图模型：只保留页面级命令（Ping、测速、打开目录、刷新）与四个子视图模型的组合。
/// <para>
/// DNS、网卡、SNI 与 hosts 各自独立成 VM，共享同一把 NetworkWriteGate；
/// 页面通过 ViewModel.Dns.*、ViewModel.Adapter.* 等前缀绑定。
/// </para>
/// </summary>
public sealed partial class NetworkToolsViewModel : ObservableObject
{
    private readonly ICoreServices _core;
    private readonly INetworkToolsServices _network;
    private readonly IUiServices _ui;

    [ObservableProperty]
    private string _pingTarget;

    private string _pingResult = "尚未测试";

    [ObservableProperty]
    private bool _isPinging;

    public NetworkToolsViewModel(INetworkToolsServices network, ICoreServices core, IUiServices ui)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _network = network ?? throw new ArgumentNullException(nameof(network));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));

        // 四个子 VM 共用一把闸：DNS、跃点、hosts 与 SNI 改的是同一套系统网络设置
        NetworkWriteGate gate = NetworkWriteGate.Shared;
        Adapter = new AdapterToolsViewModel(network, core, ui, gate);
        Dns = new DnsToolsViewModel(network, core, ui, Adapter, gate);
        Sni = new SniFixViewModel(core, ui, gate);
        Hosts = new HostsToolsViewModel(core, ui, gate);

        PingTarget = _core.Options.Tools.PingTargets.FirstOrDefault() ?? "baidu.com";
    }

    /// <summary>网卡与系统跃点。</summary>
    public AdapterToolsViewModel Adapter { get; }

    /// <summary>DNS 延迟测试与优选。</summary>
    public DnsToolsViewModel Dns { get; }

    /// <summary>游戏平台 SNI 修复。</summary>
    public SniFixViewModel Sni { get; }

    /// <summary>校内域名 hosts 托管。</summary>
    public HostsToolsViewModel Hosts { get; }

    public IReadOnlyList<string> PingTargets => _core.Options.Tools.PingTargets;

    public string PingResult
    {
        get => _pingResult;
        private set => SetProperty(ref _pingResult, value);
    }

    /// <summary>是否可以执行连通性测试。</summary>
    public bool CanPing => !string.IsNullOrWhiteSpace(PingTarget) && !IsPinging;

    partial void OnPingTargetChanged(string value)
    {
        OnPropertyChanged(nameof(CanPing));
        PingCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsPingingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanPing));
        PingCommand.NotifyCanExecuteChanged();
    }

    /// <summary>初始化：依次刷新网卡、DNS、hosts 与 SNI；任一块失败不影响其余块。</summary>
    public async Task InitializeAsync()
    {
        try
        {
            Dns.RefreshProviders();
            await Adapter.InitializeAsync();
            await Dns.RefreshCurrentDnsAsync();
            Dns.OnAdapterChanged();
        }
        catch (Exception ex)
        {
            _core.Log.Error($"初始化网络工具页失败：{ex.Message}", "网络工具");
        }

        try
        {
            await Hosts.RefreshHostsAsync();
        }
        catch (Exception ex)
        {
            _core.Log.Error($"刷新 hosts 状态失败：{ex}", "网络工具");
        }

        try
        {
            await Sni.RefreshSniFixAsync();
        }
        catch (Exception ex)
        {
            _core.Log.Error($"刷新 SNI 修复状态失败：{ex}", "网络工具");
        }
    }

    /// <summary>切换上网网卡：服务切完偏好与跃点后，根 VM 补一次 DNS 文本刷新。</summary>
    public async Task SelectAdapterAsync(string? name)
    {
        await Adapter.SelectAdapterAsync(name);
        await Dns.RefreshCurrentDnsAsync();
        Dns.OnAdapterChanged();
    }

    /// <summary>刷新网卡与 DNS：下拉选中项由页面监听 Adapter.PreferredAdapterName 自行对齐。</summary>
    [RelayCommand]
    public async Task RefreshAdaptersAsync()
    {
        try
        {
            await InitializeAsync();
        }
        catch (Exception ex)
        {
            _core.Log.Error($"刷新网卡与 DNS 时出错：{ex}", "网络工具");
        }
    }

    /// <summary>打开日志目录（三个状态提示条里的同名动作共用）。</summary>
    [RelayCommand]
    public void OpenLogFolder() => _ui.Shell.OpenFolder(AppPaths.LogDirectory);

    /// <summary>打开校园内网测速页；地址未配置时提示去设置里填写，而不是静默无反应。</summary>
    [RelayCommand]
    public async Task OpenCampusSpeedTestAsync()
    {
        try
        {
            string url = _core.Options.Tools.CampusSpeedTestUrl;
            if (string.IsNullOrWhiteSpace(url))
            {
                await _ui.Dialog.ShowMessageAsync(
                    "尚未配置内网测速地址",
                    "校园内网测速页地址因校而异，请在「设置 → 工具」中填写后再试。");
                return;
            }

            _ui.Shell.OpenUrl(url);
        }
        catch (Exception ex)
        {
            _core.Log.Error($"打开内网测速页失败：{ex}", "网络工具");
        }
    }

    /// <summary>打开外网测速页。</summary>
    [RelayCommand]
    public void OpenInternetSpeedTest()
    {
        try
        {
            _ui.Shell.OpenUrl(_core.Options.Tools.InternetSpeedTestUrl);
        }
        catch (Exception ex)
        {
            _core.Log.Error($"打开外网测速页失败：{ex}", "网络工具");
        }
    }

    /// <summary>Ping 指定目标。</summary>
    [RelayCommand(CanExecute = nameof(CanPing))]
    public async Task PingAsync()
    {
        // 连点会并发 ping，最后完成的那个覆盖结果：执行期间直接忽略新的请求
        if (!CanPing)
        {
            return;
        }

        IsPinging = true;
        PingResult = $"正在测试 {PingTarget} …";
        try
        {
            ProbeResult result = await _network.PingService.PingAsync(PingTarget);
            PingResult = result.Summary;
        }
        catch (Exception ex)
        {
            PingResult = $"测试失败：{ex.Message}";
        }
        finally
        {
            IsPinging = false;
        }
    }
}
