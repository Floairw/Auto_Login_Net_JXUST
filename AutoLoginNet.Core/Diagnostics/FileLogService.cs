using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace AutoLoginNet.Diagnostics;

/// <summary>
/// 文件日志实现：追加写入（不独占句柄，便于外部工具 tail）、按大小滚动、保留若干历史份数，
/// 并在内存中保留最近若干条供界面实时展示。
/// <para>
/// 写盘由单个后台消费者完成：<see cref="Log"/> 只做脱敏、写入内存队列、投递 Channel 后立即返回，
/// 调用线程（包括界面线程）不再等待磁盘 I/O。写入异常不影响主流程，只报告一次且不重试。
/// </para>
/// </summary>
public sealed partial class FileLogService : ILogService, IDisposable
{
    private const int MaxInMemoryEntries = 20000;

    /// <summary>
    /// 待写队列容量。有界而不是无界：磁盘长时间卡住时内存不会无限膨胀；
    /// 8192 条远高于正常日志速率，只有写盘完全停摆时才会出现丢弃。
    /// </summary>
    private const int QueueCapacity = 8192;

    /// <summary>单批最多写入的条数：限制单次占用的内存与持锁时间，队列更深时下一轮立即接着写。</summary>
    private const int BatchCapacity = 256;

    /// <summary>Flush 的默认等待上限。</summary>
    private static readonly TimeSpan DefaultFlushTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Dispose 等待消费者的上限：日志服务绝不能让进程退不出去。</summary>
    private static readonly TimeSpan DisposeFlushTimeout = TimeSpan.FromSeconds(3);

    /// <summary>换行符的 UTF-8 字节数，与写入时 StreamWriter 的 NewLine 保持一致。</summary>
    private static readonly int NewLineBytes = Encoding.UTF8.GetByteCount(Environment.NewLine);

    private readonly object _sync = new();

    /// <summary>串行化文件写入、滚动与删除；与内存队列的锁分开，界面线程读内存不受写盘阻塞。</summary>
    private readonly object _fileSync = new();

    /// <summary>保护待写计数，并作为 <see cref="Flush"/> 的等待对象；不参与文件 I/O。</summary>
    private readonly object _pendingSync = new();

    private readonly Queue<LogEntry> _recent = new();
    private long _maxBytes;
    private int _maxFiles;
    private int _inMemoryCapacity;
    private readonly Channel<LogEntry> _channel;
    private readonly Task _writerTask;

    /// <summary>已入队但尚未落盘的条数。</summary>
    private int _pending;

    /// <summary>释放标记（0 未释放 / 1 已释放）。</summary>
    private int _disposed;

    /// <summary>写盘异常是否已经报告过（只报告一次，不重试）。</summary>
    private int _writeFailureReported;

    /// <summary>队列不可用的提示是否已经输出过。</summary>
    private int _dropReported;

    /// <summary>是否记录 Debug 级别日志（开发者日志）；关闭时 <see cref="Log"/> 直接丢弃 Debug。</summary>
    private volatile bool _verbose;

    public FileLogService(string logFilePath, int maxFileSizeMb, int retainedFileCount, int inMemoryCapacity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logFilePath);

        LogFilePath = logFilePath;
        _maxBytes = Math.Max(1, maxFileSizeMb) * 1024L * 1024L;
        _maxFiles = Math.Clamp(retainedFileCount, 1, 50);
        _inMemoryCapacity = Math.Clamp(inMemoryCapacity, 100, MaxInMemoryEntries);

        // 有界队列 + 单消费者：内存由容量封顶，顺序由 FIFO 保证。
        // FullMode 用 Wait 而不是 DropOldest，是为了让 TryWrite 在满时明确返回 false，
        // 由 Log 自己决定丢弃并提示，而不是让通道悄悄丢掉更早的条目。
        _channel = Channel.CreateBounded<LogEntry>(new BoundedChannelOptions(QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,

            // 任意线程都可能调用 Log，这里不能声明单一写者
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });

