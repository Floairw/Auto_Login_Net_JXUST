using AutoLoginNet.Diagnostics;

namespace AutoLoginNet.Tests;

[TestClass]
public sealed class LogRedactorTests
{
    [TestMethod]
    public void Redact_MasksPasswordAfterCharacterS()
    {
        // 旧实现的正则 [^&s] 会在 's' 处截断，导致密码后半段泄漏
        string result = LogRedactor.Redact("user_account=alice&user_password=p@ssw0rdXYZ&jsVersion=4.1.3");

        Assert.IsFalse(result.Contains("p@ssw0rdXYZ", StringComparison.Ordinal), "密码不得残留");
        Assert.IsFalse(result.Contains("ssw0rdXYZ", StringComparison.Ordinal), "密码后半段不得残留");
        Assert.IsTrue(result.Contains("user_password=***", StringComparison.Ordinal));
        Assert.IsTrue(result.Contains("jsVersion=4.1.3", StringComparison.Ordinal), "非敏感参数应保留");
    }

    [TestMethod]
    public void Redact_MasksValueAcrossSemicolon()
    {
        // 旧实现把 ; 当作值终止符，user_password=abc;def 只遮住了 abc
        string result = LogRedactor.Redact("user_password=abc;def&user_account=alice");

        Assert.IsFalse(result.Contains("def", StringComparison.Ordinal), "分号后的密码片段不得残留");
        Assert.IsTrue(result.Contains("user_password=***", StringComparison.Ordinal));
        Assert.IsTrue(result.Contains("user_account=alice", StringComparison.Ordinal), "非敏感参数应保留");
    }

    [TestMethod]
    public void Redact_HandlesEscapedJsonQuotes()
    {
        // 日志里可能嵌入被再次转义的 JSON 片段：{\"password\":\"...\"}
        string escaped = LogRedactor.Redact("{\\\"password\\\":\\\"s3cretValue\\\"}");
        Assert.IsFalse(escaped.Contains("s3cretValue", StringComparison.Ordinal), "转义 JSON 中的密码不得残留");

        string plain = LogRedactor.Redact("{\"password\":\"s3cretValue\"}");
        Assert.IsFalse(plain.Contains("s3cretValue", StringComparison.Ordinal), "普通 JSON 中的密码不得残留");
    }

