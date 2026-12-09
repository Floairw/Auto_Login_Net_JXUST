using AutoLoginNet.Hosts;
using AutoLoginNet.Network;
using System.Collections.ObjectModel;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using AutoLoginNet.Presentation.Services;

// 项目基类与 CommunityToolkit 的 ObservableObject 同名：显式指向项目基类，避免二义性。
using ObservableObject = AutoLoginNet.Presentation.Mvvm.ObservableObject;
// 全局忙碌条包装已抽到 Mvvm/UiOperationScope：用别名引入，避免整包导入 Mvvm 后与工具包同名类型冲突。
using UiOperationScope = AutoLoginNet.Presentation.Mvvm.UiOperationScope;

namespace AutoLoginNet.Presentation.ViewModels;

/// <summary>上网网卡下拉项。<see cref="Name"/> 为 <c>null</c> 表示「自动选择」。</summary>
public sealed record AdapterChoice(string? Name, string Label);

/// <summary>网络工具页视图模型：DNS 优选、网速测试与网络诊断。</summary>
public sealed partial class NetworkToolsViewModel : ObservableObject
{
    private readonly ICoreServices _core;
    private readonly INetworkToolsServices _network;
    private readonly IUiServices _ui;

    /// <summary>上网网卡偏好：托盘菜单与这里共用同一份设置。</summary>
    private readonly AdapterSwitcher _adapterSwitcher;

    /// <summary>切换上网网卡（保存偏好 + 同步系统跃点）：与托盘右键菜单走同一个服务。</summary>
    private readonly AdapterSwitchService _switchService;

    /// <summary>系统首选网卡按钮的入口；下拉框切换网卡走 <see cref="AdapterSwitchService"/>。</summary>
    private readonly AdapterPriorityLauncher _priorityLauncher;

    private AdapterInfo? _adapter;
    private string _adapterText = "正在解析活动网卡…";
    private string _currentDnsText = "—";
    private string _dnsStatus = "点击「测试全部」，将自动选出延迟最低的首选与备选 DNS。";
    private string _adapterPriorityStatus = "尚未设置系统首选网卡：系统按默认跃点自动选路。";
    private DnsPair? _recommended;

    [ObservableProperty]
    private string _pingTarget;

    private string _pingResult = "尚未测试";

    [ObservableProperty]
    private bool _isMeasuring;

    [ObservableProperty]
    private bool _isPinging;

    private HostsState _hostsState = HostsState.Unknown;
    private int _hostsAlreadyMapped;
    private string _hostsStatus = "正在读取 hosts 状态…";

    /// <summary>
    /// 改系统网络设置（DNS、跃点）与 hosts 的操作共享一把闸。
    /// 两处同时改会互相覆盖，界面上还会留下两条互相矛盾的结论（例如「已应用」后又出现失败）。
    /// </summary>
    private int _networkWriteBusy;

    private const string NetworkWriteBusyText = "上一次网络设置操作尚未完成，请稍候再试。";

