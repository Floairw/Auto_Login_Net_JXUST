using AutoLoginNet.Configuration.Yaml;
using AutoLoginNet.Diagnostics;

namespace AutoLoginNet.Configuration;

/// <summary>配置热重载完成后的通知参数。</summary>
public sealed class ConfigReloadedEventArgs : EventArgs
{
    public ConfigReloadedEventArgs(AppOptions options, IReadOnlyList<string> changedFileNames)
    {
        Options = options;
        ChangedFileNames = changedFileNames;
    }

    /// <summary>重新读取后的完整配置。</summary>
    public AppOptions Options { get; }

    /// <summary>触发本次重载的文件名（不含目录）。</summary>
    public IReadOnlyList<string> ChangedFileNames { get; }
}

/// <summary>
/// 配置文件热重载：监听数据目录下的 YAML，文件变化后去抖、重新读取，再通过 Reloaded 通知调用方。
/// 只做「变化 → 重新读取」，不比较内容；程序自身保存后同样会触发文件通知，
/// 因此保存成功后要调用 <see cref="NotifySelfWrite"/> 记录写入后的内容快照，避免把自写误报成「配置被外部修改」。
/// </summary>
public sealed class ConfigHotReloadService : IDisposable
{
    /// <summary>默认去抖间隔：一次保存通常会产生多条文件通知。</summary>
    public static readonly TimeSpan DefaultDebounceInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>连续读取失败时每隔多少次记录一次错误日志，避免同一错误反复刷屏。</summary>
    private const int LoadFailureLogInterval = 10;

    private readonly string _directoryPath;
    private readonly HashSet<string> _fileNames;
    private readonly Func<AppOptions> _load;
    private readonly ILogService _log;
    private readonly TimeSpan _debounceInterval;
    private readonly object _gate = new();
    private readonly HashSet<string> _pendingFileNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>连续读取失败的次数；用于节流错误日志，读取成功后复位。</summary>
    private int _consecutiveLoadFailures;

    /// <summary>当前待处理批次是否由读取失败回补而来：该批次已判定为外部变化，重试时不再走自写抑制。</summary>
    private bool _retryPending;

    /// <summary>是否正在进行一次重载；同一时刻只允许一次，避免并发重入与事件乱序。</summary>
    private bool _reloading;

    private FileSystemWatcher? _watcher;
    private Timer? _timer;
    private bool _disposed;

    /// <summary>最近一次「程序自己保存配置」完成的时刻（TickCount64），用于限定自写快照的抑制窗口。</summary>
    private long _lastSelfWriteTicks;

    /// <summary>最近一次程序自写后各监听文件的内容快照（null 表示文件不存在）；未记录或快照不完整时为 null。</summary>
    private Dictionary<string, byte[]?>? _selfWriteSnapshot;

    /// <summary>监听配置服务所在目录里的全部配置文件。</summary>
    public ConfigHotReloadService(ISettingsService settings, ILogService log, TimeSpan? debounceInterval = null)
        : this(
            (settings ?? throw new ArgumentNullException(nameof(settings))).DirectoryPath,
            settings.FilePaths,
            settings.Load,
            log,
            debounceInterval)
    {
    }

