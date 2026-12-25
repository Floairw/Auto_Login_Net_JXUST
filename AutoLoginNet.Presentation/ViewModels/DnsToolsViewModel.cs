using System.Collections.ObjectModel;

using AutoLoginNet.Network;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using AutoLoginNet.Presentation.Services;

// 项目基类与 CommunityToolkit 的 ObservableObject 同名：显式指向项目基类，避免二义性。
using ObservableObject = AutoLoginNet.Presentation.Mvvm.ObservableObject;
// 全局忙碌条包装在 Mvvm/UiOperationScope：用别名引入，避免整包导入后与工具包同名类型冲突。
using UiOperationScope = AutoLoginNet.Presentation.Mvvm.UiOperationScope;

namespace AutoLoginNet.Presentation.ViewModels;

/// <summary>
/// DNS 工具视图模型：候选 DNS 延迟测量、推荐结果应用与恢复自动获取。
/// <para>
/// 从 <see cref="NetworkToolsViewModel"/> 拆出，根视图模型只保留组合与跨模块协调。
/// 这里不缓存网卡：当前网卡一律向 <see cref="AdapterToolsViewModel"/> 索取；
/// 也不写网卡状态与「系统首选网卡」提示，避免两块功能互相覆盖结论。
/// </para>
/// <para>
/// 改 DNS 属于系统网络写入：与跃点、网卡切换、hosts、SNI 共用 <see cref="NetworkWriteGate"/>，
/// 同一时刻只允许一处写入，后到的操作按调用顺序排队。
/// </para>
/// </summary>
public sealed partial class DnsToolsViewModel : ObservableObject
{
    private readonly ICoreServices _core;
    private readonly INetworkToolsServices _network;
    private readonly IUiServices _ui;

    /// <summary>当前网卡的唯一来源：只读使用，网卡的解析与刷新都由 AdapterToolsViewModel 负责。</summary>
    private readonly AdapterToolsViewModel _adapter;

    /// <summary>DNS 写入的互斥闸：替换原来主视图模型里的 _networkWriteBusy 计数。</summary>
    private readonly NetworkWriteGate _gate;

    private string _currentDnsText = "—";
    private string _dnsStatus = "点击「测试全部」，将自动选出延迟最低的首选与备选 DNS。";
    private DnsPair? _recommended;

    [ObservableProperty]
    private bool _isMeasuring;

