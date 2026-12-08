using AutoLoginNet.Diagnostics;
using AutoLoginNet.Presentation.ViewModels;

namespace AutoLoginNet.Tests;

/// <summary>
/// 日志页的数据流：刷新时合并磁盘与内存、过滤器重建、清空前的确认。
/// 全部使用内存替身，不读写真实日志文件。
/// </summary>
[TestClass]
public sealed class LogsViewModelTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 1, 1, 8, 0, 0, TimeSpan.FromHours(8));

    [TestMethod]
    public async Task RefreshAsync_MergesDiskAndMemoryLogsWithoutDuplicates()
    {
        // 只读内存会漏掉上次运行的历史，只读磁盘会漏掉尚未落盘的最新记录
        var log = new InMemoryLogService();
        var diskOnly = Entry("磁盘里的旧记录", LogLevel.Info, BaseTime);
        var shared = Entry("磁盘与内存都有", LogLevel.Warning, BaseTime.AddSeconds(1));
        var memoryOnly = Entry("尚未落盘的最新记录", LogLevel.Error, BaseTime.AddSeconds(2));

        log.DiskEntries = new[] { diskOnly, shared };
        log.Seed(shared, memoryOnly);

        var services = CreateServices(log);
        var viewModel = new LogsViewModel(services, services);

        await viewModel.RefreshAsync();

        CollectionAssert.AreEqual(
            new[] { diskOnly, shared, memoryOnly },
            viewModel.Entries.ToArray(),
            "刷新应以磁盘记录打底、再用内存补充，重复记录只保留一份");
        StringAssert.Contains(viewModel.StatusText, "共 3 条", "状态栏应反映合并后的总数");
    }

    [TestMethod]
    public void Filter_KeywordAndMinimumLevel_NarrowVisibleEntries()
    {
        var log = new InMemoryLogService();
        var services = CreateServices(log);
        var viewModel = new LogsViewModel(services, services);

        log.Write(LogLevel.Info, "登录成功", "登录");
        log.Write(LogLevel.Error, "登录失败：密码错误", "登录");
        log.Write(LogLevel.Warning, "网络抖动", "网络");

        Assert.AreEqual(3, viewModel.Entries.Count, "未过滤时应显示全部记录");

        // 关键字同时匹配正文与分类
        viewModel.Filter.Keyword = "登录";
        CollectionAssert.AreEqual(
            new[] { "登录成功", "登录失败：密码错误" },
            viewModel.Entries.Select(e => e.Message).ToArray());

        // 级别与关键字同时生效：Info 的「登录成功」应被排除
        viewModel.Filter.MinimumLevel = LogLevel.Warning;
        CollectionAssert.AreEqual(
            new[] { "登录失败：密码错误" },
            viewModel.Entries.Select(e => e.Message).ToArray(),
            "关键字过滤应叠加最低级别过滤");

        // 正文不含「网络」二字，但分类是「网络」，同样应命中
        viewModel.Filter.Keyword = "网络";
        viewModel.Filter.MinimumLevel = null;
        CollectionAssert.AreEqual(
            new[] { "网络抖动" },
            viewModel.Entries.Select(e => e.Message).ToArray(),
            "分类也应参与关键字匹配");
    }

    [TestMethod]
    public void Filter_WhenChanged_RebuildsVisibleEntries()
    {
        // 过滤条件变化必须重建整个可见集合，只追加新记录的方式无法撤下已不匹配的旧记录
        var log = new InMemoryLogService();
        var services = CreateServices(log);
        var viewModel = new LogsViewModel(services, services);

        log.Write(LogLevel.Info, "第一条", "甲");
        log.Write(LogLevel.Info, "第二条", "乙");
        Assert.AreEqual(2, viewModel.Entries.Count);

        viewModel.Filter.Keyword = "乙";

        Assert.AreEqual(1, viewModel.Entries.Count, "改过滤条件后不匹配的旧记录应被撤下");
        Assert.AreEqual("第二条", viewModel.Entries[0].Message);
        StringAssert.Contains(viewModel.StatusText, "显示 1 / 共 2 条");

        viewModel.Filter.Keyword = string.Empty;

        Assert.AreEqual(2, viewModel.Entries.Count, "清空关键字后应恢复全部记录");
        StringAssert.Contains(viewModel.StatusText, "显示 2 / 共 2 条");
    }

    [TestMethod]
    public async Task ClearAsync_WhenDialogDeclines_KeepsEntriesAndLogs()
    {
        var log = new InMemoryLogService();
        var services = CreateServices(log);
        var dialog = (FakeDialogService)services.Dialog;
        dialog.ConfirmResult = false;
        var viewModel = new LogsViewModel(services, services);

        log.Write(LogLevel.Info, "保留一", "测试");
        log.Write(LogLevel.Info, "保留二", "测试");

        await viewModel.ClearAsync();

        Assert.AreEqual(2, viewModel.Entries.Count, "拒绝确认时界面集合不得清空");
        Assert.AreEqual(2, log.MemoryEntries.Count, "拒绝确认时日志服务不得清空");
        Assert.AreEqual(0, log.ClearCount, "拒绝确认时不应调用 ILogService.Clear");
    }

    [TestMethod]
    public async Task ClearAsync_WhenDialogConfirms_ClearsEntriesAndLogs()
    {
        var log = new InMemoryLogService();
        var services = CreateServices(log);
        var dialog = (FakeDialogService)services.Dialog;
        dialog.ConfirmResult = true;
        var viewModel = new LogsViewModel(services, services);

        log.Write(LogLevel.Warning, "待清空", "测试");

        await viewModel.ClearAsync();

        Assert.AreEqual(0, viewModel.Entries.Count);
        Assert.IsTrue(viewModel.IsEmpty);
        Assert.AreEqual(0, log.MemoryEntries.Count, "确认后应清空日志服务");
        Assert.AreEqual(1, log.ClearCount);
        Assert.AreEqual("暂无日志记录", viewModel.StatusText);
    }

    private static FakeServices CreateServices(ILogService log)
    {
        var services = new FakeServices();
        services.Log = log;
        return services;
    }

    private static LogEntry Entry(string message, LogLevel level, DateTimeOffset timestamp)
        => new(timestamp, level, "测试", message);
}

