using System.Threading;

namespace AutoLoginNet.Presentation.ViewModels;

/// <summary>
/// 改系统网络设置的共享闸：DNS、跃点、hosts 与 SNI 操作共用同一把闸，
/// 避免两处同时改系统配置，界面上留下互相矛盾的结论。
/// </summary>
public sealed class NetworkWriteGate
{
    private const string BusyText = "上一次网络设置操作尚未完成，请稍候再试。";

    private int _busy;

    /// <summary>互斥执行一次网络写入；已有操作在进行时只更新状态文本，不排队。</summary>
    public async Task RunAsync(Func<Task> action, Action<string> setStatus)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
        {
            setStatus(BusyText);
            return;
        }

        try
        {
            await action();
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    /// <summary>带返回值的互斥执行版本。</summary>
    public async Task<T> RunAsync<T>(Func<Task<T>> action, Func<T> busyResult, Action<string> setStatus)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
        {
            setStatus(BusyText);
            return busyResult();
        }

        try
        {
            return await action();
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }
}
