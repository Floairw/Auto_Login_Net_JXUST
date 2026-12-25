using AutoLoginNet.Network;
using AutoLoginNet.Presentation.ViewModels;

namespace AutoLoginNet.Presentation.Services;

/// <summary>一次「切换上网网卡」的结果：网络工具页与托盘右键菜单共用的统一返回值。</summary>
/// <param name="Success">是否成功；选「自动选择」但没有跃点快照也算成功，只是不修改系统跃点。</param>
/// <param name="Message">给用户看的完整文案（成功或失败原因）。</param>
/// <param name="Busy">是否因上一次切换尚未完成而直接跳过；调用方不应把它当失败提示。</param>
public sealed record AdapterSwitchResult(bool Success, string Message, bool Busy = false)
{
    /// <summary>「上一次切换尚未完成」时返回的跳过结果。</summary>
    public static AdapterSwitchResult AlreadyRunning { get; } =
        new(false, "上一次切换上网网卡尚未完成，请稍候再试。", true);
}

/// <summary>
/// 「切换上网网卡」的唯一入口：网络工具页的「上网网卡」下拉框与托盘右键菜单都只调这里。
/// <para>
/// 一次完整切换包含三步：先保存偏好，再按目标同步系统跃点——指定网卡时设为系统首选，
/// 选「自动选择」时若有快照就恢复原跃点；最后把结论收敛成一句给用户看的话。
/// </para>
/// <para>
/// 偏好与跃点必须一起做：只存偏好会让认证按新网卡走、系统选路却还停在旧网卡上，
/// 这正是之前网络页与托盘行为分叉的根源（网络页切回「自动选择」不会恢复快照）。
/// </para>
/// <para>
/// 切换闸是进程级静态的：两个入口各自持有服务实例，但改的是同一套系统跃点，
/// 必须共用一把闸，两处同时操作或连续点击都不会并发改系统设置。
/// </para>
/// </summary>
public sealed class AdapterSwitchService
{
    private readonly ICoreServices _core;
    private readonly AdapterSwitcher _adapterSwitcher;
    private readonly AdapterPriorityLauncher _priorityLauncher;
    private readonly NetworkWriteGate _writeGate;

    public AdapterSwitchService(ICoreServices core, INetworkToolsServices network, IUiServices ui, NetworkWriteGate? writeGate = null)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _adapterSwitcher = new AdapterSwitcher(core, network, ui);
        _priorityLauncher = new AdapterPriorityLauncher(network, core);
        _writeGate = writeGate ?? NetworkWriteGate.Shared;
    }

    /// <summary>当前偏好的网卡名称，空字符串表示自动选择（托盘菜单的勾选状态用）。</summary>
    public string PreferredName => _adapterSwitcher.PreferredName;

    /// <summary>当前可选的候选网卡（已连接、有 IPv4 地址）。</summary>
    public IReadOnlyList<AdapterInfo> ListAdapters() => _adapterSwitcher.ListAdapters();

    /// <summary>
    /// 切换到 <paramref name="name"/> 指定的网卡；<c>null</c> 或空表示「自动选择」。
    /// <para>
    /// 不向调用方抛异常：失败都收敛成 <see cref="AdapterSwitchResult"/>，
    /// 由网络页的状态文字或托盘的提示对话框展示。
    /// </para>
    /// </summary>
    public async Task<AdapterSwitchResult> SwitchAsync(string? name)
        => await _writeGate.RunAsync(
            () => SwitchCoreAsync(name),
            () => AdapterSwitchResult.AlreadyRunning,
            _ => { }).ConfigureAwait(false);

    private async Task<AdapterSwitchResult> SwitchCoreAsync(string? name)
    {
        if (!AdapterPriorityLauncher.TryEnterOperation())
        {
            return AdapterSwitchResult.AlreadyRunning;
        }

        try
        {
            string normalized = (name ?? string.Empty).Trim();

            // 先落偏好：即使系统跃点没改成功，认证解析也按用户刚选的网卡走
            _adapterSwitcher.Select(normalized);

            if (normalized.Length > 0)
            {
                AdapterPriorityRunResult applied = await _priorityLauncher.ApplyCoreAsync(normalized);
                return new AdapterSwitchResult(applied.Success, applied.Message);
            }

            if (!_priorityLauncher.HasSnapshot)
            {
                // 没改过跃点就没有可恢复的记录：偏好已经保存，切换本身是成功的
                return new AdapterSwitchResult(
                    true,
                    "已设为自动选择：没有可恢复的跃点记录，系统按默认跃点自动选路。");
            }

            AdapterPriorityRunResult restored = await _priorityLauncher.RestoreCoreAsync();
            return new AdapterSwitchResult(restored.Success, restored.Message);
        }
        catch (Exception ex)
        {
            _core.Log.Error($"切换上网网卡失败：{ex}", "网络");
            return new AdapterSwitchResult(false, $"切换上网网卡失败：{ex.Message}");
        }
        finally
        {
            AdapterPriorityLauncher.ExitOperation();
        }
    }
}