/// <summary>
/// 只存在于本测试文件的日志替身：磁盘内容由测试直接指定，内存缓冲可预置。
/// 共享的 RecordingLogService 的 ReadFromDisk 永远返回空，无法覆盖「合并磁盘与内存」的场景。
/// </summary>
internal sealed class InMemoryLogService : ILogService
{
    private readonly List<LogEntry> _memory = new();

    public string LogFilePath => "(memory)";

    public event EventHandler<LogEntry>? EntryWritten;

    /// <summary>ReadFromDisk 返回的内容。</summary>
    public IReadOnlyList<LogEntry> DiskEntries { get; set; } = Array.Empty<LogEntry>();

    /// <summary>Clear 被调用的次数，用于断言清空是否真的发生。</summary>
    public int ClearCount { get; private set; }

    public IReadOnlyList<LogEntry> MemoryEntries => _memory;

    /// <summary>预置内存记录，但不触发 EntryWritten（模拟刷新前已有的缓冲）。</summary>
    public void Seed(params LogEntry[] entries) => _memory.AddRange(entries);

    /// <summary>写入一条日志并通知订阅者，等价于生产实现的一次落盘。</summary>
    public void Write(LogLevel level, string message, string category = "测试")
    {
        var entry = new LogEntry(DateTimeOffset.Now, level, category, message);
        _memory.Add(entry);
        EntryWritten?.Invoke(this, entry);
    }

    public void Log(LogLevel level, string message, string category = "应用") => Write(level, message, category);

    public IReadOnlyList<LogEntry> GetRecent() => _memory.ToArray();

    public IReadOnlyList<LogEntry> ReadFromDisk(int maxLines = 500)
        => DiskEntries.Take(Math.Max(0, maxLines)).ToArray();

    public void Clear()
    {
        ClearCount++;
        _memory.Clear();
    }
}
