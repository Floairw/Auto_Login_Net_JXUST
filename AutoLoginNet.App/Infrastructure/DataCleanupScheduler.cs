using AutoLoginNet.Diagnostics;

namespace AutoLoginNet.App.Infrastructure;

/// <summary>
/// 数据目录与备份目录清理的后台调度：启动先清一次，之后按固定间隔重复。
/// <para>
/// 安装目录 Backup 里的 hosts 备份与 Appdata 里的提权结果文件都是「用的时候生成、没人回收」，长期运行会越积越多；
/// 这里用一个无 UI 的后台循环定期回收，用户不必再手工删文件。
/// 任何异常都只写日志：清理属于维护动作，不能影响应用启动与登录。
/// </para>
/// </summary>
public sealed class DataCleanupScheduler : IDisposable
{
    /// <summary>两次清理之间的间隔：这两类文件增长很慢，一天一次足够。</summary>
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromHours(24);

    private readonly DataDirectoryCleaner _cleaner;
    private readonly ILogService _log;
    private readonly TimeSpan _interval;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly object _lifecycleSync = new();
    private Task? _loop;
    private bool _disposed;

    /// <summary>创建清理调度器，指定清理器、日志与清理间隔。</summary>
    /// <param name="cleaner">实际执行清理的对象。</param>
    /// <param name="log">日志（清理结果与失败原因都写这里）。</param>
    /// <param name="interval">清理间隔；测试可传更短的值，生产默认 24 小时。</param>
    public DataCleanupScheduler(DataDirectoryCleaner cleaner, ILogService log, TimeSpan? interval = null)
    {
        _cleaner = cleaner ?? throw new ArgumentNullException(nameof(cleaner));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _interval = interval ?? DefaultInterval;
    }

    /// <summary>启动后台循环（重复调用无副作用）。</summary>
    public void Start()
    {
        // 与 Dispose 互斥：释放之后不再启动新循环，否则新循环会握着一个已被释放的令牌源
        lock (_lifecycleSync)
        {
            if (_disposed)
            {
                return;
            }

            _loop ??= Task.Run(RunLoopAsync);
        }
    }

    private async Task RunLoopAsync()
    {
        // 一开始就取出令牌：之后 Dispose 只取消、等循环结束才释放，循环里不再碰可能已释放的字段
        CancellationToken token = _cancellation.Token;

        while (!token.IsCancellationRequested)
        {
            try
            {
                _cleaner.Run();
            }
            catch (Exception ex)
            {
                _log.Warn($"数据目录清理失败：{ex.Message}", "维护");
            }

            try
            {
                await Task.Delay(_interval, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? cancellation = null;
        Task? loop = null;
        lock (_lifecycleSync)
        {
            if (!_disposed)
            {
                _disposed = true;
                cancellation = _cancellation;
                loop = _loop;
            }
        }

        if (cancellation is null)
        {
            // 已释放过：直接返回，避免重复取消与重复释放
            return;
        }

        // 顺序很关键：先取消，等循环真正结束后再释放令牌源。
        // 旧实现取消后立刻 Dispose，循环下一轮访问 Token 会抛 ObjectDisposedException；
        // 那个异常落在没人观察的任务里，只表现为清理悄悄停掉、日志里什么都没有。
        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 令牌源已释放就不再取消
        }

        if (loop is null)
        {
            cancellation.Dispose();
            return;
        }

        _ = ObserveLoopAsync(loop, cancellation);
    }

    /// <summary>
    /// 观察后台循环，并在循环真正结束后释放令牌源。
    /// <para>
    /// 循环任务不观察时，异常只会落进 UnobservedTaskException 且丢失上下文；
    /// 令牌源若在循环结束前释放，循环里访问 Token 同样会抛 ObjectDisposedException。
    /// </para>
    /// </summary>
    private async Task ObserveLoopAsync(Task loop, CancellationTokenSource cancellation)
    {
        try
        {
            await loop.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 取消属于正常退出
        }
        catch (Exception ex)
        {
            _log.Warn($"数据目录清理后台循环异常退出：{ex.Message}", "维护");
        }
        finally
        {
            cancellation.Dispose();
        }
    }
}