        // 写盘线程与日志服务同生命周期；Dispose 会完成 Channel 并等待它写完剩余条目
        _writerTask = Task.Run(ConsumeAsync);
    }

    /// <summary>内存中保留的日志条数上限。</summary>
    public int InMemoryCapacity => Volatile.Read(ref _inMemoryCapacity);

    /// <summary>
    /// 配置加载或热重载后更新滚动大小、保留份数与内存容量。
    /// 写盘循环按新上限滚动；内存容量缩小时立即裁掉较旧条目。
    /// </summary>
    public void ApplyLimits(int maxFileSizeMb, int retainedFileCount, int inMemoryCapacity)
    {
        Volatile.Write(ref _maxBytes, Math.Max(1, maxFileSizeMb) * 1024L * 1024L);
        Volatile.Write(ref _maxFiles, Math.Clamp(retainedFileCount, 1, 50));
        int capacity = Math.Clamp(inMemoryCapacity, 100, MaxInMemoryEntries);
        Volatile.Write(ref _inMemoryCapacity, capacity);
        lock (_sync)
        {
            while (_recent.Count > capacity)
            {
                _recent.Dequeue();
            }
        }
    }

    /// <inheritdoc />
    public void SetVerbose(bool enabled) => _verbose = enabled;

    public string LogFilePath { get; }

    public event EventHandler<LogEntry>? EntryWritten;

    public void Log(LogLevel level, string message, string category = "应用")
    {
        // 开发者日志关闭时丢弃 Debug：普通用户的日志文件与内存缓冲不应混入调试细节
        if (level == LogLevel.Debug && !_verbose)
        {
            return;
        }

        LogEntry entry;
        try
        {
            string safeMessage = LogRedactor.Redact(message);
            string safeCategory = string.IsNullOrWhiteSpace(category) ? "应用" : category.Trim();
            entry = new LogEntry(DateTimeOffset.Now, level, safeCategory, safeMessage);

            lock (_sync)
            {
                _recent.Enqueue(entry);
                while (_recent.Count > InMemoryCapacity)
                {
                    _recent.Dequeue();
                }
            }
        }
        catch
        {
            // 日志失败不阻断主流程
            return;
        }

        // 只入队、不写盘：调用线程（可能是界面线程）不会为磁盘 I/O 等待
        Enqueue(entry);

        // 事件保持同步触发：日志页实时刷新依赖它，与写盘是否完成无关
        try
        {
            EntryWritten?.Invoke(this, entry);
        }
        catch
        {
            // 订阅者异常同样不影响主流程
        }
    }

    public IReadOnlyList<LogEntry> GetRecent()
    {
        lock (_sync)
        {
            return _recent.ToArray();
        }
    }

    public IReadOnlyList<LogEntry> ReadFromDisk(int maxLines = 500)
    {
        maxLines = Math.Clamp(maxLines, 1, 50000);
        try
        {
            if (!File.Exists(LogFilePath))
            {
                return Array.Empty<LogEntry>();
            }

            var lines = new LinkedList<string>();
            using var stream = new FileStream(
                LogFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                lines.AddLast(line);
                if (lines.Count > maxLines)
                {
                    lines.RemoveFirst();
                }
            }

            var entries = new List<LogEntry>(lines.Count);
            foreach (string line in lines)
            {
                if (TryParseLine(line, out var parsed))
                {
                    entries.Add(new LogEntry(parsed.Timestamp, parsed.Level, parsed.Category, parsed.Message));
                }
                else if (!string.IsNullOrWhiteSpace(line))
                {
                    entries.Add(new LogEntry(DateTimeOffset.MinValue, LogLevel.Info, "历史", line));
                }
            }

            return entries;
        }
        catch
        {
            return Array.Empty<LogEntry>();
        }
    }

    public void Clear()
    {
        try
        {
            // 先等后台队列排空：否则随后落盘的条目会把刚删掉的文件重新写出来
            Flush();

            lock (_sync)
            {
                _recent.Clear();
            }

            lock (_fileSync)
            {
                int maxFiles = Volatile.Read(ref _maxFiles);
                for (int i = 1; i <= maxFiles; i++)
                {
                    string rotated = $"{LogFilePath}.{i}";
                    if (File.Exists(rotated))
                    {
                        File.Delete(rotated);
                    }
                }
                if (File.Exists(LogFilePath))
                {
                    File.Delete(LogFilePath);
                }
            }
        }
        catch
        {
            // 忽略清理失败
        }
    }

    /// <summary>
    /// 等待已入队的日志全部落盘。
    /// <para>
    /// 供退出前同步、清空日志与测试断言使用。等待有上限：写盘跟不上时返回 false，
    /// 调用方可以继续，日志服务永远不能把界面或退出流程卡死。
    /// </para>
    /// </summary>
    /// <param name="timeout">最长等待时间；为 <c>null</c> 时使用默认上限。</param>
    /// <returns>队列在超时前排空返回 true，否则返回 false。</returns>
    public bool Flush(TimeSpan? timeout = null)
    {
        TimeSpan limit = timeout ?? DefaultFlushTimeout;
        long deadline = Environment.TickCount64 + (long)Math.Max(0, limit.TotalMilliseconds);

        lock (_pendingSync)
        {
            while (_pending > 0)
            {
                long remaining = deadline - Environment.TickCount64;
                if (remaining <= 0)
                {
                    return false;
                }

                // Wait 会释放 _pendingSync：等待期间入队与写盘都不受影响
                Monitor.Wait(_pendingSync, (int)Math.Min(remaining, int.MaxValue));
            }

            return true;
        }
    }

    /// <summary>
    /// 关闭日志服务：先完成 Channel，让消费者写完队列里剩下的条目，再有上限地等待它退出。
    /// <para>
    /// 等待有上限：磁盘卡住时进程也必须退得出去，此时残留条目直接丢弃。
    /// </para>
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        // 完成写入端：消费者读完剩余条目后 WaitToReadAsync 返回 false，循环自然结束
        _channel.Writer.TryComplete();

        try
        {
            _writerTask.Wait(DisposeFlushTimeout);
        }
        catch
        {
            // 消费者异常退出不能阻止释放
        }
    }

    /// <summary>
    /// 把条目投入写盘队列。调用方可能是界面线程，因此这里绝不阻塞：
    /// 队列满时丢弃新条目并提示一次，而不是等待磁盘腾出空间。
    /// </summary>
    private void Enqueue(LogEntry entry)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            // 已释放：不再接受新条目，避免与退出中的消费者争抢文件
            return;
        }

        lock (_pendingSync)
        {
            if (_channel.Writer.TryWrite(entry))
            {
                _pending++;
            }
            else if (Interlocked.Exchange(ref _dropReported, 1) == 0)
            {
                ReportDiagnostic("日志队列不可用（已满或已关闭），后续条目只保留在内存中");
            }
        }
    }

    /// <summary>
    /// 后台写盘循环：攒批取出（最多 <see cref="BatchCapacity"/> 条），一次打开文件写完整批。
    /// 只有构造时启动的单个 Task 执行它，因此落盘顺序与入队顺序一致。
    /// </summary>
    private async Task ConsumeAsync()
    {
        var batch = new List<LogEntry>(BatchCapacity);

        while (true)
        {
            bool hasEntries;
            try
            {
                hasEntries = await _channel.Reader.WaitToReadAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // 通道异常关闭等：消费者退出，主流程不受影响
                ReportWriteFailure(ex);
                return;
            }

            if (!hasEntries)
            {
                // 写入端已完成且队列排空（Dispose 的正常退出路径）
                return;
            }

            batch.Clear();
            while (batch.Count < BatchCapacity && _channel.Reader.TryRead(out LogEntry? entry))
            {
                // TryRead 返回 true 时条目一定非空，这里的判断只是让可空分析满意
                if (entry is null)
                {
                    continue;
                }

                batch.Add(entry);
            }

            if (batch.Count == 0)
            {
                continue;
            }

            try
            {
                // 与 Clear 互斥：避免一边删文件一边写，删完又被写回来
                lock (_fileSync)
                {
                    WriteBatch(batch);
                }
            }
            catch (Exception ex)
            {
                // 写盘失败不重试：这一批丢弃，但消费者要继续处理后面的条目
                ReportWriteFailure(ex);
            }

            CompleteBatch(batch.Count);
        }
    }

    /// <summary>一批写完后更新待写计数，并唤醒等待中的 <see cref="Flush"/>。</summary>
    private void CompleteBatch(int count)
    {
        lock (_pendingSync)
        {
            _pending = Math.Max(0, _pending - count);
            if (_pending == 0)
            {
                Monitor.PulseAll(_pendingSync);
            }
        }
    }

    /// <summary>
    /// 写一整批日志；调用方必须持有 <see cref="_fileSync"/>。
    /// <para>
    /// 一批只打开一次文件，把系统调用按批摊销；滚动仍逐条判断，
    /// 保证单个文件不会因为一次批量写入越过大小上限。
    /// </para>
    /// </summary>
    private void WriteBatch(List<LogEntry> batch)
    {
        string? directory = Path.GetDirectoryName(LogFilePath);
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // 批开始时只做一次 stat，之后按写入字节数累加，避免每条日志都查询文件长度
        long length = File.Exists(LogFilePath) ? new FileInfo(LogFilePath).Length : 0;

        StreamWriter? writer = null;
        try
        {
            foreach (LogEntry entry in batch)
            {
                string line = entry.ToDisplayString();
                int lineBytes = NewLineBytes + Encoding.UTF8.GetByteCount(line);

                if (length >= Volatile.Read(ref _maxBytes))
                {
                    writer?.Dispose();
                    writer = null;

                    RollIfNeeded();
                    length = File.Exists(LogFilePath) ? new FileInfo(LogFilePath).Length : 0;
                }

                writer ??= OpenWriter();
                writer.WriteLine(line);
                length += lineBytes;
            }
        }
        finally
        {
            // 关闭即刷新：批内字节在这里真正写入文件，外部工具马上可以 tail 到
            writer?.Dispose();
        }
    }

    /// <summary>
    /// 以追加方式打开日志文件。
    /// 共享读写与删除：外部工具可以边写边 tail，滚动改名也不会被自己的句柄挡住。
    /// </summary>
    private StreamWriter OpenWriter()
    {
        var stream = new FileStream(
            LogFilePath,
            FileMode.Append,
            FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 16 * 1024,
            FileOptions.SequentialScan);

        // 与旧实现 File.AppendAllText(..., Encoding.UTF8) 一致：空文件写 BOM，已有内容直接追加
        return new StreamWriter(stream, Encoding.UTF8);
    }

    /// <summary>
    /// 写盘异常只报告一次：日志系统不能把写盘失败刷成第二轮日志风暴，也不做无限重试。
    /// </summary>
    private void ReportWriteFailure(Exception exception)
    {
        if (Interlocked.Exchange(ref _writeFailureReported, 1) == 0)
        {
            ReportDiagnostic($"日志写入失败，该批条目可能丢失：{exception.Message}");
        }
    }

    /// <summary>诊断输出同时走 Debug 窗口与 stderr；输出本身失败也不能影响主流程。</summary>
    private static void ReportDiagnostic(string message)
    {
        try
        {
            Debug.WriteLine($"[FileLogService] {message}");
            Console.Error.WriteLine($"[FileLogService] {message}");
        }
        catch
        {
            // 诊断输出失败时无计可施，只能放弃
        }
    }

    /// <summary>按大小滚动；调用方必须持有 <see cref="_fileSync"/>。</summary>
    private void RollIfNeeded()
    {
        if (!File.Exists(LogFilePath) || new FileInfo(LogFilePath).Length < Volatile.Read(ref _maxBytes))
        {
            return;
        }

        int maxFiles = Volatile.Read(ref _maxFiles);
        string oldest = $"{LogFilePath}.{maxFiles}";
        if (File.Exists(oldest))
        {
            File.Delete(oldest);
        }

        for (int i = maxFiles - 1; i >= 1; i--)
        {
            string source = $"{LogFilePath}.{i}";
            if (File.Exists(source))
            {
                File.Move(source, $"{LogFilePath}.{i + 1}", overwrite: true);
            }
        }

        File.Move(LogFilePath, $"{LogFilePath}.1", overwrite: true);
    }

    private static bool TryParseLine(string line, out ParsedLine parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        var match = LineRegex().Match(line);
        if (!match.Success)
        {
            return false;
        }

        if (!DateTimeOffset.TryParseExact(
                match.Groups["ts"].Value,
                "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal,
                out var timestamp))
        {
            return false;
        }

        LogLevel level = Enum.TryParse<LogLevel>(match.Groups["level"].Value, ignoreCase: true, out var parsedLevel)
            ? parsedLevel
            : LogLevel.Info;

        parsed = new ParsedLine(
            timestamp,
            level,
            match.Groups["cat"].Value,
            match.Groups["msg"].Value);
        return true;
    }

    [GeneratedRegex(
        @"^(?<ts>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}) \[(?<level>\w+)\] \((?<cat>[^)]*)\) (?<msg>.*)$",
        RegexOptions.CultureInvariant)]
    private static partial Regex LineRegex();

    private readonly record struct ParsedLine(DateTimeOffset Timestamp, LogLevel Level, string Category, string Message);
}
