using AutoLoginNet.Presentation.Services;

namespace AutoLoginNet.Presentation.Mvvm;

/// <summary>
/// 视图模型的公用执行原语：全局忙碌条与互斥闸。
/// <para>
/// 忙碌条包装原本分别写在 NetworkToolsViewModel.RunWithBusyAsync 与 SettingsViewModel.RunWithBusy 里，
/// 每多一个页面就要再复制一份；抽到这里的目的是让下一批视图模型直接复用，不再出现第三份复制。
/// </para>
/// <para>
/// 这两个原语都不吞异常：动作内的异常照常向上抛，由调用方的命令（例如 AsyncRelayCommand 的错误处理委托）
/// 统一记日志；这里只保证 finally 里的清理一定执行。
/// </para>
/// </summary>
public static class UiOperationScope
{
    /// <summary>带全局忙碌条地执行一次异步操作：进入时点亮，正常结束或抛异常都熄灭。</summary>
    public static async Task RunWithBusyAsync(IBusyIndicator busy, Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(busy);
        ArgumentNullException.ThrowIfNull(action);

        busy.SetBusy(true);
        try
        {
            await action();
        }
        finally
        {
            busy.SetBusy(false);
        }
    }

    /// <summary>带全局忙碌条地执行一次同步操作，语义与异步版一致。</summary>
    public static void RunWithBusy(IBusyIndicator busy, Action action)
    {
        ArgumentNullException.ThrowIfNull(busy);
        ArgumentNullException.ThrowIfNull(action);

        busy.SetBusy(true);
        try
        {
            action();
        }
        finally
        {
            busy.SetBusy(false);
        }
    }

    /// <summary>
    /// 在互斥闸上排队执行一次异步操作并返回结果：同一时刻只有一个操作能进入。
    /// <para>
    /// 这里刻意不写 ConfigureAwait(false)：调用方多是视图模型，动作里会改可观察属性，
    /// 续体必须回到原来的同步上下文（UI 线程），否则属性通知会跨线程。
    /// </para>
    /// </summary>
    public static async Task<T> RunExclusiveAsync<T>(SemaphoreSlim gate, Func<Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(action);

        await gate.WaitAsync();
        try
        {
            return await action();
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>在互斥闸上排队执行一次异步操作（无返回值版本）。</summary>
    public static async Task RunExclusiveAsync(SemaphoreSlim gate, Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(action);

        await gate.WaitAsync();
        try
        {
            await action();
        }
        finally
        {
            gate.Release();
        }
    }
}
