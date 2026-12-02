using AutoLoginNet.Network;

namespace AutoLoginNet.Presentation.Services;

/// <summary>
/// 一次「系统首选网卡」操作的结果：网络工具页按钮与切换上网网卡服务共用同一种返回值。
/// </summary>
/// <param name="Success">操作是否成功。</param>
/// <param name="Message">给用户看的完整文案（成功或失败原因）。</param>
public sealed record AdapterPriorityRunResult(bool Success, string Message);

/// <summary>
/// 「系统首选网卡」操作的统一入口：网络工具页的按钮与 <see cref="AdapterSwitchService"/> 都走这里。
/// <para>
/// 应用清单声明了 <c>requireAdministrator</c>，进程始终以管理员身份运行，
/// 因此这里直接调用 <see cref="IAdapterPriorityService"/>，不再经过 UAC 子进程。
/// 保留这一层而不是让调用方各调服务，是为了让文案、日志与结果类型保持一致。
/// </para>
/// </summary>
public sealed class AdapterPriorityLauncher
{
    private readonly INetworkToolsServices _network;
    private readonly ICoreServices _core;

    public AdapterPriorityLauncher(INetworkToolsServices network, ICoreServices core)
    {
        _network = network ?? throw new ArgumentNullException(nameof(network));
        _core = core ?? throw new ArgumentNullException(nameof(core));
    }

    /// <summary>磁盘上是否有可恢复的跃点快照。</summary>
    public bool HasSnapshot => _network.AdapterPriority.HasSnapshot;

    /// <summary>跃点操作是否正在进行（1 表示进行中）。两个入口共用同一把闸。</summary>
    private static int _operationRunning;

    /// <summary>
    /// 尝试进入跃点操作。<see cref="AdapterSwitchService"/> 也用它：
    /// 网络页按钮与托盘切换改的是同一套系统跃点，不能并发。
    /// </summary>
    internal static bool TryEnterOperation() => Interlocked.Exchange(ref _operationRunning, 1) == 0;

    internal static void ExitOperation() => Interlocked.Exchange(ref _operationRunning, 0);

    /// <summary>把指定网卡设为系统首选（接口跃点 + 默认路由跃点）。</summary>
    public async Task<AdapterPriorityRunResult> ApplyAsync(string adapterName, string? adapterDisplay = null)
    {
        if (!TryEnterOperation())
        {
            return new AdapterPriorityRunResult(false, "上一次网卡设置操作尚未完成，请稍候再试。");
        }

        try
        {
            return await ApplyCoreAsync(adapterName, adapterDisplay);
        }
        finally
        {
            ExitOperation();
        }
    }

    /// <summary>不带闸的实现；调用方必须已经持有闸。</summary>
    internal async Task<AdapterPriorityRunResult> ApplyCoreAsync(string adapterName, string? adapterDisplay = null)
    {
        if (string.IsNullOrWhiteSpace(adapterName))
        {
            return new AdapterPriorityRunResult(false, "没有指定上网网卡，无法设为系统首选。");
        }

        AdapterPriorityOutcome outcome = await _network.AdapterPriority.ApplyPreferredAsync(adapterName);
        string message = Compose(outcome.Message, adapterDisplay);
        Log(AdapterPriorityPlanner.ApplyAction, adapterName, outcome.Success, message);
        return new AdapterPriorityRunResult(outcome.Success, message);
    }

    /// <summary>恢复到应用之前的系统跃点。</summary>
    public async Task<AdapterPriorityRunResult> RestoreAsync()
    {
        if (!TryEnterOperation())
        {
            return new AdapterPriorityRunResult(false, "上一次网卡设置操作尚未完成，请稍候再试。");
        }

        try
        {
            return await RestoreCoreAsync();
        }
        finally
        {
            ExitOperation();
        }
    }

    /// <summary>不带闸的实现；调用方必须已经持有闸。</summary>
    internal async Task<AdapterPriorityRunResult> RestoreCoreAsync()
    {
        AdapterPriorityOutcome outcome = await _network.AdapterPriority.RestoreAsync();
        Log(AdapterPriorityPlanner.RestoreAction, null, outcome.Success, outcome.Message);
        return new AdapterPriorityRunResult(outcome.Success, outcome.Message);
    }

    private static string Compose(string message, string? adapterDisplay)
    {
        return string.IsNullOrWhiteSpace(adapterDisplay) ? message : $"{message}（{adapterDisplay}）";
    }

    private void Log(string action, string? adapterName, bool success, string message)
    {
        string name = string.IsNullOrWhiteSpace(adapterName) ? "自动选择" : $"「{adapterName}」";
        string level = success ? "成功" : "失败";
        string text = $"系统首选网卡（{action}）{level}：{name}，{message}";
        if (success)
        {
            _core.Log.Info(text, "网络");
        }
        else
        {
            _core.Log.Warn(text, "网络");
        }
    }
}
