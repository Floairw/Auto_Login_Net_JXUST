namespace AutoLoginNet.Presentation.ViewModels;

/// <summary>
/// 改系统网络设置的共享闸：DNS、跃点、hosts、SNI 与网卡切换共用同一把闸，
/// 避免两处同时改系统配置，界面上留下互相矛盾的结论。
/// <para>
/// 后到的操作按调用顺序排队执行，不再静默丢弃；上一个操作失败也不会吞掉队列中的下一次操作。
/// </para>
/// </summary>
public sealed class NetworkWriteGate
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    /// <summary>进程内共享实例：网络工具页、托盘网卡切换与校园网守卫都写同一套系统配置。</summary>
    public static NetworkWriteGate Shared { get; } = new();

    /// <summary>排队执行一次网络写入。</summary>
    /// <param name="action">要执行的写入动作。</param>
    /// <param name="setStatus">保留给调用方的状态回调；排队时不再用它覆盖操作结果。</param>
    public async Task RunAsync(Func<Task> action, Action<string> setStatus)
    {
        ArgumentNullException.ThrowIfNull(action);
        await _semaphore.WaitAsync().ConfigureAwait(false);
        try
        {
            await action().ConfigureAwait(false);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    /// <summary>排队执行带返回值的网络写入。</summary>
    /// <param name="action">要执行的写入动作。</param>
    /// <param name="busyResult">保留给调用方的忙时返回值；现在总是等前一项完成后返回实际结果。</param>
    /// <param name="setStatus">保留给调用方的状态回调。</param>
    public async Task<T> RunAsync<T>(Func<Task<T>> action, Func<T> busyResult, Action<string> setStatus)
    {
        ArgumentNullException.ThrowIfNull(action);
        await _semaphore.WaitAsync().ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            _semaphore.Release();
        }
    }
}
