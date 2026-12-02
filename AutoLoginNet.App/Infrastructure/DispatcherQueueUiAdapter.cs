using AutoLoginNet.Presentation.Services;
using Microsoft.UI.Dispatching;

namespace AutoLoginNet.App.Infrastructure;

/// <summary>
/// 用主窗口的 DispatcherQueue 实现界面线程调度。
/// <para>
/// 队列用委托延迟获取：组合根构造时主窗口还不存在，直接抓引用会永远拿到 null。
/// </para>
/// </summary>
public sealed class DispatcherQueueUiAdapter : IUiDispatcher
{
    private readonly Func<DispatcherQueue?> _queueProvider;

    public DispatcherQueueUiAdapter(Func<DispatcherQueue?> queueProvider)
    {
        _queueProvider = queueProvider ?? throw new ArgumentNullException(nameof(queueProvider));
    }

    private DispatcherQueue? Queue => _queueProvider() ?? DispatcherQueue.GetForCurrentThread();

    public bool HasThreadAccess => Queue?.HasThreadAccess ?? false;

    public bool TryEnqueue(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        DispatcherQueue? queue = Queue;
        return queue is not null && queue.TryEnqueue(() => action());
    }
}