    /// <summary>监听指定目录里的指定文件；重新读取由调用方提供的委托完成。</summary>
    public ConfigHotReloadService(
        string directoryPath,
        IEnumerable<string> fileNames,
        Func<AppOptions> load,
        ILogService log,
        TimeSpan? debounceInterval = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        ArgumentNullException.ThrowIfNull(fileNames);
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(log);

        _directoryPath = Path.GetFullPath(directoryPath);
        _fileNames = fileNames
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (_fileNames.Count == 0)
        {
            throw new ArgumentException("至少需要一个要监听的配置文件名", nameof(fileNames));
        }

        _load = load;
        _log = log;

        TimeSpan interval = debounceInterval ?? DefaultDebounceInterval;
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(debounceInterval), interval, "去抖间隔必须大于 0");
        }

        _debounceInterval = interval;
    }

    /// <summary>重新读取配置后触发；在后台线程上执行，处理代码不要做耗时操作。</summary>
    public event EventHandler<ConfigReloadedEventArgs>? Reloaded;

    /// <summary>开始监听。重复调用无副作用，启动失败时记录日志并保持停止状态。</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _watcher is not null)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(_directoryPath);

                var watcher = new FileSystemWatcher(_directoryPath)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                };
                watcher.Changed += OnFileChanged;
                watcher.Created += OnFileChanged;
                watcher.Deleted += OnFileChanged;
                watcher.Renamed += OnFileRenamed;
                watcher.Error += OnWatcherError;

                // 先登记再启用：启动过程中出错时由 StopCore 负责释放
                _watcher = watcher;
                _timer = new Timer(OnDebounceElapsed, null, Timeout.Infinite, Timeout.Infinite);
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex)
            {
                _log.Error($"配置热重载启动失败（{_directoryPath}）：{ex.Message}", "配置");
                StopCore();
            }
        }
    }

    /// <summary>停止监听。已排队但未触发的重载会被丢弃。</summary>
    public void Stop()
    {
        lock (_gate)
        {
            StopCore();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopCore();
        }
    }

    /// <summary>释放监听器与定时器；调用方需持有锁。</summary>
    private void StopCore()
    {
        FileSystemWatcher? watcher = _watcher;
        Timer? timer = _timer;
        _watcher = null;
        _timer = null;
        _pendingFileNames.Clear();
        _retryPending = false;
        _consecutiveLoadFailures = 0;
        _selfWriteSnapshot = null;
        Interlocked.Exchange(ref _lastSelfWriteTicks, 0);

        // 先停事件再释放，避免释放过程中仍有回调进来
        if (watcher is not null)
        {
            watcher.EnableRaisingEvents = false;
        }

        watcher?.Dispose();
        timer?.Dispose();
    }

    /// <summary>
    /// 声明「刚才是程序自己保存了配置」，记录各监听文件当前内容作为自写快照，用于抑制误报。
    /// <para>
    /// 必须在文件写入成功后调用：界面保存配置后必然触发监听，不记录快照的话，
    /// 用户每点一次保存都会看到「配置文件被外部修改」。
    /// </para>
    /// <para>
    /// 去抖到期时只有待处理文件的内容全部与快照一致且仍在抑制窗口内才视为自写并静默丢弃；
    /// 窗口内任意外部修改都会因内容不一致而照常触发重载。
    /// </para>
    /// </summary>
    public void NotifySelfWrite()
    {
        Dictionary<string, byte[]?>? snapshot = CaptureSelfWriteSnapshot();
        lock (_gate)
        {
            _selfWriteSnapshot = snapshot;
            Interlocked.Exchange(ref _lastSelfWriteTicks, Environment.TickCount64);
        }
    }

    /// <summary>是否处在自身写入后的抑制窗口内（两倍去抖间隔）。</summary>
    private bool IsWithinSelfWriteWindow()
    {
        long lastWrite = Interlocked.Read(ref _lastSelfWriteTicks);
        if (lastWrite == 0)
        {
            return false;
        }

        long window = (long)(_debounceInterval.TotalMilliseconds * 2);
        return Environment.TickCount64 - lastWrite <= window;
    }

    /// <summary>记录全部监听文件的当前内容；任一文件读取失败时返回 null，此时无法证明后续变化属于自写。</summary>
    private Dictionary<string, byte[]?>? CaptureSelfWriteSnapshot()
    {
        var snapshot = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        foreach (string fileName in _fileNames)
        {
            if (!TryReadContent(fileName, out byte[]? content))
            {
                return null;
            }

            snapshot[fileName] = content;
        }

        return snapshot;
    }

    /// <summary>读取监听文件的当前内容；文件不存在时内容为 null。以共享方式打开，避免与保存方短暂占用冲突。</summary>
    private bool TryReadContent(string fileName, out byte[]? content)
    {
        string path = Path.Combine(_directoryPath, fileName);
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            content = buffer.ToArray();
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            content = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            content = null;
            return false;
        }
    }

    /// <summary>
    /// 判断本次到期批次是否属于程序自写：必须在抑制窗口内，且待处理文件当前内容全部与自写后的快照一致。
    /// 任一文件内容不一致或无法读取比对时，都按真实外部变化处理。
    /// </summary>
    /// <param name="changedFiles">本次去抖到期时待处理的文件名。</param>
    private bool IsSelfWriteChange(IReadOnlyList<string> changedFiles)
    {
        if (!IsWithinSelfWriteWindow())
        {
            return false;
        }

        Dictionary<string, byte[]?>? snapshot = _selfWriteSnapshot;
        if (snapshot is null)
        {
            return false;
        }

        foreach (string fileName in changedFiles)
        {
            if (!snapshot.TryGetValue(fileName, out byte[]? expected)
                || !TryReadContent(fileName, out byte[]? current))
            {
                return false;
            }

            if (expected is null || current is null)
            {
                if (expected is not null || current is not null)
                {
                    return false;
                }

                continue;
            }

            if (!current.AsSpan().SequenceEqual(expected))
            {
                return false;
            }
        }

        return true;
    }

    private void OnWatcherError(object? sender, ErrorEventArgs e)
    {
        // 缓冲区溢出或目录暂时不可用后，监听器不会再报事件：必须重建，否则热重载静默失效
        _log.Error($"配置监听失效，尝试重建（{_directoryPath}）：{e.GetException().Message}", "配置");

        lock (_gate)
        {
            StopCore();
        }

        Start();
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        try
        {
            ScheduleReload(e.Name);
        }
        catch (Exception ex)
        {
            _log.Warn($"处理配置文件变更通知失败（{e.Name}）：{ex.Message}", "配置");
        }
    }

    private void OnFileRenamed(object sender, RenamedEventArgs e)
    {
        try
        {
            // 原子写是「临时文件改名为目标文件」：新旧名字任一命中都要重载
            ScheduleReload(IsWatched(e.Name) ? e.Name : e.OldName);
        }
        catch (Exception ex)
        {
            _log.Warn($"处理配置文件改名通知失败（{e.OldName} → {e.Name}）：{ex.Message}", "配置");
        }
    }

    /// <summary>把一次文件变化并入待处理的去抖窗口。</summary>
    private void ScheduleReload(string? fileName)
    {
        if (!IsWatched(fileName))
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed || _timer is null)
            {
                return;
            }

            _pendingFileNames.Add(fileName!);
            _timer.Change(_debounceInterval, Timeout.InfiniteTimeSpan);
        }
    }

    private bool IsWatched(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        string name = Path.GetFileName(fileName);
        return name.Length > 0 && _fileNames.Contains(name);
    }

    /// <summary>去抖到期：读取一次配置并通知订阅方；同一时刻只允许一次重载。</summary>
    private void OnDebounceElapsed(object? state)
    {
        string[] changedFiles;
        lock (_gate)
        {
            if (_disposed || _watcher is null)
            {
                return;
            }

            // 上一次读取还没结束：待处理集合原样保留，等它结束后补一次。
            // 读取慢于去抖间隔时定时器会再次触发，不拦住就会并发重入、事件乱序。
            if (_reloading)
            {
                return;
            }

            changedFiles = _pendingFileNames.ToArray();

            // 定时器可能属于已停止的那一轮监听：没有待处理文件就不读取、不通知
            if (changedFiles.Length == 0)
            {
                return;
            }

            _pendingFileNames.Clear();

            // 程序自己的保存不该提示用户「配置被外部修改」；窗口内真实外部修改按内容不一致识别。
            // 读取失败回补的重试批次已判定为外部变化，不再经过自写抑制。
            if (!_retryPending && IsSelfWriteChange(changedFiles))
            {
                return;
            }

            _reloading = true;
        }

        try
        {
            AppOptions options;
            try
            {
                options = _load();
            }
            catch (Exception ex)
            {
                // 异常不能从线程池回调里逃出去：那会终止进程，热重载从此彻底失效。
                // 回补这一批待处理文件，由 finally 按去抖间隔安排重试；读取期间新到的变化保留在集合里。
                string? failureLog = null;
                lock (_gate)
                {
                    _consecutiveLoadFailures++;
                    if (!_disposed && _watcher is not null)
                    {
                        _pendingFileNames.UnionWith(changedFiles);
                        _retryPending = true;
                    }

                    // 同一错误只记首次及每 LoadFailureLogInterval 次，避免持续失败时反复刷屏
                    if (_consecutiveLoadFailures == 1 || _consecutiveLoadFailures % LoadFailureLogInterval == 0)
                    {
                        failureLog = $"配置文件变化后重新读取失败（连续第 {_consecutiveLoadFailures} 次，将自动重试）：{ex.Message}";
                    }
                }

                if (failureLog is not null)
                {
                    _log.Error(failureLog, "配置");
                }

                return;
            }

            // 读取成功：复位失败计数与重试标记
            lock (_gate)
            {
                _consecutiveLoadFailures = 0;
                _retryPending = false;
            }

            // 读取期间可能已被 Dispose 或 Stop：不再通知，避免调用方释放后收到回调
            lock (_gate)
            {
                if (_disposed || _watcher is null)
                {
                    return;
                }
            }

            try
            {
                Reloaded?.Invoke(this, new ConfigReloadedEventArgs(options, changedFiles));
            }
            catch (Exception ex)
            {
                _log.Error($"配置重载通知处理失败：{ex.Message}", "配置");
            }
        }
        finally
        {
            lock (_gate)
            {
                _reloading = false;

                // 读取期间又有变化：补一次，保证一次变化只触发一次 Reloaded
                if (!_disposed && _watcher is not null && _pendingFileNames.Count > 0)
                {
                    _timer?.Change(_debounceInterval, Timeout.InfiniteTimeSpan);
                }
            }
        }
    }
}