    public NetworkToolsViewModel(INetworkToolsServices network, ICoreServices core, IUiServices ui)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _network = network ?? throw new ArgumentNullException(nameof(network));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));

        _adapterSwitcher = new AdapterSwitcher(core, network, ui);
        _switchService = new AdapterSwitchService(core, network, ui);
        _priorityLauncher = new AdapterPriorityLauncher(network, core);

        foreach (DnsProvider provider in _network.DnsService.Providers)
        {
            DnsCandidates.Add(new DnsCandidateEntry(provider));
        }

        PingTarget = _core.Options.Tools.PingTargets.FirstOrDefault() ?? "baidu.com";

        // 命令改由 [RelayCommand] 源生成器生成，不再在构造函数里手工实例化。
        // 「设为系统首选网卡」「恢复系统自动跃点」执行的是带确认对话框的流程，
        // 而生成器要求命令名与执行方法同名，会与现有不带确认的公共方法冲突，
        // 因此这两个命令保留手工实例化：执行期自锁与异常记日志仍按原样保证。
        SetSystemPreferredCommand = new AsyncRelayCommand(
            () => ExecuteLoggedAsync(SetSystemPreferredWithConfirmAsync, LogCommandError("设置系统首选网卡")),
            () => _adapter.HasValue);

        RestoreAdapterPriorityCommand = new AsyncRelayCommand(
            () => ExecuteLoggedAsync(RestoreAdapterPriorityWithConfirmAsync, LogCommandError("恢复系统自动跃点")),
            () => _priorityLauncher.HasSnapshot);
    }

    /// <summary>把当前网卡设为系统首选（含确认）。</summary>
    public IAsyncRelayCommand SetSystemPreferredCommand { get; }

    /// <summary>恢复系统自动跃点（含确认）。</summary>
    public IAsyncRelayCommand RestoreAdapterPriorityCommand { get; }

    public ObservableCollection<DnsCandidateEntry> DnsCandidates { get; } = new();

    /// <summary>可选的上网网卡（首项固定为「自动选择」）。</summary>
    public ObservableCollection<AdapterChoice> AdapterOptions { get; } = new();

    /// <summary>当前偏好的网卡名称，空字符串表示自动选择。</summary>
    public string PreferredAdapterName => _adapterSwitcher.PreferredName;

    public IReadOnlyList<string> PingTargets => _core.Options.Tools.PingTargets;

    public string AdapterText
    {
        get => _adapterText;
        private set => SetProperty(ref _adapterText, value);
    }

    public string CurrentDnsText
    {
        get => _currentDnsText;
        private set => SetProperty(ref _currentDnsText, value);
    }

    public string DnsStatus
    {
        get => _dnsStatus;
        private set => SetProperty(ref _dnsStatus, value);
    }

    /// <summary>系统首选网卡操作的状态说明（与 DNS 的状态分开，避免两块功能互相覆盖提示）。</summary>
    public string AdapterPriorityStatus
    {
        get => _adapterPriorityStatus;
        private set => SetProperty(ref _adapterPriorityStatus, value);
    }

    /// <summary>
    /// 是否存在可恢复的跃点快照（「恢复」按钮可用性）。
    /// <para>
    /// 刻意直接在 getter 里读服务：快照是磁盘文件，界面缓存可能与实际状态不一致，
    /// 每次读取文件系统再判断最便宜也最不会骗人。
    /// </para>
    /// </summary>
    public bool CanRestoreAdapterPriority => _network.AdapterPriority.HasSnapshot;

    /// <summary>测量状态变化后刷新按钮可用性与相关属性。</summary>
    partial void OnIsMeasuringChanged(bool value)
    {
        OnPropertiesChanged(nameof(CanMeasure), nameof(CanApply), nameof(CanResetDns));
        RaiseNetworkCommandsCanExecute();
    }

    /// <summary>是否可以开始 DNS 延迟测试（直接绑定到按钮）：必须先解析到上网网卡。</summary>
    public bool CanMeasure => _adapter.HasValue && !IsMeasuring;

    /// <summary>是否可以「改为自动获取」：同样只对当前上网网卡生效。</summary>
    public bool CanResetDns => _adapter.HasValue && !IsMeasuring;

    /// <summary>是否已选出可应用的推荐 DNS。</summary>
    public bool CanApply => _recommended.HasValue && !IsMeasuring;

    /// <summary>
    /// Ping 是否正在执行：期间禁止再次发起，避免连点后结果被最后完成的那个覆盖。
    /// 状态变化后刷新「连通性测试」按钮可用性。
    /// </summary>
    partial void OnIsPingingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanPing));
        PingCommand.NotifyCanExecuteChanged();
    }

    /// <summary>是否可以执行连通性测试。</summary>
    public bool CanPing => !string.IsNullOrWhiteSpace(PingTarget) && !IsMeasuring && !IsPinging;

    /// <summary>测试目标变化后刷新「连通性测试」按钮可用性。</summary>
    partial void OnPingTargetChanged(string value)
    {
        PingCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanPing));
    }

    public string PingResult
    {
        get => _pingResult;
        private set => SetProperty(ref _pingResult, value);
    }

    /// <summary>初始化：枚举上网网卡、按偏好解析当前网卡并读取其 DNS。</summary>
    public async Task InitializeAsync()
    {
        try
        {
            RefreshAdapterOptions();
            await RefreshAdapterAsync();
        }
        catch (Exception ex)
        {
            _core.Log.Error($"初始化网络工具页失败：{ex.Message}", "网络工具");
            AdapterText = "网卡解析失败";
        }
        // hosts 与 SNI 状态分开兜底：任一查询失败都不该让整页加载变成崩溃
        try
        {
            await RefreshHostsAsync();
        }
        catch (Exception ex)
        {
            _core.Log.Error($"刷新 hosts 状态失败：{ex}", "网络工具");
        }

        try
        {
            await RefreshSniFixAsync();
        }
        catch (Exception ex)
        {
            _core.Log.Error($"刷新 SNI 修复状态失败：{ex}", "网络工具");
        }
    }

    /// <summary>重新枚举网卡并刷新下拉项；偏好网卡不在线时也保留它，避免界面莫名跳回「自动」。</summary>
    public void RefreshAdapterOptions()
    {
        AdapterOptions.Clear();
        AdapterOptions.Add(new AdapterChoice(null, "自动选择（按默认路由）"));

        IReadOnlyList<AdapterInfo> adapters = _adapterSwitcher.ListAdapters();
        foreach (AdapterInfo adapter in adapters)
        {
            AdapterOptions.Add(new AdapterChoice(adapter.Name, adapter.Display));
        }

        string preferred = _adapterSwitcher.PreferredName;
        bool preferredPresent = adapters.Any(a => string.Equals(a.Name, preferred, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(preferred) && !preferredPresent)
        {
            AdapterOptions.Add(new AdapterChoice(preferred, $"{preferred}（未连接）"));
        }

        OnPropertyChanged(nameof(PreferredAdapterName));
    }

    /// <summary>
    /// 切换上网网卡：与托盘右键菜单走同一个服务——保存偏好后同步系统跃点
    /// （指定网卡时设为系统首选、选「自动选择」时恢复跃点快照），再按新网卡重读 DNS。
    /// </summary>
    public async Task SelectAdapterAsync(string? name)
    {
        AdapterSwitchResult result = await _switchService.SwitchAsync(name);

        // 成功与失败都写到「系统首选网卡」状态里，与托盘弹窗用的是同一句结论
        AdapterPriorityStatus = result.Message;
        OnPropertiesChanged(nameof(CanRestoreAdapterPriority));
        RaiseNetworkCommandsCanExecute();

        if (!result.Busy)
        {
            await RefreshAdapterAsync();
        }
    }

    /// <summary>按当前偏好解析网卡并刷新「当前网卡 / 当前 DNS」。</summary>
    private async Task RefreshAdapterAsync()
    {
        _adapter = await _adapterSwitcher.ResolveAsync();
        if (_adapter is null)
        {
            // 指定网卡不在线时不回退：宁可提示不可用，也不把 DNS 改到别的网卡上
            AdapterText = AdapterUnavailableText();
            CurrentDnsText = "—";
        }
        else
        {
            AdapterText = _adapter.Value.Display;
            await RefreshCurrentDnsAsync();
        }

        OnPropertiesChanged(nameof(CanMeasure), nameof(CanResetDns));

        // 按钮绑定的是 Command 而不是 IsEnabled：只发属性变更不会让 WinUI 重估 CanExecute，
        // 必须显式通知，否则解析到网卡后按钮仍停在首次绑定时的「不可用」。
        RaiseNetworkCommandsCanExecute();
    }

    /// <summary>
    /// 取这次 DNS 操作该用的网卡：只认「上网网卡」里选中的那张。
    /// <para>
    /// 缓存里的网卡可能已经拔掉/改名，这时重新解析一次；仍拿不到就返回 <c>null</c>，
    /// 由调用方提示不可用——绝不换成另一张网卡继续操作。
    /// </para>
    /// </summary>
    private async Task<AdapterInfo?> EnsureAdapterAsync()
    {
        if (_adapter is { } cached && IsAdapterOnline(cached))
        {
            return cached;
        }

        await RefreshAdapterAsync();
        return _adapter;
    }

    /// <summary>网卡是否仍然在线可用（判断按名称，索引会随插拔变化）。</summary>
    private bool IsAdapterOnline(AdapterInfo adapter)
        => _adapterSwitcher.ListAdapters()
            .Any(item => string.Equals(item.Name, adapter.Name, StringComparison.OrdinalIgnoreCase));

    /// <summary>指定网卡不可用时给用户看的说明。</summary>
    private string AdapterUnavailableText()
    {
        string preferred = _adapterSwitcher.PreferredName;
        return preferred.Length > 0
            ? $"指定的上网网卡「{preferred}」不存在或未连接，请在上方「上网网卡」里重新选择；DNS 测试与修改都不会改用其他网卡。"
            : "未解析到上网网卡，无法测试或修改 DNS。";
    }

    /// <summary>
    /// 测试全部候选 DNS 的解析延迟，并给出推荐组合。
    /// <para>探测包绑定「上网网卡」选中的那张网卡的地址发出，测到的是这张网卡的真实解析延迟。</para>
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanMeasure))]
    public async Task MeasureAsync()
    {
        try
        {
            AdapterInfo? adapter = await EnsureAdapterAsync();
            if (adapter is not { } target)
            {
                DnsStatus = AdapterUnavailableText();
                return;
            }

            IsMeasuring = true;
            DnsStatus = $"正在从「{target.Name}」（{target.IPv4Address}）测试 {DnsCandidates.Count * 2} 个 DNS 的解析延迟…";

            try
            {
                foreach (DnsCandidateEntry candidate in DnsCandidates)
                {
                    candidate.Reset();
                }

                var tasks = new List<Task>();
                foreach (DnsCandidateEntry candidate in DnsCandidates)
                {
                    tasks.Add(MeasureSlotAsync(candidate.Primary, target.IPv4Address));
                    tasks.Add(MeasureSlotAsync(candidate.Backup, target.IPv4Address));
                }

                await Task.WhenAll(tasks);

                DnsPair? recommended = BuildRecommendation();
                _recommended = recommended;

                DnsStatus = $"（经由「{target.Name}」）{BuildMeasureSummary(recommended)}";

                OnPropertyChanged(nameof(CanApply));
                RaiseNetworkCommandsCanExecute();
            }
            catch (Exception ex)
            {
                DnsStatus = $"测试失败：{ex.Message}";
                _core.Log.Error($"DNS 延迟测试失败：{ex.Message}", "DNS");
            }
            finally
            {
                IsMeasuring = false;
            }
        }
        catch (Exception ex)
        {
            // 原命令 onError 的日志：异常不能漏到界面线程
            _core.Log.Error($"测试 DNS 延迟时出错：{ex}", "网络");
        }
    }

    /// <summary>汇总本轮测试结果：可达数量、最快/最慢，以及推荐组合。</summary>
    private string BuildMeasureSummary(DnsPair? recommended)
    {
        List<DnsSlot> all = DnsCandidates
            .SelectMany(c => new[] { c.Primary, c.Backup })
            .ToList();

        List<DnsSlot> reachable = all.Where(s => s.Reachable).OrderBy(s => s.LatencyMs).ToList();

        if (reachable.Count == 0)
        {
            return $"已完成 {all.Count} 个 DNS 的测试，全部无应答。请检查网络连接后重试。";
        }

        string fastest = $"{reachable[0].Address}（{reachable[0].LatencyMs} ms）";
        string summary = reachable.Count == all.Count
            ? $"已完成 {all.Count} 个 DNS 测试，全部可达"
            : $"已完成 {all.Count} 个 DNS 测试，{reachable.Count} 个可达、{all.Count - reachable.Count} 个无应答";

        summary += $"；最快 {fastest}";

        if (reachable.Count > 1)
        {
            summary += $"，最慢 {reachable[^1].Address}（{reachable[^1].LatencyMs} ms）";
        }

        if (recommended is { } pair)
        {
            summary += $"。推荐首选 {pair.Primary}";
            if (!string.IsNullOrEmpty(pair.Backup))
            {
                summary += $"，备选 {pair.Backup}";
            }
        }

        return summary + "。";
    }

    /// <summary>把推荐的 DNS 应用到网卡。</summary>
    [RelayCommand(CanExecute = nameof(CanApply))]
    public async Task ApplyRecommendedAsync()
    {
        try
        {
            // 忙碌条原先包在命令的 execute 委托里；命令改由本方法生成后，包进方法体保持同样的界面效果。
            await UiOperationScope.RunWithBusyAsync(_ui.Busy, () => RunExclusiveAsync(ApplyRecommendedCoreAsync, message => DnsStatus = message));
        }
        catch (Exception ex)
        {
            _core.Log.Error($"应用推荐 DNS时出错：{ex}", "网络");
        }
    }

    private async Task ApplyRecommendedCoreAsync()
    {
        if (_recommended is not { } dns)
        {
            DnsStatus = "请先完成 DNS 延迟测试。";
            return;
        }

        AdapterInfo? adapter = await EnsureAdapterAsync();
        if (adapter is not { } target)
        {
            DnsStatus = AdapterUnavailableText();
            return;
        }

        // 应用清单为 requireAdministrator，直接写入即可
        bool ok = await _network.DnsService.ApplyAsync(target, dns);
        DnsStatus = ok ? $"已应用：{dns.AddressText}" : "应用失败，请查看日志了解详情。";
        await RefreshCurrentDnsAsync();
    }

    /// <summary>把 DNS 改回自动获取。</summary>
    [RelayCommand]
    public async Task SetAutomaticAsync()
    {
        try
        {
            // 同上：忙碌条原先在命令委托里，现在本方法就是命令的执行体。
            await UiOperationScope.RunWithBusyAsync(_ui.Busy, () => RunExclusiveAsync(SetAutomaticCoreAsync, message => DnsStatus = message));
        }
        catch (Exception ex)
        {
            _core.Log.Error($"恢复自动 DNS时出错：{ex}", "网络");
        }
    }

    private async Task SetAutomaticCoreAsync()
    {
        AdapterInfo? adapter = await EnsureAdapterAsync();
        if (adapter is not { } target)
        {
            DnsStatus = AdapterUnavailableText();
            return;
        }

        bool ok = await _network.DnsService.ResetToAutomaticAsync(target);
        DnsStatus = ok ? "已将 DNS 改为自动获取(DHCP)。" : "改为自动获取失败，请查看日志。";
        await RefreshCurrentDnsAsync();
    }

    // ---------------- 系统首选网卡（IPv4 接口跃点 + 默认路由跃点） ----------------

    // 不带确认对话框的程序化入口：命令 SetSystemPreferredCommand 在确认后才调用这里。
    /// <summary>
    /// 把当前上网网卡设为系统首选：该网卡 IPv4 接口跃点改为 10、默认路由跃点改为 0，
    /// 其余网卡的接口跃点与其默认路由跃点都改为 9000。
    /// <para>
    /// 只改接口跃点是不够的：这台机器的默认路由带着显式跃点（WLAN 0、以太网 2 25），
    /// 路由选择按路由自身跃点走，所以必须连默认路由一起改，选路才会真的翻到首选网卡。
    /// </para>
    /// <para>
    /// 应用清单为 requireAdministrator，进程始终以管理员身份运行，直接修改即可。
    /// </para>
    /// </summary>
    public Task SetSystemPreferredAsync()
        => RunExclusiveAsync(SetSystemPreferredCoreAsync, message => AdapterPriorityStatus = message);

    private async Task SetSystemPreferredCoreAsync()
    {
        // 以界面展示的「当前网卡」为准：偏好网卡可能未连接，解析不出就不能改
        if (!_adapter.HasValue)
        {
            AdapterPriorityStatus = "尚未解析到正在使用的网卡，无法设为系统首选。";
            return;
        }

        AdapterInfo adapter = _adapter.Value;

        AdapterPriorityStatus = "正在设置系统首选网卡…";

        AdapterPriorityRunResult result = await _priorityLauncher.ApplyAsync(adapter.Name, adapter.Display);
        AdapterPriorityStatus = result.Message;
        OnPropertiesChanged(nameof(CanRestoreAdapterPriority));
        RaiseNetworkCommandsCanExecute();
    }

    // 不带确认对话框的程序化入口：命令 RestoreAdapterPriorityCommand 在确认后才调用这里。
    /// <summary>按应用前快照恢复原跃点；没有快照时说明原因而不是静默返回。</summary>
    public Task RestoreAdapterPriorityAsync()
        => RunExclusiveAsync(RestoreAdapterPriorityCoreAsync, message => AdapterPriorityStatus = message);

    private async Task RestoreAdapterPriorityCoreAsync()
    {
        if (!_priorityLauncher.HasSnapshot)
        {
            AdapterPriorityStatus = "没有可恢复的跃点记录（接口跃点与默认路由跃点），系统当前按默认跃点选路。";
            OnPropertiesChanged(nameof(CanRestoreAdapterPriority));
            RaiseNetworkCommandsCanExecute();
            return;
        }

        AdapterPriorityStatus = "正在恢复系统自动跃点…";

        AdapterPriorityRunResult result = await _priorityLauncher.RestoreAsync();
        AdapterPriorityStatus = result.Message;
        OnPropertiesChanged(nameof(CanRestoreAdapterPriority));
        RaiseNetworkCommandsCanExecute();
    }

    /// <summary>命令可用性变了要主动通知：否则测完 DNS 或设置跃点后按钮仍不可点。</summary>
    private void RaiseNetworkCommandsCanExecute()
    {
        MeasureCommand.NotifyCanExecuteChanged();
        ApplyRecommendedCommand.NotifyCanExecuteChanged();
        SetSystemPreferredCommand.NotifyCanExecuteChanged();
        RestoreAdapterPriorityCommand.NotifyCanExecuteChanged();
        PingCommand.NotifyCanExecuteChanged();
    }

    private Action<Exception> LogCommandError(string operation)
        => ex => _core.Log.Error($"{operation}时出错：{ex}", "网络");

    /// <summary>手工命令的执行包装：把异常记进日志，避免 async void 把异常抛到界面线程。</summary>
    private async Task ExecuteLoggedAsync(Func<Task> action, Action<Exception> onError)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            onError(ex);
        }
    }

    private async Task SetSystemPreferredWithConfirmAsync()
    {
        bool confirmed = await _ui.Dialog.ConfirmAsync(
            "设为系统首选网卡",
            "将修改系统 IPv4 接口跃点：选定的上网网卡改为 10，其余已连接网卡改为 9000，"
            + "让系统优先从这张网卡上网。\n\n"
            + "这会改变系统选路（可能影响其它网卡上的网络），但不会禁用任何网卡。\n"
            + "之后可随时点「恢复系统自动跃点」还原。",
            "确定");

        if (!confirmed)
        {
            return;
        }

        await UiOperationScope.RunWithBusyAsync(_ui.Busy, SetSystemPreferredAsync);
    }

    private async Task RestoreAdapterPriorityWithConfirmAsync()
    {
        bool confirmed = await _ui.Dialog.ConfirmAsync(
            "恢复系统自动跃点",
            "将按上次应用前保存的快照，把各网卡的 IPv4 接口跃点恢复成原值，系统重新按默认跃点自动选路。\n\n"
            + "是否继续？",
            "确定");

        if (!confirmed)
        {
            return;
        }

        await UiOperationScope.RunWithBusyAsync(_ui.Busy, RestoreAdapterPriorityAsync);
    }

    /// <summary>从最近一次 hosts 备份还原（含确认）。</summary>
    [RelayCommand]
    public async Task RestoreHostsBackupAsync()
    {
        try
        {
            string? backup = DescribeLatestHostsBackup();
            if (backup is null)
            {
                // 状态文本先写：对话框不可用（窗口未就绪/已有对话框）时用户仍能看到原因
                HostsStatus = "没有可用的 hosts 备份：备份只在写入托管块且内容发生变化时自动生成。";
                await _ui.Dialog.ShowMessageAsync(
                    "没有可用的 hosts 备份",
                    "备份只在写入托管块且内容发生变化时自动生成；如果从未开启过「校内域名解析」，就没有可还原的内容。");
                return;
            }

            bool confirmed = await _ui.Dialog.ConfirmAsync(
                "从备份还原 hosts",
                $"将把 hosts 恢复为备份 {backup} 的内容。\n\n还原前会把当前 hosts 另存为备份，操作可撤销。确定继续吗？",
                "还原");

            if (!confirmed)
            {
                return;
            }

            await UiOperationScope.RunWithBusyAsync(_ui.Busy, async () => await RestoreLatestHostsBackupAsync());
        }
        catch (Exception ex)
        {
            _core.Log.Error($"还原 hosts 备份时出错：{ex}", "网络");
        }
    }

    /// <summary>互斥执行一次网络写入；已有操作在进行时只更新状态文本，不排队。</summary>
    private async Task RunExclusiveAsync(Func<Task> action, Action<string> setStatus)
    {
        if (Interlocked.Exchange(ref _networkWriteBusy, 1) == 1)
        {
            setStatus(NetworkWriteBusyText);
            return;
        }

        try
        {
            await action();
        }
        finally
        {
            Interlocked.Exchange(ref _networkWriteBusy, 0);
        }
    }

    /// <summary>带返回值的互斥执行版本。</summary>
    private async Task<T> RunExclusiveAsync<T>(Func<Task<T>> action, Func<T> busyResult, Action<string> setStatus)
    {
        if (Interlocked.Exchange(ref _networkWriteBusy, 1) == 1)
        {
            setStatus(NetworkWriteBusyText);
            return busyResult();
        }

        try
        {
            return await action();
        }
        finally
        {
            Interlocked.Exchange(ref _networkWriteBusy, 0);
        }
    }

    /// <summary>重新读取当前网卡的 DNS 状态并刷新界面。</summary>
    public async Task RefreshCurrentDnsAsync()
    {
        if (!_adapter.HasValue)
        {
            CurrentDnsText = "—";
            return;
        }

        DnsPair? current = await _network.DnsService.GetCurrentDnsAsync(_adapter.Value);
        CurrentDnsText = current?.ToString() ?? "未获取到 DNS";
    }

    // ---------------- hosts 域名解析 ----------------

    /// <summary>hosts 功能是否可用（配置可关闭）。</summary>
    public bool HostsFeatureEnabled => _core.Options.Hosts.Enabled;

    /// <summary>内置的域名映射规则，用于界面预览。</summary>
    public IReadOnlyList<HostsEntry> HostsEntries => _core.HostsFile.DefaultEntries;

    /// <summary>当前是否已写入托管块（用于开关的初始位置）。</summary>
    public bool HostsIsOn => _hostsState == HostsState.Applied;

    /// <summary>状态说明文本。</summary>
    public string HostsStateText => _hostsState switch
    {
        HostsState.Applied => "已注入校内域名解析",
        HostsState.Outdated => "规则内容已变更，需要重新注入",
        HostsState.Unknown => "无法读取 hosts 文件",
        _ => "未注入",
    };

    public string HostsStatus
    {
        get => _hostsStatus;
        private set => SetProperty(ref _hostsStatus, value);
    }

    /// <summary>读取 hosts 当前状态。</summary>
    [RelayCommand]
    public async Task RefreshHostsAsync()
    {
        if (!HostsFeatureEnabled)
        {
            return;
        }

        HostsStatusInfo info = await _core.HostsFile.GetStatusInfoAsync();
        _hostsState = info.State;
        _hostsAlreadyMapped = info.AlreadyMappedCount;

        OnPropertiesChanged(
            nameof(HostsIsOn),
            nameof(HostsStateText),
            nameof(HostsAlreadyMappedNotice),
            nameof(ShowHostsAlreadyMappedNotice));

        HostsStatus = BuildHostsStatus(info);
    }

    /// <summary>
    /// 提示：这些域名在 hosts 中已有手工映射。
    /// 用户手写条目位置在托管块之前，Windows 取第一个匹配，因此优先级更高；
    /// 此提示用于避免用户误以为开关没生效。
    /// </summary>
    public string HostsAlreadyMappedNotice
        => $"检测到 hosts 中已有 {_hostsAlreadyMapped} 条同名映射（你自己维护的条目）。它们位于托管块之前，优先级更高，因此本开关开启后不会有可见变化。";

    /// <summary>是否显示「已手工映射」提示。</summary>
    public bool ShowHostsAlreadyMappedNotice
        => _hostsState == HostsState.NotApplied
            && _hostsAlreadyMapped > 0
            && _hostsAlreadyMapped == HostsEntries.Count;

    private string BuildHostsStatus(HostsStatusInfo info) => info.State switch
    {
        HostsState.Applied => $"已注入 {HostsEntries.Count} 条校内域名解析规则。",
        HostsState.Outdated => "托管区块存在但内容与当前规则不一致，建议重新注入。",
        HostsState.Unknown => "无法读取 hosts 文件，请检查权限或文件是否存在。",
        _ when ShowHostsAlreadyMappedNotice =>
            $"hosts 中已存在全部 {info.AlreadyMappedCount} 条同名映射，无需再注入；若这些条目被删除，可再用本开关恢复。",
        _ => "未注入。开启后即使改用公共 DNS，校内站点仍可正常访问。",
    };

    /// <summary>注入或移除 hosts 规则。</summary>
    public Task SetHostsEnabledAsync(bool enable)
        => RunExclusiveAsync(() => SetHostsEnabledCoreAsync(enable), message => HostsStatus = message);

    private async Task SetHostsEnabledCoreAsync(bool enable)
    {
        if (!HostsFeatureEnabled)
        {
            return;
        }

        // 应用清单为 requireAdministrator，直接写入即可
        HostsApplyResult result = enable
            ? await _core.HostsFile.ApplyAsync()
            : await _core.HostsFile.RestoreAsync();

        // 先刷新状态再写结论：RefreshHostsAsync 会重写 HostsStatus，
        // 反过来会把刚写入失败的原因覆盖掉
        await RefreshHostsAsync();
        HostsStatus = result.Message;

        if (result.Success)
        {
            // 记录用户真实选择：回到校园网后环境守卫按它恢复，而不是沿用离开前的状态
            _ui.UiSettings.Current.CampusHostsPreferred = enable;
            _ui.UiSettings.Save();
        }
    }

    /// <summary>
    /// 开关 hosts 托管块：与真实状态一致时说明是 OneWay 回写触发，直接忽略。
    /// <para>界面回写真实状态会再次触发 Toggled，先比对再操作，避免把刚还原的内容又写回去。</para>
    /// </summary>
    public async Task ToggleHostsAsync(bool isOn)
    {
        if (isOn == HostsIsOn)
        {
            return;
        }

        _ui.Busy.SetBusy(true);
        try
        {
            await SetHostsEnabledAsync(isOn);
        }
        finally
        {
            _ui.Busy.SetBusy(false);
        }
    }

    /// <summary>最近一次 hosts 备份的说明（用于确认对话框）；没有备份时返回 null。</summary>
    public string? DescribeLatestHostsBackup()
    {
        IReadOnlyList<HostsBackupInfo> backups = _core.HostsFile.ListBackups();
        return backups.Count == 0
            ? null
            : $"{backups[0].CreatedAt:yyyy-MM-dd HH:mm:ss}（{backups[0].SizeBytes / 1024.0:F1} KB）";
    }

    /// <summary>
    /// 从最近一次 hosts 备份还原。
    /// <para>
    /// 备份只在写入托管块且内容发生变化时生成，因此「一键还原」等价于撤销最近一次注入；
    /// 还原前服务会把当前 hosts 另存为备份，操作本身也可撤销。
    /// </para>
    /// </summary>
    public Task<bool> RestoreLatestHostsBackupAsync()
        => RunExclusiveAsync(RestoreLatestHostsBackupCoreAsync, () => false, message => HostsStatus = message);

    private async Task<bool> RestoreLatestHostsBackupCoreAsync()
    {
        IReadOnlyList<HostsBackupInfo> backups = _core.HostsFile.ListBackups();
        if (backups.Count == 0)
        {
            HostsStatus = "没有可用的 hosts 备份：备份只在写入托管块且内容发生变化时自动生成。";
            return false;
        }

        HostsBackupInfo latest = backups[0];
        HostsApplyResult result = await _core.HostsFile.RestoreFromBackupAsync(latest.FilePath);

        // RefreshHostsAsync 会重写状态文本，先刷新再覆盖成带备份时间的结论
        await RefreshHostsAsync();
        HostsStatus = result.Success
            ? $"{result.Message}（备份时间 {latest.CreatedAt:yyyy-MM-dd HH:mm:ss}）"
            : $"还原失败：{result.Message}";
        return result.Success;
    }

    // ---------------- 页面命令：打开目录、测速页与刷新网卡 ----------------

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

    /// <summary>刷新网卡与 DNS：下拉选中项由页面监听 <see cref="PreferredAdapterName"/> 自行对齐。</summary>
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

    private async Task MeasureSlotAsync(DnsSlot slot, string sourceAddress)
    {
        try
        {
            // 用真实的 UDP DNS 查询计时：ICMP 会被多数公共 DNS 丢弃，不能作为可用性依据；
            // 绑定上网网卡自己的地址，保证测的是这张网卡而不是系统路由表挑的那张
            ProbeResult result = await _network.DnsLatencyProbe.MeasureAsync(slot.Address, 2000, sourceAddress);
            slot.Apply(result);
        }
        catch
        {
            slot.MarkUnreachable();
        }
    }

    /// <summary>在所有可达地址中取延迟最低者为首选、次低者为备选。</summary>
    private DnsPair? BuildRecommendation()
    {
        var reachable = DnsCandidates
            .SelectMany(candidate => new[] { candidate.Primary, candidate.Backup })
            .Where(slot => slot.Reachable)
            .OrderBy(slot => slot.LatencyMs)
            .ToList();

        if (reachable.Count == 0)
        {
            return null;
        }

        reachable[0].MarkAsChosen("首选");

        string backup = string.Empty;
        if (reachable.Count > 1)
        {
            reachable[1].MarkAsChosen("备选");
            backup = reachable[1].Address;
        }

        return new DnsPair(reachable[0].Address, backup);
    }
}
