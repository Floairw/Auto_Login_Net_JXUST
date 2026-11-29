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
    private Task? _loop;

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
        _loop ??= Task.Run(RunLoopAsync);
    }

    private async Task RunLoopAsync()
    {
        while (!_cancellation.IsCancellationRequested)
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
                await Task.Delay(_interval, _cancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public void Dispose()
    {
        _cancellation.Cancel();
        _cancellation.Dispose();
    }
}
