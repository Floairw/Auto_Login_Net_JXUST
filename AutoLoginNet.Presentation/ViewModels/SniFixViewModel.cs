using System.Threading;

using AutoLoginNet.Configuration;
using AutoLoginNet.Configuration.Yaml;
using AutoLoginNet.Hosts;
using AutoLoginNet.Presentation.Services;
using AutoLoginNet.SniFix;

using CommunityToolkit.Mvvm.Input;

// 项目基类与 CommunityToolkit 的 ObservableObject 同名：显式指向项目基类，避免二义性。
using ObservableObject = AutoLoginNet.Presentation.Mvvm.ObservableObject;

namespace AutoLoginNet.Presentation.ViewModels;

/// <summary>
/// 网络工具页的「SNI 修复」视图模型：分组开关、hosts 接管状态与分片代理状态。
/// <para>
/// 从 NetworkToolsViewModel 拆成独立视图模型：本功能自带服务（SniFixService）与提权子命令，
/// 单独成类后不再依赖根视图模型里的其它成员。
/// </para>
/// <para>
/// 改系统网络设置（hosts）必须与 DNS、网卡跃点等操作互斥，因此写入统一走构造注入的
/// <see cref="NetworkWriteGate"/>；本功能内的连续开关点击仍用私有排队闸保证按序执行。
/// </para>
/// </summary>
public sealed partial class SniFixViewModel : ObservableObject
{
    private readonly ICoreServices _core;
    private readonly IUiServices _ui;
    private readonly NetworkWriteGate _gate;

    private string _sniFixStatus = "正在读取 SNI 修复状态…";
    private HostsState _sniFixHostsState = HostsState.Unknown;

    /// <summary>
    /// SNI 开关操作的排队闸：同一时间只接受一次开关写入。
    /// <para>各开关相互独立，后到的点击排队执行而不是被丢弃。</para>
    /// </summary>
    private readonly SemaphoreSlim _sniFixToggleGate = new(1, 1);

