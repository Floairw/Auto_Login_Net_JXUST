namespace AutoLoginNet.App.UiSupport;

/// <summary>
/// 异步事件处理器的统一兜底。
/// <para>
/// 事件处理器只能是 <c>async void</c>，漏出的异常不经过任何调用方（外层 try/catch 也接不住），
/// 会直接变成未处理异常结束进程。异步体因此一律交给这里：异常只写日志，界面操作失败不连累进程。
/// </para>
/// </summary>
internal static class AsyncEventHandler
{
    /// <summary>启动一次异步操作并观察它；调用方不再需要自己 try/catch。</summary>
    /// <param name="operation">操作名，写进失败日志（例如「刷新网卡列表时出错」）。</param>
    /// <param name="category">日志分类。</param>
    public static void Fire(string operation, string category, Func<Task> body)
        => _ = RunAsync(operation, category, body);

    private static async Task RunAsync(string operation, string category, Func<Task> body)
    {
        try
        {
            await body();
        }
        catch (Exception ex)
        {
            try
            {
                App.Services?.Log.Error($"{operation}：{ex}", category);
            }
            catch
            {
                // 启动早期日志服务可能还没就绪
            }
        }
    }
}
