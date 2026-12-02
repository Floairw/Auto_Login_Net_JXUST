namespace AutoLoginNet.Presentation.Services;

/// <summary>
/// 把更新调度到界面线程。视图模型只依赖这个抽象，因此可以脱离 WinUI 宿主被测试。
/// </summary>
public interface IUiDispatcher
{
    /// <summary>当前线程是否就是界面线程。</summary>
    bool HasThreadAccess { get; }

    /// <summary>把动作排队到界面线程；队列不可用（例如窗口尚未创建）时返回 false。</summary>
    bool TryEnqueue(Action action);
}
