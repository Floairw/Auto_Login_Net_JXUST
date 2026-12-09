using AutoLoginNet.Hosts;

using CommunityToolkit.Mvvm.Input;

using AutoLoginNet.Presentation.Services;

// 项目基类与 CommunityToolkit 的 ObservableObject 同名：显式指向项目基类，避免二义性。
using ObservableObject = AutoLoginNet.Presentation.Mvvm.ObservableObject;
// 全局忙碌条包装统一走 UiOperationScope，避免每个视图模型再抄一份 try/finally。
using UiOperationScope = AutoLoginNet.Presentation.Mvvm.UiOperationScope;

namespace AutoLoginNet.Presentation.ViewModels;

/// <summary>
/// 网络工具页的「校内域名解析」部分：hosts 托管块的读取、注入/移除与备份还原。
/// <para>
/// 从 NetworkToolsViewModel 拆出，成员名与原视图模型保持一致，页面只需改绑定前缀。
/// hosts 写入统一走 NetworkWriteGate 这把共享闸，与 DNS、跃点、SNI 操作互斥执行。
/// </para>
/// </summary>
public sealed partial class HostsToolsViewModel : ObservableObject
{
    private readonly ICoreServices _core;
    private readonly IUiServices _ui;

    /// <summary>改系统网络设置的共享闸：hosts 写入与其它网络工具共用同一把，已有操作时只更新状态文本。</summary>
    private readonly NetworkWriteGate _gate;

    private HostsState _hostsState = HostsState.Unknown;
    private int _hostsAlreadyMapped;
    private string _hostsStatus = "正在读取 hosts 状态…";

    public HostsToolsViewModel(ICoreServices core, IUiServices ui, NetworkWriteGate gate)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    }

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
        => _gate.RunAsync(() => SetHostsEnabledCoreAsync(enable), message => HostsStatus = message);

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

    /// <summary>
    /// 从最近一次 hosts 备份还原。
    /// <para>
    /// 备份只在写入托管块且内容发生变化时生成，因此「一键还原」等价于撤销最近一次注入；
    /// 还原前服务会把当前 hosts 另存为备份，操作本身也可撤销。
    /// </para>
    /// </summary>
    public Task<bool> RestoreLatestHostsBackupAsync()
        => _gate.RunAsync(RestoreLatestHostsBackupCoreAsync, () => false, message => HostsStatus = message);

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
}
