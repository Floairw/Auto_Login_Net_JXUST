using AutoLoginNet.Configuration;
using AutoLoginNet.Configuration.Yaml;
using System.Diagnostics;

namespace AutoLoginNet.Tests;

[TestClass]
public sealed class ConfigHotReloadTests
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    /// <summary>观察「不该发生」的通知时的窗口：覆盖两倍去抖间隔并留出调度余量。</summary>
    private static readonly TimeSpan QuietWindow = Debounce + TimeSpan.FromMilliseconds(400);

    [TestMethod]
    public void NotifySelfWrite_SuppressesReloadForProgramOwnWrites()
    {
        // 界面保存配置后必然触发文件通知：不抑制就会提示用户「配置被外部修改」
        using var dir = new TempDirectory();
        var log = new RecordingLogService();
        var settings = new YamlSettingsService(dir.Path, log);
        using var hotReload = new ConfigHotReloadService(settings, log, Debounce);

        var recorder = new ReloadRecorder();
        hotReload.Reloaded += (_, e) => recorder.Record(e);

        hotReload.Start();
        File.WriteAllText(dir.File("auth.yaml"), "auth:\n  host: 10.3.3.3\n");
        hotReload.NotifySelfWrite();

        // 等待「一旦发生就会被看见」的通知：超时说明抑制窗口内确实没有重载
        Assert.IsTrue(
            NoReloadWithin(recorder, QuietWindow),
            "程序自身保存触发的变更加不应通知成外部修改");

        // 观察窗口已长于两倍去抖间隔，此时的外部修改必须照常通知
        using var signal = new ManualResetEventSlim(false);
        hotReload.Reloaded += (_, e) =>
        {
            recorder.Record(e);
            signal.Set();
        };

        File.WriteAllText(dir.File("auth.yaml"), "auth:\n  host: 10.4.4.4\n");

        Assert.IsTrue(signal.Wait(WaitTimeout), "抑制窗口过后的外部修改应重新触发通知");
    }

    [TestMethod]
    public void NotifySelfWrite_ExternalModificationWithinWindow_StillRaisesReloaded()
    {
        using var dir = new TempDirectory();
        var log = new RecordingLogService();
        var settings = new YamlSettingsService(dir.Path, log);
        using var hotReload = new ConfigHotReloadService(settings, log, Debounce);

        var recorder = new ReloadRecorder();
        using var signal = new ManualResetEventSlim(false);
        hotReload.Reloaded += (_, e) =>
        {
            recorder.Record(e);
            signal.Set();
        };

        string path = dir.File("auth.yaml");
        hotReload.Start();
        File.WriteAllText(path, "auth:\n  host: 10.3.3.3\n");
        hotReload.NotifySelfWrite();

        // 仍在两倍去抖间隔的自写抑制窗口内，但内容与自写快照不一致，属于真实外部修改
        File.WriteAllText(path, "auth:\n  host: 10.8.8.8\n");

        Assert.IsTrue(signal.Wait(WaitTimeout), "自写窗口内的外部修改仍应触发重载");
        Assert.AreEqual("10.8.8.8", recorder.Last.Options.Auth.Host);
    }

    [TestMethod]
    public void Start_WhenConfigFileChanges_RaisesReloadedWithNewValues()
    {
        using var dir = new TempDirectory();
        var log = new RecordingLogService();
        var settings = new YamlSettingsService(dir.Path, log);
        using var hotReload = new ConfigHotReloadService(settings, log, Debounce);

        var recorder = new ReloadRecorder();
        using var signal = new ManualResetEventSlim(false);
        hotReload.Reloaded += (_, e) =>
        {
            recorder.Record(e);
            signal.Set();
        };

        hotReload.Start();
        File.WriteAllText(dir.File("auth.yaml"), "auth:\n  host: 10.9.8.7\n");

        Assert.IsTrue(signal.Wait(WaitTimeout), "配置文件写入后应收到 Reloaded 事件");
        Assert.AreEqual("10.9.8.7", recorder.Last.Options.Auth.Host);
        Assert.IsTrue(
            recorder.Last.ChangedFileNames.Contains("auth.yaml", StringComparer.OrdinalIgnoreCase),
            $"事件应带上变化的文件名：{string.Join(",", recorder.Last.ChangedFileNames)}");
    }

    [TestMethod]
    public void Start_TwoWritesInQuickSuccession_RaisesReloadedOnce()
    {
        using var dir = new TempDirectory();
        var log = new RecordingLogService();
        var settings = new YamlSettingsService(dir.Path, log);
        using var hotReload = new ConfigHotReloadService(settings, log, Debounce);

        var recorder = new ReloadRecorder();
        using var first = new ManualResetEventSlim(false);
        hotReload.Reloaded += (_, e) =>
        {
            recorder.Record(e);
            first.Set();
        };

        hotReload.Start();
        File.WriteAllText(dir.File("auth.yaml"), "auth:\n  host: 10.1.1.1\n");
        Thread.Sleep(40); // 两次写入必须落在同一个去抖窗口内
        File.WriteAllText(dir.File("auth.yaml"), "auth:\n  host: 10.2.2.2\n");

        Assert.IsTrue(first.Wait(WaitTimeout), "连续写入后应收到 Reloaded 事件");

        // 第二次写入不能再触发一次重载：意外事件一旦出现会立即被抓住
        Assert.IsFalse(
            WaitUntil(() => recorder.Count > 1, QuietWindow),
            "去抖窗口内的连续写入只应触发一次重载");
        Assert.AreEqual(1, recorder.Count);
        Assert.AreEqual("10.2.2.2", recorder.Last.Options.Auth.Host);
    }

    [TestMethod]
    public void Dispose_StopsRaisingReloaded()
    {
        using var dir = new TempDirectory();
        var log = new RecordingLogService();
        var settings = new YamlSettingsService(dir.Path, log);
        using var hotReload = new ConfigHotReloadService(settings, log, Debounce);

        var recorder = new ReloadRecorder();
        using var signal = new ManualResetEventSlim(false);
        hotReload.Reloaded += (_, e) =>
        {
            recorder.Record(e);
            signal.Set();
        };

        hotReload.Start();
        File.WriteAllText(dir.File("auth.yaml"), "auth:\n  host: 10.1.1.1\n");
        Assert.IsTrue(signal.Wait(WaitTimeout), "首次写入应收到 Reloaded 事件");

        hotReload.Dispose();
        int baseline = recorder.Count;
        File.WriteAllText(dir.File("auth.yaml"), "auth:\n  host: 10.3.3.3\n");

        Assert.IsFalse(
            WaitUntil(() => recorder.Count > baseline, QuietWindow),
            "Dispose 后不应再触发重载");

        // 重复释放应无副作用
        hotReload.Dispose();
        hotReload.Stop();
    }

    [TestMethod]
    public void Stop_ThenStart_ResumesReloading()
    {
        using var dir = new TempDirectory();
        var log = new RecordingLogService();
        var settings = new YamlSettingsService(dir.Path, log);
        using var hotReload = new ConfigHotReloadService(settings, log, Debounce);

        var recorder = new ReloadRecorder();
        using var signal = new ManualResetEventSlim(false);
        hotReload.Reloaded += (_, e) =>
        {
            recorder.Record(e);
            signal.Set();
        };

        hotReload.Start();
        hotReload.Stop();

        File.WriteAllText(dir.File("auth.yaml"), "auth:\n  host: 10.1.1.1\n");
        Assert.IsTrue(NoReloadWithin(recorder, QuietWindow), "Stop 后不应触发重载");

        hotReload.Start();
        File.WriteAllText(dir.File("auth.yaml"), "auth:\n  host: 10.2.2.2\n");
        Assert.IsTrue(signal.Wait(WaitTimeout), "重新 Start 后应恢复监听");
        Assert.AreEqual("10.2.2.2", recorder.Last.Options.Auth.Host);
    }

    [TestMethod]
    public void Start_WhenUnrelatedFileChanges_DoesNotRaiseReloaded()
    {
        using var dir = new TempDirectory();
        var log = new RecordingLogService();
        var settings = new YamlSettingsService(dir.Path, log);
        using var hotReload = new ConfigHotReloadService(settings, log, Debounce);

        var recorder = new ReloadRecorder();
        hotReload.Reloaded += (_, e) => recorder.Record(e);

        hotReload.Start();
        File.WriteAllText(dir.File("notes.txt"), "无关文件");
        File.WriteAllText(dir.File("ui-settings.json"), "{}");

        Assert.IsTrue(NoReloadWithin(recorder, QuietWindow), "只有 6 个 YAML 配置文件变化才应触发重载");
    }

    [TestMethod]
    public void Reloaded_WhenHandlerThrows_LogsAndKeepsWatching()
    {
        using var dir = new TempDirectory();
        var log = new RecordingLogService();
        var settings = new YamlSettingsService(dir.Path, log);
        using var hotReload = new ConfigHotReloadService(settings, log, Debounce);

        int calls = 0;
        using var firstCall = new ManualResetEventSlim(false);
        using var secondCall = new ManualResetEventSlim(false);
        hotReload.Reloaded += (_, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                firstCall.Set();
                throw new InvalidOperationException("回调故意抛错");
            }

            secondCall.Set();
        };

        hotReload.Start();
        File.WriteAllText(dir.File("auth.yaml"), "auth:\n  host: 10.1.1.1\n");
        Assert.IsTrue(firstCall.Wait(WaitTimeout), "首次写入应收到 Reloaded 事件");

        Assert.IsTrue(
            WaitUntil(() => log.Contains("配置重载通知处理失败"), WaitTimeout),
            "回调抛出的异常应记入日志");

        File.WriteAllText(dir.File("auth.yaml"), "auth:\n  host: 10.2.2.2\n");
        Assert.IsTrue(secondCall.Wait(WaitTimeout), "一次回调失败不应影响后续重载");
    }

    [TestMethod]
    public void Start_WhenLoadThrows_LogsAndKeepsWatching()
    {
        using var dir = new TempDirectory();
        var log = new RecordingLogService();
        int attempts = 0;

        using var hotReload = new ConfigHotReloadService(
            dir.Path,
            new[] { "auth.yaml" },
            () =>
            {
                if (Interlocked.Increment(ref attempts) == 1)
                {
                    throw new IOException("模拟读取失败");
                }

                var options = new AppOptions();
                options.Auth.Host = "10.5.5.5";
                return options;
            },
            log,
            Debounce);

        using var recovered = new ManualResetEventSlim(false);
        hotReload.Reloaded += (_, e) =>
        {
            if (e.Options.Auth.Host == "10.5.5.5")
            {
                recovered.Set();
            }
        };

        hotReload.Start();
        File.WriteAllText(dir.File("auth.yaml"), "auth:\n  host: 10.1.1.1\n");

        Assert.IsTrue(
            WaitUntil(() => log.Contains("重新读取失败"), WaitTimeout),
            "读取异常应记入日志而不是被吞掉");
        Assert.IsTrue(Volatile.Read(ref attempts) >= 1);

        File.WriteAllText(dir.File("auth.yaml"), "auth:\n  host: 10.6.6.6\n");
        Assert.IsTrue(recovered.Wait(WaitTimeout), "读取失败后应继续监听后续变化");
    }

    [TestMethod]
    public void Start_WhenLoadFailsOnce_RetriesAutomaticallyWithoutNewChange()
    {
        using var dir = new TempDirectory();
        var log = new RecordingLogService();
        int attempts = 0;

        using var hotReload = new ConfigHotReloadService(
            dir.Path,
            new[] { "auth.yaml" },
            () =>
            {
                if (Interlocked.Increment(ref attempts) == 1)
                {
                    throw new IOException("模拟读取失败");
                }

                var options = new AppOptions();
                options.Auth.Host = "10.5.5.5";
                return options;
            },
            log,
            Debounce);

        using var recovered = new ManualResetEventSlim(false);
        hotReload.Reloaded += (_, e) =>
        {
            if (e.Options.Auth.Host == "10.5.5.5")
            {
                recovered.Set();
            }
        };

        hotReload.Start();
        File.WriteAllText(dir.File("auth.yaml"), "auth:\n  host: 10.1.1.1\n");

        // 失败后不再写文件：待处理批次应被回补，并在下一次去抖到期时自动重试成功
        Assert.IsTrue(recovered.Wait(WaitTimeout), "读取失败后应自动重试并成功通知，无需等待新的文件变化");
        Assert.IsTrue(Volatile.Read(ref attempts) >= 2, "失败后应至少再尝试读取一次");
        Assert.IsTrue(log.Contains("重新读取失败"), "首次读取失败应记入日志");
    }

    [TestMethod]
    public void Start_WhenLoadIsSlowerThanDebounce_DoesNotReenter()
    {
        // 读取慢于去抖间隔时定时器会再次触发：不拦住就会两次 Load 并发、Reloaded 乱序
        using var dir = new TempDirectory();
        var log = new RecordingLogService();
        int concurrent = 0;
        int maxConcurrent = 0;
        using var loadStarted = new ManualResetEventSlim(false);
        using var releaseLoad = new ManualResetEventSlim(false);

        using var hotReload = new ConfigHotReloadService(
            dir.Path,
            new[] { "auth.yaml" },
            () =>
            {
                int now = Interlocked.Increment(ref concurrent);
                int observed;
                while (now > (observed = Volatile.Read(ref maxConcurrent)))
                {
                    Interlocked.CompareExchange(ref maxConcurrent, now, observed);
                }

                // 第一次读取卡住：期间再改文件，让去抖定时器在「正在读取」时到期
                loadStarted.Set();
                releaseLoad.Wait(WaitTimeout);
                Interlocked.Decrement(ref concurrent);

                var options = new AppOptions();
                options.Auth.Host = "10.7.7.7";
                return options;
            },
            log,
            TimeSpan.FromMilliseconds(100));

        using var signal = new ManualResetEventSlim(false);
        hotReload.Reloaded += (_, _) => signal.Set();

        hotReload.Start();
        File.WriteAllText(dir.File("auth.yaml"), "auth:\n  host: 10.1.1.1\n");
        Assert.IsTrue(loadStarted.Wait(WaitTimeout), "写入后应开始一次读取");

        // 读取进行中再改一次：定时器会在读取期间到期，旧实现会在这里并发重入
        File.WriteAllText(dir.File("auth.yaml"), "auth:\n  host: 10.2.2.2\n");
        bool reentered = WaitUntil(() => Volatile.Read(ref maxConcurrent) > 1, QuietWindow);
        releaseLoad.Set();

        Assert.IsFalse(reentered, "同一时刻只允许一次读取");
        Assert.IsTrue(signal.Wait(WaitTimeout), "写入后应收到 Reloaded 事件");
        Assert.AreEqual(1, Volatile.Read(ref maxConcurrent));
    }

    /// <summary>在观察窗口内等待「不该出现」的通知；超时返回 true 表示确实没有发生。</summary>
    private static bool NoReloadWithin(ReloadRecorder recorder, TimeSpan duration)
        => !WaitUntil(() => recorder.Count > 0, duration);

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(20);
        }

        return condition();
    }

    /// <summary>线程安全的通知记录器。</summary>
    private sealed class ReloadRecorder
    {
        private readonly List<ConfigReloadedEventArgs> _events = new();

        public int Count
        {
            get
            {
                lock (_events)
                {
                    return _events.Count;
                }
            }
        }

        public ConfigReloadedEventArgs Last
        {
            get
            {
                lock (_events)
                {
                    return _events[^1];
                }
            }
        }

        public void Record(ConfigReloadedEventArgs e)
        {
            lock (_events)
            {
                _events.Add(e);
            }
        }
    }
}