    [TestMethod]
    public void Redact_HandlesColonAndQuotedForms()
    {
        Assert.IsFalse(LogRedactor.Redact("password: \"hunter2\"").Contains("hunter2", StringComparison.Ordinal));
        Assert.IsFalse(LogRedactor.Redact("{\"password\":\"hunter2\"}").Contains("hunter2", StringComparison.Ordinal));
        Assert.IsFalse(LogRedactor.Redact("token=abc123").Contains("abc123", StringComparison.Ordinal));
        Assert.IsFalse(LogRedactor.Redact("Secret = topsecret").Contains("topsecret", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Redact_QuotedJson_StaysValidJson()
    {
        // 旧实现把右引号一起替换掉：{"password":"abc"} 会变成 {"password":***，JSON 直接损坏
        string result = LogRedactor.Redact("{\"password\":\"abc\",\"user_account\":\"alice\"}");

        using var document = System.Text.Json.JsonDocument.Parse(result);
        Assert.AreEqual("***", document.RootElement.GetProperty("password").GetString());
        Assert.AreEqual("alice", document.RootElement.GetProperty("user_account").GetString(), "账号不在脱敏范围");
    }

    [TestMethod]
    public void Redact_QuotedValue_KeepsSameQuotePair()
    {
        Assert.AreEqual("password: \"***\"", LogRedactor.Redact("password: \"hunter2\""));
        Assert.AreEqual("password='***'", LogRedactor.Redact("password='hunter2'"));
    }

    [TestMethod]
    public void Redact_MasksUpass()
        => Assert.IsFalse(
            LogRedactor.Redact("upass=abc123&user_account=alice").Contains("abc123", StringComparison.Ordinal),
            "upass 同样是密码字段");

    [TestMethod]
    public void Redact_KeepsUserAccountAndUsername()
    {
        const string text = "user_account=alice&username=bob";
        Assert.AreEqual(text, LogRedactor.Redact(text), "账号属于展示信息，保留原样");
    }

    [TestMethod]
    public void Redact_IsCaseInsensitive()
        => Assert.IsFalse(LogRedactor.Redact("Password=Abc123").Contains("Abc123", StringComparison.Ordinal));

    [TestMethod]
    public void Redact_LeavesOrdinaryTextUntouched()
    {
        const string text = "登录成功，耗时 123 ms，账号 20***1";
        Assert.AreEqual(text, LogRedactor.Redact(text));
    }

    [TestMethod]
    public void Redact_NullOrEmpty_ReturnsEmpty()
    {
        Assert.AreEqual(string.Empty, LogRedactor.Redact(null));
        Assert.AreEqual(string.Empty, LogRedactor.Redact(string.Empty));
    }

    [TestMethod]
    public void Redact_DoesNotMaskUnrelatedWordsContainingPass()
        => Assert.AreEqual("bypass=1", LogRedactor.Redact("bypass=1"));

    [TestMethod]
    public void RedactAccount_NullOrEmpty_ReturnsMask()
    {
        Assert.AreEqual("***", LogRedactor.RedactAccount(null));
        Assert.AreEqual("***", LogRedactor.RedactAccount(string.Empty));
    }

    [TestMethod]
    public void RedactAccount_ShortAccount_IsFullyMasked()
    {
        Assert.AreEqual("***", LogRedactor.RedactAccount("1234"), "不超过 4 个字符时无法保留首尾");
        Assert.AreEqual("***@cmcc", LogRedactor.RedactAccount("abc@cmcc"), "名字部分过短时只保留运营商后缀");
    }

    [TestMethod]
    public void RedactAccount_KeepsFirstTwoAndLastCharacter()
    {
        Assert.AreEqual("20***1", LogRedactor.RedactAccount("2024001"));
        Assert.AreEqual("20***1@cmcc", LogRedactor.RedactAccount("2024001@cmcc"));
    }
}

[TestClass]
public sealed class FileLogServiceTests
{
    /// <summary>
    /// 后台写盘是异步的：断言磁盘内容前先等队列排空。
    /// 这里失败说明写入线程被卡住，而不是日志内容不对。
    /// </summary>
    private static void WaitForDisk(ILogService log)
        => Assert.IsTrue(((FileLogService)log).Flush(TimeSpan.FromSeconds(10)), "日志应在超时前写完队列");

    [TestMethod]
    public void Log_WritesRedactedEntryToDisk()
    {
        using var dir = new TempDirectory();
        string path = dir.File("app.log");
        ILogService log = new FileLogService(path, maxFileSizeMb: 5, retainedFileCount: 3, inMemoryCapacity: 100);

        log.Log(LogLevel.Info, "user_password=TopSecret&user_account=alice", "登录");
        WaitForDisk(log);

        string content = File.ReadAllText(path);
        Assert.IsFalse(content.Contains("TopSecret", StringComparison.Ordinal), "文件日志也必须脱敏");
        Assert.IsTrue(content.Contains("[Info] (登录)"), "日志应含级别与分类");
    }

    [TestMethod]
    public void Log_KeepsRecentEntriesInMemory()
    {
        using var dir = new TempDirectory();
        ILogService log = new FileLogService(dir.File("app.log"), 5, 3, 100);

        log.Info("第一条", "测试");
        log.Warn("第二条", "测试");

        Assert.AreEqual(2, log.GetRecent().Count);
        Assert.AreEqual(LogLevel.Warning, log.GetRecent()[1].Level);
    }

    [TestMethod]
    public void Debug_IsDroppedByDefault()
    {
        using var dir = new TempDirectory();
        string path = dir.File("app.log");
        ILogService log = new FileLogService(path, 5, 3, 100);

        log.Debug("调试细节", "测试");
        Assert.AreEqual(0, log.GetRecent().Count, "关闭开发者日志时 Debug 不应进入内存缓冲");
        Assert.IsFalse(File.Exists(path) && File.ReadAllText(path).Contains("调试细节", StringComparison.Ordinal), "关闭开发者日志时 Debug 不应写盘");
    }

    [TestMethod]
    public void Debug_IsWrittenWhenVerboseEnabled()
    {
        using var dir = new TempDirectory();
        string path = dir.File("app.log");
        ILogService log = new FileLogService(path, 5, 3, 100);

        log.SetVerbose(true);
        log.Debug("调试细节", "测试");
        WaitForDisk(log);
        Assert.AreEqual(1, log.GetRecent().Count);
        Assert.IsTrue(File.ReadAllText(path).Contains("[Debug] (测试) 调试细节", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Log_RaisesEntryWrittenEvent()
    {
        using var dir = new TempDirectory();
        ILogService log = new FileLogService(dir.File("app.log"), 5, 3, 100);
        LogEntry? captured = null;
        log.EntryWritten += (_, entry) => captured = entry;

        log.Error("出错了", "测试");

        Assert.IsNotNull(captured);
        Assert.AreEqual(LogLevel.Error, captured!.Level);
    }

    [TestMethod]
    public void InMemoryBuffer_IsBoundedByCapacity()
    {
        using var dir = new TempDirectory();
        ILogService log = new FileLogService(dir.File("app.log"), 5, 3, inMemoryCapacity: 100);

        for (int i = 0; i < 250; i++)
        {
            log.Info($"第 {i} 条");
        }

        // 等后台写完再结束：临时目录随后删除，避免写入线程晚到又把文件建回来
        WaitForDisk(log);
        Assert.AreEqual(100, log.GetRecent().Count, "内存缓冲应有上限，避免长时间运行内存膨胀");
    }

    [TestMethod]
    public void ReadFromDisk_ParsesWrittenLines()
    {
        using var dir = new TempDirectory();
        string path = dir.File("app.log");
        ILogService log = new FileLogService(path, 5, 3, 100);
        log.Info("可解析的消息", "网络");
        WaitForDisk(log);

        var entries = log.ReadFromDisk();

        Assert.AreEqual(1, entries.Count);
        Assert.AreEqual("可解析的消息", entries[0].Message);
        Assert.AreEqual("网络", entries[0].Category);
        Assert.AreEqual(LogLevel.Info, entries[0].Level);
    }

    [TestMethod]
    public void ReadFromDisk_ToleratesForeignLines()
    {
        using var dir = new TempDirectory();
        string path = dir.File("app.log");
        File.WriteAllText(path, "这是一行旧格式日志" + Environment.NewLine);

        ILogService log = new FileLogService(path, 5, 3, 100);
        var entries = log.ReadFromDisk();

        Assert.AreEqual(1, entries.Count);
        Assert.AreEqual("这是一行旧格式日志", entries[0].Message);
    }

    [TestMethod]
    public void Clear_RemovesFileAndMemory()
    {
        using var dir = new TempDirectory();
        string path = dir.File("app.log");
        ILogService log = new FileLogService(path, 5, 3, 100);
        log.Info("message");

        log.Clear();

        Assert.IsFalse(File.Exists(path));
        Assert.AreEqual(0, log.GetRecent().Count);
    }

    [TestMethod]
    public void RollIfNeeded_CreatesNumberedBackupWhenExceedingSize()
    {
        using var dir = new TempDirectory();
        string path = dir.File("app.log");

        // 1 MB 上限，写入足够多的数据触发滚动
        ILogService log = new FileLogService(path, maxFileSizeMb: 1, retainedFileCount: 2, inMemoryCapacity: 100);
        string filler = new('x', 20_000);
        for (int i = 0; i < 120; i++)
        {
            log.Info(filler);
        }

        WaitForDisk(log);
        Assert.IsTrue(File.Exists($"{path}.1"), "超过大小上限后应生成滚动文件");
    }
}

[TestClass]
public sealed class LogEntryFormattingTests
{
    [TestMethod]
    public void ToDisplayString_UsesInvariantCultureRegardlessOfCurrentCulture()
    {
        // 读取端按固定格式 + InvariantCulture 解析；写入若跟随系统区域（如佛历的年份），
        // 写出来的时间戳永远读不回来。
        var original = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("th-TH");

            var entry = new LogEntry(
                new DateTimeOffset(2026, 12, 2, 3, 4, 5, TimeSpan.FromHours(8)),
                LogLevel.Info,
                "网络",
                "消息");

            StringAssert.StartsWith(entry.ToDisplayString(), "2026-12-02 03:04:05");
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = original;
        }
    }
}