    /// <summary>构造视图模型：依赖全部由外部注入。</summary>
    /// <param name="core">基础服务：SNI、hosts、配置与日志。</param>
    /// <param name="ui">界面服务：忙碌条。</param>
    /// <param name="gate">与 DNS、网卡、hosts 等网络写入共享的互斥闸。</param>
    public SniFixViewModel(ICoreServices core, IUiServices ui, NetworkWriteGate gate)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    }

    /// <summary>配置是否允许使用该功能（关闭时整块卡片隐藏）。</summary>
    public bool SniFixFeatureEnabled => _core.SniFix.FeatureEnabled;

    /// <summary>本机监听地址（界面展示）。</summary>
    public string SniFixListenText => $"{SniFixTargets.ListenAddress}:{SniFixTargets.ListenPort}";

    /// <summary>UU（加速器 + 远程）开关状态：两组在界面上是一个开关。</summary>
    public bool SniFixUu
        => _core.SniFix.Settings.IsGroupEnabled(SniFixGroup.UuRemote)
            || _core.SniFix.Settings.IsGroupEnabled(SniFixGroup.UuAccelerator);

    /// <summary>腾讯 HTTPDNS 分组的开关状态。</summary>
    public bool SniFixTencentHttpDns => _core.SniFix.Settings.IsGroupEnabled(SniFixGroup.TencentHttpDns);

    /// <summary>Qoder CN 分组的开关状态。</summary>
    public bool SniFixQoderCn => _core.SniFix.Settings.IsGroupEnabled(SniFixGroup.QoderCn);

    /// <summary>当前启用的分组要接管的域名（界面预览）。</summary>
    public IReadOnlyList<HostsEntry> SniFixEntries => _core.SniFix.BuildEntries(_core.SniFix.EnabledGroups);

    /// <summary>规则条数说明。</summary>
    public string SniFixEntryCountText => $"共 {SniFixEntries.Count} 条规则";

    /// <summary>hosts 是否已接管（开关的初始位置参考）。</summary>
    public bool SniFixIsOn => _sniFixHostsState == HostsState.Applied && _core.SniFix.EnabledGroups.Count > 0;

    /// <summary>hosts 接管状态说明。</summary>
    public string SniFixStateText
    {
        get
        {
            if (_core.SniFix.EnabledGroups.Count == 0)
            {
                return "未接管";
            }

            return _sniFixHostsState switch
            {
                HostsState.Applied => "已接管域名",
                HostsState.Outdated => "规则已变更，需要重新接管",
                HostsState.Unknown => "无法读取 hosts 文件",
                _ => "待接管",
            };
        }
    }

    /// <summary>状态说明文本。</summary>
    public string SniFixStatus
    {
        get => _sniFixStatus;
        private set => SetProperty(ref _sniFixStatus, value);
    }

    /// <summary>读取 hosts 托管块与代理状态。</summary>
    [RelayCommand]
    public async Task RefreshSniFixAsync()
    {
        if (!SniFixFeatureEnabled)
        {
            return;
        }

        IReadOnlyList<HostsEntry> entries = SniFixEntries;
        HostsStatusInfo info = await _core.HostsFile.GetBlockStatusInfoAsync(HostsBlocks.SniFix, entries);

        _sniFixHostsState = info.State;

        OnPropertiesChanged(
            nameof(SniFixIsOn),
            nameof(SniFixStateText),
            nameof(SniFixEntries),
            nameof(SniFixEntryCountText));

        SniFixStatus = BuildSniFixStatus(info, entries.Count);
    }

    /// <summary>
    /// 开关某个分组：先改设置，再交给 SniFixService 在同一把闸内按新分组启停代理并重写 hosts 托管块。
    /// <para>
    /// 顺序不能反：hosts 指向本机后，域名只会连到代理；代理没起来时接管反而是断网。
    /// 因此服务在代理启动失败时不写 hosts，失败原因显示在界面上。
    /// </para>
    /// <para>互斥改用共享的网络写入闸：与 DNS、跃点、hosts 的修改同一时间只允许一个。</para>
    /// </summary>
    public Task SetSniFixGroupAsync(SniFixGroup group, bool enabled)
        => _gate.RunAsync(
            () => SetSniFixGroupCoreAsync(group, enabled),
            message => SniFixStatus = message);

    private async Task SetSniFixGroupCoreAsync(SniFixGroup group, bool enabled)
    {
        if (!SniFixFeatureEnabled)
        {
            return;
        }

        SniFixOptions settings = _core.SniFix.Settings;
        switch (group)
        {
            // UU 加速器与 UU 远程共用界面上同一个开关，改哪个都同时改两个分组
            case SniFixGroup.UuRemote:
            case SniFixGroup.UuAccelerator:
                settings.SetGroupEnabled(SniFixGroup.UuRemote, enabled);
                settings.SetGroupEnabled(SniFixGroup.UuAccelerator, enabled);
                break;
            case SniFixGroup.TencentHttpDns:
                settings.SetGroupEnabled(SniFixGroup.TencentHttpDns, enabled);
                break;
            case SniFixGroup.QoderCn:
                settings.SetGroupEnabled(SniFixGroup.QoderCn, enabled);
                break;
            default:
                return;
        }

        await CommitSniFixSettingsAsync();
    }

    /// <summary>UU 合并开关（加速器 + 远程一起开关）。</summary>
    public Task SetSniFixUuAsync(bool enabled)
        => _gate.RunAsync(
            () => SetSniFixUuCoreAsync(enabled),
            message => SniFixStatus = message);

    private async Task SetSniFixUuCoreAsync(bool enabled)
    {
        if (!SniFixFeatureEnabled)
        {
            return;
        }

        SniFixOptions settings = _core.SniFix.Settings;
        settings.SetGroupEnabled(SniFixGroup.UuRemote, enabled);
        settings.SetGroupEnabled(SniFixGroup.UuAccelerator, enabled);
        await CommitSniFixSettingsAsync();
    }

    /// <summary>切换 UU 合并开关（加速器 + 远程）；与真实状态一致时说明是回写触发，直接忽略。</summary>
    public Task ToggleSniFixUuAsync(bool isOn)
        => isOn == IsUuGroupFullyEnabled()
            ? Task.CompletedTask
            : RunSniToggleQueuedAsync(() => SetSniFixUuAsync(isOn));

    /// <summary>切换单个分组开关；与真实状态一致时说明是回写触发，直接忽略。</summary>
    public Task ToggleSniFixGroupAsync(SniFixGroup group, bool isOn)
        => isOn == _core.SniFix.Settings.IsGroupEnabled(group)
            ? Task.CompletedTask
            : RunSniToggleQueuedAsync(() => SetSniFixGroupAsync(group, isOn));

    /// <summary>两个 UU 分组都开着才算「已开启」，只有一个开着时仍要按用户意图补齐另一个。</summary>
    private bool IsUuGroupFullyEnabled()
        => _core.SniFix.Settings.IsGroupEnabled(SniFixGroup.UuRemote)
            && _core.SniFix.Settings.IsGroupEnabled(SniFixGroup.UuAccelerator);

    /// <summary>排队执行一次开关操作；写 hosts 期间保持忙碌条。</summary>
    private async Task RunSniToggleQueuedAsync(Func<Task> operation)
    {
        _ui.Busy.SetBusy(true);
        try
        {
            await _sniFixToggleGate.WaitAsync();
            try
            {
                await operation();
            }
            finally
            {
                _sniFixToggleGate.Release();
            }
        }
        finally
        {
            _ui.Busy.SetBusy(false);
        }
    }

    /// <summary>
    /// 设置改完之后：交给服务在同一把闸内启停代理并重写 hosts 托管块，
    /// 避免与校园网守卫交错出「代理已停、hosts 块还在」的中间态。
    /// </summary>
    private async Task CommitSniFixSettingsAsync()
    {
        // 配置读取失败时保存会被拒绝：开关只在本次运行内生效，重启后回到原值，
        // 因此必须把结果反映到状态文本，不能当作保存成功。
        SettingsSaveResult save = _core.SaveSettings(_core.Options);
        bool saveFailed = !save.Succeeded;
        if (saveFailed)
        {
            _core.Log.Error($"保存 SNI 修复开关失败：{save.ErrorMessage}", "SNI修复");
        }

        // 开关状态变化后主动通知：界面绑定与页面开关回写都读取这两个属性，
        // 排队期间开关可能被上一次操作改回旧值；这里对应原页面 WriteToggles 的回写时机。
        OnPropertiesChanged(
            nameof(SniFixUu),
            nameof(SniFixTencentHttpDns),
            nameof(SniFixQoderCn),
            nameof(SniFixEntries),
            nameof(SniFixEntryCountText));

        IReadOnlyList<SniFixGroup> groups = _core.SniFix.EnabledGroups;
        string? proxyError = null;
        HostsApplyResult? result = null;

        try
        {
            result = await _core.SniFix.ApplyGroupsAsync(_core.HostsFile, groups);
        }
        catch (Exception ex)
        {
            proxyError = $"分片代理启动失败：{ex.Message}";
            _core.Log.Error(proxyError, "SNI修复");
        }

        if (proxyError is not null)
        {
            await RefreshSniFixAsync();
            SniFixStatus = $"{proxyError}；为避免断网，hosts 未改动。";
            return;
        }

        await RefreshSniFixAsync();
        if (result is not null && !result.Success)
        {
            SniFixStatus = result.Message;
        }

        if (saveFailed)
        {
            SniFixStatus = $"{SniFixStatus}（开关未能写入配置文件：{save.ErrorMessage}，重启后会恢复原值）";
        }
    }

    /// <summary>
    /// 跑一次 SNI 修复自检：分组配置、代理状态、监听端口、hosts 托管块与驱动文件。
    /// 只做检查，不启停代理、不写 hosts。
    /// </summary>
    [RelayCommand]
    public async Task RunSniSelfCheckAsync()
    {
        try
        {
            await RunSniSelfCheckCoreAsync();
        }
        catch (Exception ex)
        {
            // 命令体漏出的异常会在界面线程重抛并结束进程，这里只记日志
            SniFixStatus = $"自检失败：{ex.Message}";
            _core.Log.Error($"SNI 修复自检失败：{ex}", "SNI修复");
        }
    }

    /// <summary>自检的实际执行体；异常由上面的命令入口兜底。</summary>
    private async Task RunSniSelfCheckCoreAsync()
    {
        IReadOnlyList<HostsEntry> entries = _core.SniFix.BuildEntries(_core.SniFix.EnabledGroups);
        HostsStatusInfo info = await _core.HostsFile
            .GetBlockStatusInfoAsync(HostsBlocks.SniFix, entries)
            .ConfigureAwait(true);

        var checker = new SniFixSelfCheck(
            _core.Options.SniFix,
            () => new SniProxyStatus(_core.SniFix.IsRunning, _core.SniFix.ListenAddress, _core.SniFix.ListenPort),
            ProbeProxyPortAsync,
            () => new SniHostsBlockState(info.State, entries.Count),
            () => _core.SniFix.DriverStatus);

        SniCheckReport report = await checker.RunAsync().ConfigureAwait(true);

        string firstError = report.Items
            .FirstOrDefault(item => item.Status == SniCheckStatus.Error) is { } item
            ? $" 首个问题：{item.Name}——{item.Detail}"
            : string.Empty;

        // 自检结果必须写入日志：界面状态会被下一次操作覆盖，日志是事后排障的唯一依据。
        foreach (SniCheckItem check in report.Items)
        {
            string line = $"SNI 自检·{check.Name}：{DescribeSniCheckStatus(check.Status)}——{check.Detail}";
            switch (check.Status)
            {
                case SniCheckStatus.Error:
                    _core.Log.Error(line, "SNI修复");
                    break;
                case SniCheckStatus.Warning:
                    _core.Log.Warn(line, "SNI修复");
                    break;
                default:
                    _core.Log.Info(line, "SNI修复");
                    break;
            }
        }

        _core.Log.Info($"SNI 修复自检完成：{report.Summary}", "SNI修复");

        SniFixStatus = $"自检：{report.Summary}。{firstError}";
    }

    /// <summary>把自检状态映射成日志里的中文结论。</summary>
    private static string DescribeSniCheckStatus(SniCheckStatus status) => status switch
    {
        SniCheckStatus.Ok => "通过",
        SniCheckStatus.Warning => "警告",
        _ => "错误",
    };

    /// <summary>探测分片代理端口是否真的在监听。</summary>
    private static async Task<bool> ProbeProxyPortAsync(string address, int port, CancellationToken cancellationToken)
    {
        if (port <= 0)
        {
            return false;
        }

        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            await client.ConnectAsync(System.Net.IPAddress.Parse(address), port, timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private string BuildSniFixStatus(HostsStatusInfo info, int entryCount)
    {
        if (entryCount == 0)
        {
            // 分组全关时托管块本该被移除；还留着就是残留，不清掉会让这些域名一直指向本机
            return info.State == HostsState.Outdated
                ? "hosts 里还残留着上一轮的分组规则，会让相关域名继续指向本机代理；请点击下方「修改 hosts 文件」移除。"
                : "未接管任何域名。建议先启动目标客户端，再开启任一分组：开启后这些域名会被指向本机分片代理，接管期间才启动的客户端可能连不上服务器。";
        }

        bool running = _core.SniFix.IsRunning;
        string proxyText = running
            ? $"分片代理正在 {SniFixListenText} 监听"
            : "分片代理未运行，请关闭后再开启任一分组";

        return info.State switch
        {
            HostsState.Applied => BuildAppliedStatus(entryCount, proxyText),
            HostsState.Outdated => "hosts 托管块内容与当前规则不一致，请重新开关任一分组。",
            HostsState.Unknown => "无法读取 hosts 文件，请检查权限或文件是否存在。",
            _ => "hosts 中尚未写入托管块（这类加速工具常会互相覆盖 hosts，例如 Steam++，请点击下方「修改 hosts 文件」重新写入。",
        };
    }

    /// <summary>
    /// 已接管时的状态说明：TLS 分片、协议伪装与 Qoder CN 入口重定向分开报数，便于判断卡在哪一层。
    /// 各层解决不同层面的封锁，任一层失效都会让客户端出现不同症状。
    /// </summary>
    private string BuildAppliedStatus(int entryCount, string proxyText)
    {
        string tls = $"TLS 层：接受 {_core.SniFix.AcceptedConnections} 次，分片 {_core.SniFix.FragmentedConnections} 次"
            + (_core.SniFix.FailedConnections > 0 ? $"，失败 {_core.SniFix.FailedConnections} 次" : string.Empty)
            + "。";

        string disguise;
        if (_core.SniFix.IsDisguiseRunning)
        {
            disguise = $"协议伪装层：拆分 {_core.SniFix.DisguisedTcpConnections} 个私有协议连接，"
                + $"UDP 探测 {_core.SniFix.DisguisedUdpProbes} 个、回包 {_core.SniFix.DisguisedUdpReplies} 个。";
        }
        else if (!string.IsNullOrEmpty(_core.SniFix.DisguiseError))
        {
            disguise = "协议伪装层不可用（登录仍可正常，云联机等依赖私有协议的功能会受限）："
                + _core.SniFix.DisguiseError;
        }
        else
        {
            disguise = "协议伪装层未运行。";
        }

        string qoder = string.Empty;
        if (_core.SniFix.EnabledGroups.Contains(SniFixGroup.QoderCn))
        {
            qoder = _core.SniFix.IsQoderRedirectRunning
                ? $"Qoder CN 入口重定向运行中：已改写 {_core.SniFix.QoderRedirectedOutboundPackets} 个出站报文。"
                : !string.IsNullOrEmpty(_core.SniFix.QoderRedirectError)
                    ? "Qoder CN 入口重定向不可用：" + _core.SniFix.QoderRedirectError
                    : "Qoder CN 入口重定向未运行。";
        }

        return $"已接管 {entryCount} 个域名，{proxyText}。{tls}{disguise}{qoder}"
            + "确保接管处于开启状态以及软件后台存在，否则修复失效";
    }
}