    public DnsToolsViewModel(
        INetworkToolsServices network,
        ICoreServices core,
        IUiServices ui,
        AdapterToolsViewModel adapter,
        NetworkWriteGate gate)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _network = network ?? throw new ArgumentNullException(nameof(network));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));

        foreach (DnsProvider provider in _network.DnsService.Providers)
        {
            DnsCandidates.Add(new DnsCandidateEntry(provider));
        }
    }

    /// <summary>
    /// 按当前服务中的候选提供商刷新列表；配置重新加载后由网络页调用。
    /// 提供商未变化时保留既有测量结果，不重置界面。
    /// </summary>
    public void RefreshProviders()
    {
        IReadOnlyList<DnsProvider> providers = _network.DnsService.Providers;
        if (SameProviders(DnsCandidates, providers))
        {
            return;
        }

        DnsCandidates.Clear();
        foreach (DnsProvider provider in providers)
        {
            DnsCandidates.Add(new DnsCandidateEntry(provider));
        }

        _recommended = null;
        DnsStatus = "候选 DNS 已按最新配置刷新，请重新测试。";
        OnPropertiesChanged(nameof(CanApply));
        RaiseNetworkCommandsCanExecute();
    }

    private static bool SameProviders(IReadOnlyList<DnsCandidateEntry> entries, IReadOnlyList<DnsProvider> providers)
    {
        if (entries.Count != providers.Count)
        {
            return false;
        }

        for (int i = 0; i < entries.Count; i++)
        {
            DnsCandidateEntry entry = entries[i];
            DnsProvider provider = providers[i];
            if (!string.Equals(entry.Name, provider.Name, StringComparison.Ordinal)
                || !string.Equals(entry.Primary.Address, provider.Primary, StringComparison.Ordinal)
                || !string.Equals(entry.Backup.Address, provider.Backup, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>候选 DNS 列表：每项含首选与备选两个待测地址（界面直接绑定）。</summary>
    public ObservableCollection<DnsCandidateEntry> DnsCandidates { get; } = new();

    /// <summary>当前上网网卡生效的 DNS 文本。</summary>
    public string CurrentDnsText
    {
        get => _currentDnsText;
        private set => SetProperty(ref _currentDnsText, value);
    }

    /// <summary>DNS 测量与应用的状态说明。</summary>
    public string DnsStatus
    {
        get => _dnsStatus;
        private set => SetProperty(ref _dnsStatus, value);
    }

    /// <summary>当前上网网卡；不缓存，始终取 AdapterToolsViewModel 的最新解析结果。</summary>
    private AdapterInfo? CurrentAdapter => _adapter.CurrentAdapter;

    /// <summary>测量状态变化后刷新按钮可用性与相关属性。</summary>
    partial void OnIsMeasuringChanged(bool value)
    {
        OnPropertiesChanged(nameof(CanMeasure), nameof(CanApply), nameof(CanResetDns));
        RaiseNetworkCommandsCanExecute();
    }

    /// <summary>是否可以开始 DNS 延迟测试：必须先解析到上网网卡。</summary>
    public bool CanMeasure => CurrentAdapter.HasValue && !IsMeasuring;

    /// <summary>是否可以「改为自动获取」：同样只对当前上网网卡生效。</summary>
    public bool CanResetDns => CurrentAdapter.HasValue && !IsMeasuring;

    /// <summary>是否已选出可应用的推荐 DNS。</summary>
    public bool CanApply => _recommended.HasValue && !IsMeasuring;

    /// <summary>
    /// 网卡刷新或切换后由根视图模型调用：通知三个可用性属性，并让命令重新求值。
    /// <para>
    /// 按钮绑定的是 Command 而不是 IsEnabled，只发属性变更不会让 WinUI 重估 CanExecute，
    /// 必须显式 NotifyCanExecuteChanged，否则网卡解析完成后按钮仍停在首次绑定的「不可用」。
    /// </para>
    /// <para>
    /// 这里不同步读网络：当前 DNS 文本由根在网卡刷新后调用 <see cref="RefreshCurrentDnsAsync"/> 更新，
    /// 保持本方法同步、无异常路径，便于根在任何刷新时机调用。
    /// </para>
    /// </summary>
    public void OnAdapterChanged()
    {
        OnPropertiesChanged(nameof(CanMeasure), nameof(CanResetDns), nameof(CanApply));
        RaiseNetworkCommandsCanExecute();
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
            AdapterInfo? adapter = await _adapter.EnsureAdapterAsync();
            if (adapter is not { } target)
            {
                DnsStatus = _adapter.AdapterUnavailableText();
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

    /// <summary>把推荐的 DNS 应用到上网网卡。</summary>
    [RelayCommand(CanExecute = nameof(CanApply))]
    public async Task ApplyRecommendedAsync()
    {
        try
        {
            // 忙碌条原先包在命令的 execute 委托里；命令改由本方法生成后，包进方法体保持同样的界面效果。
            // 互斥闸换成共享的 NetworkWriteGate：与跃点、hosts、SNI 的写入互斥，而不是各自计数。
            await UiOperationScope.RunWithBusyAsync(_ui.Busy, () => _gate.RunAsync(ApplyRecommendedCoreAsync, message => DnsStatus = message));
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

        AdapterInfo? adapter = await _adapter.EnsureAdapterAsync();
        if (adapter is not { } target)
        {
            DnsStatus = _adapter.AdapterUnavailableText();
            return;
        }

        // 应用清单为 requireAdministrator，直接写入即可
        bool ok = await _network.DnsService.ApplyAsync(target, dns);
        DnsStatus = ok ? $"已应用：{dns.AddressText}" : "应用失败，请查看日志了解详情。";
        await RefreshCurrentDnsAsync();
    }

    /// <summary>把 DNS 改回自动获取。</summary>
    /// <remarks>
    /// 与原实现一致：命令本身不设 CanExecute（界面未绑定可用性），
    /// 网卡不可用时由核心流程写入状态文本说明原因，而不是让按钮变灰。
    /// </remarks>
    [RelayCommand]
    public async Task SetAutomaticAsync()
    {
        try
        {
            // 同上：忙碌条原先在命令委托里，现在本方法就是命令的执行体。
            await UiOperationScope.RunWithBusyAsync(_ui.Busy, () => _gate.RunAsync(SetAutomaticCoreAsync, message => DnsStatus = message));
        }
        catch (Exception ex)
        {
            _core.Log.Error($"恢复自动 DNS时出错：{ex}", "网络");
        }
    }

    private async Task SetAutomaticCoreAsync()
    {
        AdapterInfo? adapter = await _adapter.EnsureAdapterAsync();
        if (adapter is not { } target)
        {
            DnsStatus = _adapter.AdapterUnavailableText();
            return;
        }

        bool ok = await _network.DnsService.ResetToAutomaticAsync(target);
        DnsStatus = ok ? "已将 DNS 改为自动获取(DHCP)。" : "改为自动获取失败，请查看日志。";
        await RefreshCurrentDnsAsync();
    }

    /// <summary>重新读取当前网卡的 DNS 状态并刷新界面。</summary>
    public async Task RefreshCurrentDnsAsync()
    {
        if (CurrentAdapter is not { } adapter)
        {
            CurrentDnsText = "—";
            return;
        }

        DnsPair? current = await _network.DnsService.GetCurrentDnsAsync(adapter);
        CurrentDnsText = current?.ToString() ?? "未获取到 DNS";
    }

    /// <summary>单个地址的测量：用真实 UDP DNS 查询计时，失败即标记无应答，不影响其他地址。</summary>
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

    /// <summary>命令可用性变了要主动通知：否则测完 DNS 后按钮仍不可点。</summary>
    private void RaiseNetworkCommandsCanExecute()
    {
        MeasureCommand.NotifyCanExecuteChanged();
        ApplyRecommendedCommand.NotifyCanExecuteChanged();
    }
}
