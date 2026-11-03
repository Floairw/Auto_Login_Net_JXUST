using System.Diagnostics;
using AutoLoginNet.Network;

namespace AutoLoginNet.App.Infrastructure;

/// <summary>
/// 一次「系统首选网卡」操作的结果：界面与托盘共用同一种返回值，便于统一提示。
/// </summary>
/// <param name="Success">操作是否成功（UAC 被取消、等待超时都算失败）。</param>
/// <param name="Message">给用户看的完整文案（成功或失败原因）。</param>
public sealed record AdapterPriorityRunResult(bool Success, string Message);

/// <summary>
/// 「系统首选网卡」操作的统一入口：网络工具页的按钮与托盘右键菜单都走这里。
/// <para>
/// 逻辑只有一条：进程本身已提权时直接调用 <see cref="IAdapterPriorityService"/>；
/// 否则以管理员身份重新启动本程序（内部子命令），通过结果文件取回执行结果。
/// 这样托盘与界面保证行为一致，不会出现「托盘只存偏好、界面才真的改系统」的分叉。
/// </para>
/// </summary>
public sealed class AdapterPriorityLauncher
{
    /// <summary>等待提权子进程写出结果文件的上限；超过即认为用户没完成 UAC 授权。</summary>
    private static readonly TimeSpan ElevationTimeout = TimeSpan.FromSeconds(45);

    private readonly AppServices _services;

    public AdapterPriorityLauncher(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    /// <summary>当前进程是否还需要提权才能改跃点。</summary>
    public static bool RequiresElevation => !ShellHelper.IsElevated();

    /// <summary>磁盘上是否有可恢复的跃点快照。</summary>
    public bool HasSnapshot => _services.AdapterPriority.HasSnapshot;

    /// <summary>把指定网卡设为系统首选（接口跃点 + 默认路由跃点）。</summary>
    public async Task<AdapterPriorityRunResult> ApplyAsync(string adapterName, string? adapterDisplay = null)
    {
        if (string.IsNullOrWhiteSpace(adapterName))
        {
            return new AdapterPriorityRunResult(false, "没有指定上网网卡，无法设为系统首选。");
        }

        if (RequiresElevation)
        {
            return await RunElevatedAsync(AdapterPriorityPlanner.ApplyAction, adapterName);
        }

        AdapterPriorityOutcome outcome = await _services.AdapterPriority.ApplyPreferredAsync(adapterName);
        string message = Compose(outcome.Message, adapterDisplay);
        Log(AdapterPriorityPlanner.ApplyAction, adapterName, outcome.Success, message);
        return new AdapterPriorityRunResult(outcome.Success, message);
    }

    /// <summary>恢复到应用之前的系统跃点。</summary>
    public async Task<AdapterPriorityRunResult> RestoreAsync()
    {
        if (RequiresElevation)
        {
            return await RunElevatedAsync(AdapterPriorityPlanner.RestoreAction, null);
        }

        AdapterPriorityOutcome outcome = await _services.AdapterPriority.RestoreAsync();
        Log(AdapterPriorityPlanner.RestoreAction, null, outcome.Success, outcome.Message);
        return new AdapterPriorityRunResult(outcome.Success, outcome.Message);
    }

    /// <summary>以管理员身份启动本程序的提权子命令，并取回结果文件。</summary>
    private async Task<AdapterPriorityRunResult> RunElevatedAsync(string action, string? adapterName)
    {
        string resultPath = AdapterPriorityResultFile.CreatePath();
        var arguments = new List<string>
        {
            ElevatedCommands.AdapterPriorityAction,
            action,
            AdapterPriorityResultFile.ResultPathArgument,
            resultPath,
        };

        if (!string.IsNullOrWhiteSpace(adapterName))
        {
            arguments.Add(ElevatedCommands.AdapterNameOption);
            arguments.Add(adapterName);
        }

        Process? process = ShellHelper.RunElevated(arguments.ToArray());
        if (process is null)
        {
            _services.Log.Warn($"系统首选网卡（{action}）：未能启动提权进程（UAC 被取消），系统跃点未改变", "网络");
            return new AdapterPriorityRunResult(false, "提权被取消，系统跃点没有改变。");
        }

        try
        {
            using var timeout = new CancellationTokenSource(ElevationTimeout);
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            _services.Log.Warn($"系统首选网卡（{action}）：等待提权进程超时，可能有 UAC 窗口未确认", "网络");
            return new AdapterPriorityRunResult(false, "已请求管理员授权，但长时间没有收到执行结果；请点「刷新网卡与 DNS」确认当前状态。");
        }

        AdapterPriorityOperationResult? result = AdapterPriorityOperationResult.ReadFrom(resultPath);
        try
        {
            File.Delete(resultPath);
        }
        catch
        {
            // 结果文件删不掉就留给数据目录清理，不影响本次操作
        }

        if (result is null)
        {
            _services.Log.Warn($"系统首选网卡（{action}）：提权进程结束但没有读到结果文件", "网络");
            return new AdapterPriorityRunResult(false, "已授权但没有收到执行结果；请点「刷新网卡与 DNS」确认当前状态。");
        }

        string message = Compose(result.Message, result.AdapterDisplay);
        Log(action, adapterName, result.Success, message);
        return new AdapterPriorityRunResult(result.Success, message);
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
            _services.Log.Info(text, "网络");
        }
        else
        {
            _services.Log.Warn(text, "网络");
        }
    }
}
